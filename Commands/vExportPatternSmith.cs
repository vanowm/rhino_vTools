#if PATTERNSMITH_BUILDER
// Template-free PatternSmith 10 native-model builder. Request lengths are inches,
// angles radians, and geometry coordinates relative to the table lower-left.
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Autometrix.Core;
using Autometrix.Core.Entities;
using Autometrix.Core.Geometry;
using Autometrix.Core.Mathematics;
using Autometrix.Core.Plotting;
using Autometrix.Core.Nesting;
using Autometrix.Core.Nesting.Grades;
using Autometrix.Core.Nesting.Materials;
using Autometrix.Core.Nesting.Materials.Patterns;
using Autometrix.Core.Nesting.Pattern;
using Autometrix.Presentation.Core.Data;
using Autometrix.Conversion.Project;
using NativeNotch = Autometrix.Core.Entities.Notches.Notch;
using NativeNotchExecution = Autometrix.Core.Entities.Notches.ExecutionStyle;
using NativeNotchStyle = Autometrix.Core.Entities.Notches.Style;
using FillSource = vTools.Commands.PatternSmithFillSource;
using PlotContract = vTools.Commands.PatternSmithProjectPlotContract;
using UsagePrecision = vTools.Commands.PatternSmithUsagePrecision;
using NestMeasurements = vTools.NestTableMeasurements;
using TableInformation = vTools.Commands.PatternSmithTableInformationContract;
using EdgeNotchMove = vTools.Commands.PatternSmithEdgeNotchMove;

public static class EntryPoint
{
    static string libraryDir;
    [STAThread]
    public static int Main(string[] args)
    {
        try {
            if (args.Length != 3) throw new ArgumentException("Usage: NativeProjectBuilder.exe <PatternSmith-directory> <request.xml> <new-output.project>");
            libraryDir = Path.GetFullPath(args[0]);
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            if(Environment.GetEnvironmentVariable("PATTERNSMITH_BUILDER_DIAGNOSTICS")=="1")AppDomain.CurrentDomain.FirstChanceException+=(sender,e)=>Console.Error.WriteLine("FIRST CHANCE "+e.Exception+"\nCURRENT STACK "+Environment.StackTrace);
            return NativeProjectBuilder.Run(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
        } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string path = Path.Combine(libraryDir, new AssemblyName(e.Name).Name + ".dll");
        return File.Exists(path) ? Assembly.LoadFrom(path) : null;
    }
}
public static class NativeProjectBuilder
{
    // Customizable export defaults. Lengths/speeds use native inches and inches/sec.
    public const string DefaultUnits = "inches"; // Fixed native request unit; other unit encodings are rejected.
    public const string FaceDownSuffix = " [Face down]"; // Cutting-side annotation for SDKs without a per-pattern face-down field; never mirrors geometry.
    public const string DefaultTool = "Cut"; // Native processing-role fallback for a request without a tool attribute.
    public const string DefaultPerimeter = "Auto"; // Auto, Derived, Element or Box; Element is the UI name for a derived entity perimeter.
    public const bool DefaultBoxPerimeterFallback = false; // True allows an explicitly requested Box retry for failed part perimeters; false keeps Element validation strict.
    public const double DefaultTextHeight = 1.0; // Positive native inches when a request omits text height.
    public const float NativeFontPointSize = 12f; // Positive GDI font size in points; drawing height is set from the native glyph bounds.
    public const double FontPointsPerInch = 72; // Fixed conversion between PatternSmith 11 font points and native drawing inches.
    public const double LegacyFontStoragePoints = 40; // Canonical font size in PS10 files; ScaleFactor stores the actual glyph size.
    public const double FontCacheSpanRatioTolerance = 2; // Maximum factor around points per inch when comparing local and rotated absolute glyph spans.
    public const double FontCacheUnitScaleTolerance = 0.0001; // Allow native PS11 rounding around its unit Y scale, without retargeting legacy scaled fonts.
    public const bool DefaultLegacyTableFontSizing = false; // true stores the PS10 font units; false stores editable PS11 font units.
    const bool DefaultSharedStrokeText = false; // true uses editable stroke text in both versions; false keeps the target's regular fonts.
    public const double DefaultPointRadius = 0.125; // Positive native inches when a request omits point radius.
    public const double DefaultCopySpacing = 0.0; // Nonnegative native inches for uncatalogued materials.
    const double MaterialMatchToleranceInches = 0.0156; // Maximum difference in inches for each roll width and vNest gap when matching templates.
    public const double DefaultEdgeSpacing = 0.0; // Nonnegative native inches for uncatalogued materials.
    public const double DefaultMaximumCutSpeed = 60.0; // Positive inches/second for uncatalogued materials.
    public const double DefaultMaximumPlotSpeed = 60.0; // Positive inches/second for uncatalogued materials.
    public const double DefaultMaterialLightness = 0.9; // Zero through one, used with neutral hue/saturation for uncatalogued materials.
    public const double DefaultMaterialCost = 0.0; // Nonnegative cost per native MaterialUnit for uncatalogued materials.
    public const int DefaultMinimumPower = 0; // Native minimum power percentage, zero through one hundred.
    public const int DefaultMaximumPower = 100; // Native maximum power percentage, zero through one hundred.
    public const bool DefaultEnablePowerSettings = false; // true enables configured laser power; false leaves it disabled.
    public const bool DefaultPopulated = true; // true creates explicit copies; false exports unplaced definitions only.
    public const bool DefaultMaterialAssigned = true; // true preserves material links for legacy requests without provenance; false explicitly leaves new unassigned groups without materials.
    public const string EmptyProjectMaterialId = "0001"; // Native fallback ID used only for the empty roll required by a wholly unassigned project; never linked to a pattern.
    public const string EmptyProjectMaterialName = "Default"; // Native empty-project roll name; not a material assignment for exported items.
    public const PatternFillColorStyle LegacyPatternFillStyle = PatternFillColorStyle.Custom; // Use an explicit material color in clipboard and older requests without fill settings.
    public const bool LegacyPatternFillStriped = true; // true uses stripes in legacy requests; false would retain a solid color.
    public const double MinimumGeometryDistance = 1e-12; // Positive inches; shorter or collapsed segments are rejected, never padded.
    public const NativeNotchExecution DefaultNotchExecutionStyle = NativeNotchExecution.Discrete; // Compatibility fallback for decoder requests predating inline profiles.
    public const int NativeEffectSamplingDivisor = 16; // Divisor greater than two; reserve the sampling error of both paths during effect verification.
    public const int NativeEffectSplineFitDivisor = 2; // Positive divisor of effect tolerance for fitting sew curves; final cut paths are verified separately.
    public const int NativeClosedSeamFitDivisor = 4; // Tighter sew-line fit for one closed-chain retry; never relaxes the cut-path check.
    public const int NativeEffectCornerFitDivisor = 32; // Positive divisor of effect tolerance for one spline span beside an authored corner.
    public const int NativeEffectCornerFitAttempts = 2; // Maximum individual spline spans to refit after both regular fits fail.
    public const int ClipboardEffectSearchMilliseconds = 35000; // Writer elapsed milliseconds allowed for starting optional native-effect trials, leaving time to write the clipboard.
    public const int NativeEffectCompactPointThreshold = 64; // Fit-point count above which to test a smaller equivalent native effect spline.
    public const int NativeEffectCompactAttempts = 4; // Maximum thinning trials per dense spline; halve the requested trial error each time.
    public const int NativeEffectEndpointKnots = 4; // Original fit points retained at each end of an open spline to preserve endpoint tangents.
    public const int NativeEffectNotchKnotRadius = 8; // Original fit points kept on either side of each notch anchor.
    static readonly int[] NativeEffectKnotStrides = {16,12,8,4,2}; // Try sparse-to-dense interior fit-point strides; all must pass path verification.
    public const int NativeEffectRegionalPointThreshold = 256; // Minimum fit-point count for local thinning of a finely fitted corner span.
    public const int NativeEffectRegionalSplitKnots = 64; // Bisect a rejected region only if it spans at least this many original knots.
    public const int NativeEffectRegionalMinimumReduction = 4; // Skip trials that would remove fewer than this many fit points.
    public const int NativeEffectRegionalAttempts = 16; // Maximum verified regional thinning trials per dense corner span.
    static readonly int[] NativeEffectRegionalStrides = {8,4,2}; // Try progressively denser subsets of the original fit points in one region.
    public const int NativeNotchStationRefinementAttempts = 3; // Maximum corrected arc-length stations after the initial notch does not match.
    public const int NativeNotchStationRefinementReach = 16; // Maximum arc-length correction as a positive multiple of document tolerance.
    public const int DiagnosticEntityCharacterLimit = 1024; // Maximum request characters included in an invalid-entity diagnostic.
    public const double DefaultWorkspaceGap = 12.0; // Nonnegative inches between table groups in the pattern-definition workspace, never between nested copies.
    public const string MaterialUsagePatternName = "Material usage"; // Display name of the workspace-only, non-cutting summary.
    public const string MaterialUsageMarker = "VToolsMaterialUsageSummary"; // Serialized flag identifying the generated summary during merge.
    public const string TableInformationMarker = "VToolsTableInformation"; // Serialized flag identifying generated labels that can be regrouped on merge.
    public const string TableInformationLayer = "Table information"; // Dedicated Reference-only layer for generated table labels.
    public const double DefaultWorkspaceHeaderGap = 2; // Nonnegative inches between adjacent table-information labels.
    public const double UsageToHeaderGap = 8; // Positive drawing inches separating the material summary from the table labels.
    public const double DefaultUsageTextHeight = 4.5; // Positive drawing inches for summary text when no larger table-label minimum is configured.
    public const double InformationTextPaddingFactor = .65; // Positive multiple of text height for the frame insets of both information blocks.
    public const double UsageRowGapFactor = .50; // Nonnegative multiple of text height between material rows.
    public const double UsageHeadingTextFactor = .78; // Ratio of the column heading height to the value text height, between zero and one.
    public const double UsageHeadingGapFactor = .65; // Gap below the column headings, in multiples of value text height.
    public const string DefaultUsageFontFamily = "Arial"; // Installed regular font used when no summary family is provided.
    public const double DefaultMergeWorkspaceGap = 36.0; // Nonnegative native inches between the old workspace and a new merged layout.
    public const long MaximumMergeXmlBytes = 268435456; // Maximum uncompressed project XML bytes accepted for a merge; oversized files are left untouched.
    public const int MaximumMergeArchiveEntries = 4096; // Maximum ZIP entries accepted from each project; payloads are copied without extraction.
    public const double DefaultSplineTolerance = 0.001; // Positive inches of maximum sampled conversion deviation when a request omits its document tolerance.
    public const double DefaultNativeSeamEdgeTolerance = 0; // Nonnegative inches; zero uses the normal path check for native allowance edges.
    public const double LegacySplineThinError = 0.0; // Zero preserves older requests that omit thinning; current Rhino requests supply their configured error in inches.
    public const int SplineConversionAttempts = 6; // Positive maximum native spline refinements before rejecting an inaccurate conversion.
    public const double SplineRefinementFactor = 4.0; // Factor greater than one reducing each native conversion's subdivision tolerance.
    public const int MaximumSplineRecoveryFits = 16; // Positive limit on additional spline fits for one rejected path.
    public const double SplineRecoveryCornerCosine = 0.9961946980917455; // Cosine of five degrees; prefer joins sharper than this over a balanced split.
    public const int MaximumPerimeterFailureDetails = 4; // Positive maximum offending entity descriptions included in a perimeter error.
    public const int PreviewWidthPixels = 640; // Fixed embedded PNG width matching PatternSmith's landscape preview.
    public const int PreviewHeightPixels = 400; // Fixed embedded PNG height; alpha is preserved and no background is painted.
    public const double PreviewMarginPixels = 4; // Positive pixel inset around rendered ink on the thumbnail's limiting axis.
    public const double PreviewStrokePixels = 2; // Fixed pixel width, remaining visible when the embedded preview is scaled down.
    private const double PreviewGlyphJoinInches = 1e-7; // Native-inch endpoint roundoff when reconnecting pieces of a font contour for the thumbnail only.
    public const double PreviewStripePeriodPixels = 8; // Positive horizontal repeat in preview pixels; diagonal stripes do not shrink with the drawing.
    public const int DefaultConversionWorkers = 1; // Positive serial fallback for older requests without an explicit worker count.
    public const int MaximumConversionWorkers = 32; // Fixed safety ceiling for explicitly requested independent geometry workers.
    public const int SplineProgressStart = 5; // Native progress percentage where spline conversion begins.
    public const int SplineProgressEnd = 55; // Native progress percentage reserved for cached spline conversion.
    public const int EntityProgressEnd = 70; // Native progress percentage where entity assembly ends.
    public const double NativeDistanceInterpolation = 0.001; // Fixed inches used internally by SDK Curve2d.DistanceTo; compatibility value, not an export-error setting.
    public const double DefaultSourceRotation = 0.0; // Radians from source orientation; older requests and table annotations retain zero.
    public const int DefaultDistanceIndexLeafSegments = 16; // Positive maximum segment count per distance-index leaf; final tests always use native Line2d distance.
    public const int MinimumDistanceIndexSegments = 32; // Fixed segment-count threshold below which a linear distance search is cheaper.
    public const int LocalDistanceProbeSegments = 128; // Positive ordered-search budget before lazily building a spatial index for expensive queries.
    public const int DistanceIndexLongSearchThreshold = 8; // Positive number of expensive searches needed to amortize indexing a dense interpolation.
    public const double DistanceBoundsRelativePadding = 1e-12; // Conservative relative expansion of index boxes, never of the final distance threshold.
    public const int DefaultProgressIntervalMilliseconds = 100; // Nonnegative minimum interval between same-stage progress messages; zero disables throttling.
    public const int SplineCacheRevision = 5; // Includes endpoint and closed-path validation before a converted spline can enter the persistent cache.
    public const int DefaultSplineCacheMegabytes = 256; // Positive maximum MiB retained in the optional per-user conversion cache.
    public const int MaximumCachedSplinePoints = 500000; // Positive per-entry point limit for fit points and any saved source controls; larger results still export.
    const string SplineRecoveryCachePrefix = "split:1|"; // Namespace and payload version for complete, ordered recovery results.
    const int SplineCacheDigestBytes = 32; // Fixed SHA-256 digest size for both the request and payload.
    const int SplineCacheHeaderBytes = sizeof(int)+2*SplineCacheDigestBytes; // Fixed format revision and two SHA-256 digests.
    const int SplineCachePointBytes = 2*sizeof(double); // Two coordinates per native or source point.
    public const int SplineShapeKeyDecimals = 9; // Decimal places in local-coordinate lookup keys; every transformed reuse is independently error-checked.
    public const int CacheTemporaryFileAgeHours = 24; // Positive age in hours before abandoned atomic-write files owned by this cache can be removed.
    public const double AnnotationRowToleranceInches = 1e-6; // Fixed native-inch numerical tolerance when grouping existing table-header rows; never changes part geometry.
    public const double WorkspaceHeaderTextScale = 1.07; // Slight uniform size increase for fresh table labels; not applied again on merge.
    public const double WorkspaceHeaderColumnGapRatio = .44; // Minimum gap between ordinary columns as a fraction of header text height.
    public const double WorkspaceHeaderDetailsGapRatio = .75; // Minimum part-count to statistics gap as a fraction of header text height.
    public const double WorkspaceHeaderMiddleAnchor = 2d/3; // Preferred right edge of the middle column, as a fraction of usable width.
    public const double WorkspaceTablePreviewSamplesAcross = 600; // Positive resolution used to sample curves in a scaled, reference-only table preview.
    private const double WorkspaceTablePreviewInsetRatio = .025; // Interior gap on each edge as a fraction of the panel's shorter side; between zero and one half.
    public const double WorkspacePreviewFallbackLabelHeight = .30; // Fraction of the shorter visible copy dimension for a main label without native text geometry.
    public const string MaterialNameFontSample = "Ag"; // Fixed ascender/descender sample defining material name point size independently of the name.
    public const int LegacyHeaderIdentityRows = 2; // Legacy stacked labels put material and table name in their first two rows.
    public const double InsidePlotSamplingInches = 0.0005; // Chord tolerance in native inches for checking a reported non-cutting path against the actual cut loop.
    public const int InsidePlotContactFactor = 4; // Maximum boundary-contact allowance in sampling tolerances, covering both approximated paths (0.002 inch).
    const int MinimumIndexedLoopPieces = 32; // Minimum sampled curve count worth indexing for endpoint lookup.
    const double MinimumIndexedLoopTolerance = 1e-150; // Positive inch tolerance floor for indexing; smaller values use the exact linear scan to avoid underflow.
    const double LoopEndpointSearchFactor = 2; // Broad-phase radius multiplier for roundoff; the native endpoint distance still decides each match.
    const double NativeEdgeSlitEndpointToleranceInches = .0005; // Maximum inch error at each generated end, further limited by the document tolerance.
    public const double MergeMaterialFitToleranceInches = 1e-6; // Native inches allowed for numeric noise at a roll edge; does not move any copies.
    static readonly ReadOnlyCollection<Layer> NoLayers = new ReadOnlyCollection<Layer>(new Layer[0]);
    static readonly ReadOnlyCollection<DynamicEntity> NoDynamic = new ReadOnlyCollection<DynamicEntity>(new DynamicEntity[0]);
    static readonly Layer SplineValidationLayer = new Layer("Spline validation"); // Temporary SDK validation layer; never exported.
    static readonly Dictionary<string, Layer> Layers = new Dictionary<string, Layer>();
    static readonly Dictionary<Layer, ToolReference> ToolMap = new Dictionary<Layer, ToolReference>();
    static readonly Dictionary<string,System.Windows.Media.SolidColorBrush> PreviewToolBrushes = new Dictionary<string,System.Windows.Media.SolidColorBrush>(StringComparer.Ordinal);
    static readonly HashSet<EntityCollection> ValidatedPerimeters = new HashSet<EntityCollection>();
    static int distanceIndexLeafSegments=DefaultDistanceIndexLeafSegments;
    sealed class SegmentNode
    {
        internal readonly double MinX,MinY,MaxX,MaxY;
        internal readonly int Start,Count;
        internal readonly SegmentNode Left,Right;
        internal SegmentNode(Point2d[] points,int start,int count)
        {
            Start=start;Count=count;
            // Curve order is already spatially coherent; a bottom-up hierarchy avoids sorting dense interpolations.
            if(count>distanceIndexLeafSegments) {
                int half=count/2;Left=new SegmentNode(points,start,half);Right=new SegmentNode(points,start+half,count-half);
                MinX=Math.Min(Left.MinX,Right.MinX);MinY=Math.Min(Left.MinY,Right.MinY);
                MaxX=Math.Max(Left.MaxX,Right.MaxX);MaxY=Math.Max(Left.MaxY,Right.MaxY);return;
            }
            MinX=MinY=double.PositiveInfinity;MaxX=MaxY=double.NegativeInfinity;
            for(int i=start;i<start+count;i++) {
                var a=points[i];var b=points[i+1];
                MinX=Math.Min(MinX,Math.Min(a.X,b.X));MinY=Math.Min(MinY,Math.Min(a.Y,b.Y));
                MaxX=Math.Max(MaxX,Math.Max(a.X,b.X));MaxY=Math.Max(MaxY,Math.Max(a.Y,b.Y));
            }
        }
        internal bool MayContain(Point2d point,double threshold)
        {
            double padding=DistanceBoundsRelativePadding*Math.Max(1,Math.Max(Math.Max(Math.Abs(point.X),Math.Abs(point.Y)),
                Math.Max(Math.Max(Math.Abs(MinX),Math.Abs(MaxX)),Math.Max(Math.Abs(MinY),Math.Abs(MaxY)))));
            double radius=threshold+padding;
            return !(point.X<MinX&&MinX-point.X>radius||point.X>MaxX&&point.X-MaxX>radius||
                point.Y<MinY&&MinY-point.Y>radius||point.Y>MaxY&&point.Y-MaxY>radius);
        }
    }
    sealed class CurveDistanceQuery
    {
        readonly Curve2d curve;
        Poly2d interpolation;
        Point2d[] points;
        int hint;
        int longSearches;
        SegmentNode indexRoot;
        readonly double interpolationTolerance;
        double minX=double.NegativeInfinity,minY=double.NegativeInfinity;
        double maxX=double.PositiveInfinity,maxY=double.PositiveInfinity;
        internal CurveDistanceQuery(Curve2d source,double tolerance=NativeDistanceInterpolation) { curve=source;interpolationTolerance=tolerance; }
        internal CurveDistanceQuery(Point2d[] samples)
        {
            points=samples;
            if(samples.Length==0)return;
            minX=maxX=samples[0].X;minY=maxY=samples[0].Y;
            foreach(var p in samples) {
                minX=Math.Min(minX,p.X);maxX=Math.Max(maxX,p.X);
                minY=Math.Min(minY,p.Y);maxY=Math.Max(maxY,p.Y);
            }
        }
        void RefreshInterpolation()
        {
            if(curve!=null) {
                var current=curve.GetInterpolatedCurve(interpolationTolerance);
                if(!Object.ReferenceEquals(current,interpolation)) {
                    interpolation=current;points=current.Points.ToArray();hint=0;
                    indexRoot=null;longSearches=0;
                }
            }
        }
        internal bool Within(Point2d point,double threshold)
        {
            RefreshInterpolation();
            return WithinSampledPath(point,threshold);
        }
        internal bool WithinAll(IEnumerable<Point2d> probes,double threshold)
        {
            // Sampled input is immutable for this batch; refresh the SDK path only once.
            RefreshInterpolation();
            var batch=probes as IReadOnlyList<Point2d>;
            if(batch!=null) {
                for(int i=0;i<batch.Count;i++)
                    if(!WithinSampledPath(batch[i],threshold))return false;
                return true;
            }
            return probes.All(point=>WithinSampledPath(point,threshold));
        }
        bool WithinSampledPath(Point2d point,double threshold)
        {
            if(points==null||points.Length==0)return false;
            if(double.IsNaN(threshold)||threshold<0)return false;
            if(point.X<minX-threshold||point.X>maxX+threshold||point.Y<minY-threshold||point.Y>maxY+threshold)return false;
            if(points.Length==1)return points[0].DistanceTo(point)<=threshold;
            if(indexRoot!=null) {
                int budget=LocalDistanceProbeSegments;
                for(int i=hint;i<points.Length-1&&budget>0;i++,budget--)
                    if(new Line2d(points[i],points[i+1]).DistanceTo(point)<=threshold) {hint=i;return true;}
                for(int i=0;i<hint&&budget>0;i++,budget--)
                    if(new Line2d(points[i],points[i+1]).DistanceTo(point)<=threshold) {hint=i;return true;}
                return Search(indexRoot,point,threshold)||double.MaxValue<=threshold;
            }
            // Queries follow each curve's parameter order. Start near the last hit,
            // then wrap so shuffled points and closed seams still search every segment.
            for(int index=hint;index<points.Length-1;index++)
                if(new Line2d(points[index],points[index+1]).DistanceTo(point)<=threshold) { NoteSearch(index-hint);hint=index;return true; }
            for(int index=0;index<hint;index++)
                if(new Line2d(points[index],points[index+1]).DistanceTo(point)<=threshold) { NoteSearch(points.Length-1-hint+index);hint=index;return true; }
            NoteSearch(points.Length-1);
            return double.MaxValue<=threshold;
        }
        void NoteSearch(int scanned)
        {
            if(scanned>=Math.Max(MinimumDistanceIndexSegments,LocalDistanceProbeSegments)&&++longSearches>=DistanceIndexLongSearchThreshold)
                indexRoot=new SegmentNode(points,0,points.Length-1);
        }
        bool Search(SegmentNode node,Point2d point,double threshold)
        {
            if(!node.MayContain(point,threshold))return false;
            if(node.Left!=null)return Search(node.Left,point,threshold)||Search(node.Right,point,threshold);
            for(int i=node.Start;i<node.Start+node.Count;i++) {
                int segment=i;
                if(new Line2d(points[segment],points[segment+1]).DistanceTo(point)<=threshold) {hint=segment;return true;}
            }
            return false;
        }
    }

    sealed class SplineFitException : Exception
    {
        internal SplineFitException() : base("Could not produce a valid native spline within the document tolerance.") { }
    }
    sealed class SplineData
    {
        internal readonly Point2d[] Points;
        internal readonly Point2d[] Source;
        internal readonly string Key;
        internal readonly bool Closed;
        internal SplineData(Spline2d spline,Point2d[] source,string key) : this(spline.ControlPoints.ToArray(),spline.IsClosed,source,key) { }
        internal SplineData(Point2d[] points,bool closed,Point2d[] source,string key) { Points=points;Closed=closed;Source=source;Key=key; }
        internal Spline2d Create() { return new Spline2d(Points,Closed); }
    }
    sealed class SplineFrame
    {
        internal readonly Point2d Origin;
        internal readonly double X,Y;
        internal SplineFrame(Point2d[] source)
        {
            Origin=source[0];X=1;Y=0;
            foreach(var point in source) {
                double dx=point.X-Origin.X,dy=point.Y-Origin.Y,length=Math.Sqrt(dx*dx+dy*dy);
                if(length>MinimumGeometryDistance&&!double.IsInfinity(length)) {X=dx/length;Y=dy/length;break;}
            }
        }
        internal Point2d Local(Point2d point) {double dx=point.X-Origin.X,dy=point.Y-Origin.Y;return new Point2d(dx*X+dy*Y,-dx*Y+dy*X);}
        internal Point2d World(Point2d point) {return new Point2d(Origin.X+point.X*X-point.Y*Y,Origin.Y+point.X*Y+point.Y*X);}
    }
    static readonly ConcurrentDictionary<string,Lazy<SplineData>> ShapeSplines=new ConcurrentDictionary<string,Lazy<SplineData>>(StringComparer.Ordinal);
    static string splineCacheDirectory;
    static bool reuseEquivalentSplines;
    static int splineCacheMegabytes=DefaultSplineCacheMegabytes,diskCacheHits,recoveryCacheHits,shapeCacheHits,cacheWarning;
    static readonly Dictionary<string,SplineData> ConvertedSplines = new Dictionary<string,SplineData>(StringComparer.Ordinal);
    static readonly Dictionary<XElement,SplineData> RequestedSplines = new Dictionary<XElement,SplineData>();
    static readonly Stopwatch PhaseClock = new Stopwatch();
    static string currentPhase;
    static int entityProgressStart;
    static int completedEntities,totalEntities;
    static readonly Stopwatch ProgressClock=Stopwatch.StartNew();
    static readonly object ProgressLock=new object();
    static string progressKind;
    static long lastProgressMilliseconds;
    static int progressIntervalMilliseconds=DefaultProgressIntervalMilliseconds;
    static void Phase(string name)
    {
        if(PhaseClock.IsRunning)Console.WriteLine("TIMING|"+currentPhase+"|"+PhaseClock.Elapsed.TotalMilliseconds.ToString("0.###",CultureInfo.InvariantCulture)+" ms");
        currentPhase=name;PhaseClock.Restart();
    }
    static void Progress(int percent,string stage)
    {
        string kind=stage.StartsWith("Converting native splines ",StringComparison.Ordinal)?"splines":
            stage.StartsWith("Converting ",StringComparison.Ordinal)?"entities":stage.StartsWith("Checking ",StringComparison.Ordinal)?"checking":stage;
        lock(ProgressLock) {
            long now=ProgressClock.ElapsedMilliseconds;
            if(kind==progressKind&&percent!=100&&now-lastProgressMilliseconds<progressIntervalMilliseconds)return;
            progressKind=kind;lastProgressMilliseconds=now;
            Console.WriteLine("PROGRESS|"+percent.ToString(CultureInfo.InvariantCulture)+"|"+stage.Replace('\r',' ').Replace('\n',' '));Console.Out.Flush();
        }
    }
    public static int Run(string input,string output) { return Build(input,output); }
    static string S(XElement e, string name, string fallback)
    { return (string)e.Attribute(name) ?? fallback; }
    static double D(XElement e, string name, double fallback)
    {
        string text = (string)e.Attribute(name);
        double n = text == null ? fallback : double.Parse(text, CultureInfo.InvariantCulture);
        if (double.IsNaN(n) || double.IsInfinity(n)) throw new ArgumentException("Nonfinite " + name);
        return n;
    }
    static bool B(XElement e, string name, bool fallback)
    { return e.Attribute(name) == null ? fallback : bool.Parse((string)e.Attribute(name)); }
    static Point2d P(XElement e) { return new Point2d(D(e, "x", 0), D(e, "y", 0)); }
    static List<Point2d> Points(XElement e) { return e.Elements("P").Select(P).ToList(); }
    static Layer ToolLayer(XElement e)
    {
        string tool = S(e, "tool", DefaultTool);
        if (tool.Equals("Plot", StringComparison.OrdinalIgnoreCase)) tool = "Mark";
        ProcessType process;
        if (!Enum.TryParse<ProcessType>(tool, true, out process) || !Enum.IsDefined(typeof(ProcessType), process)) throw new ArgumentException("Unsupported tool: " + tool);
        int index = int.Parse(S(e, "index", "0"), CultureInfo.InvariantCulture);
        if (index < 0) throw new ArgumentException("Tool index must be nonnegative.");
        // Match PatternSmith ImportLayers.ValidateLayer for each entity family.
        string type=e.Name.LocalName.ToLowerInvariant();
        bool common=process==ProcessType.Reference || process==ProcessType.Mark || process==ProcessType.Inkjet || process==ProcessType.Print;
        bool supported=common || (type=="point" ? process==ProcessType.Drill || process==ProcessType.Punch : type=="text" ? false :
            process==ProcessType.Cut || process==ProcessType.Crease || type=="notch"&&process.ToString()=="Notch");
        if(!supported) {
            Console.WriteLine("ROLE FALLBACK " + e.Name.LocalName + " " + process + " -> Reference");
            process=ProcessType.Reference;index=0;
        }
        string key = process + ":" + index;
        Layer layer;
        if (!Layers.TryGetValue(key, out layer)) {
            layer = new Layer(process == ProcessType.Mark ? "Plot" : process.ToString() + (index == 0 ? "" : (index+1).ToString(CultureInfo.InvariantCulture)));
            Layers.Add(key, layer); ToolMap.Add(layer, new ToolReference(process, index));
        }
        return layer;
    }
    static Entity PreserveShortNativeLine(Entity entity)
    {
        var line=entity as LineEntity;
        if(line==null || line.IsValid())return entity;
        double length=line.A.DistanceTo(line.B);
        if(double.IsNaN(length) || double.IsInfinity(length) || length<MinimumGeometryDistance)return entity;
        // Native LineEntity rejects lengths rounding below 0.02 inches. A
        // two-point PolyEntity represents the identical finite segment without
        // deleting it, lengthening it, or discarding its layer/perimeter data.
        var polyline=new PolyEntity(line.Layer,line.SecondaryLayers,
            new Poly2d(new[]{line.A,line.B}),line.Seam,line.DynamicEntities,
            line.ExtensionStyles,line.Order,line.PersistentId,line.PartTemplateId,line.ExcludeFromPerimeter);
        if(!polyline.IsValid())return entity;
        Console.WriteLine("SHORT LINE PRESERVED lengthInches="+length.ToString("R",CultureInfo.InvariantCulture));
        return polyline;
    }
    static Entity EntityFromRequest(XElement e,bool effectReference=false)
    {
        Layer layer = ToolLayer(e);
        Entity entity;
        string type = e.Name.LocalName.ToLowerInvariant();
        List<Point2d> points;
        if (type == "line") {
            points = Points(e);
            if (points.Count != 2 || points[0].DistanceTo(points[1]) < MinimumGeometryDistance) throw new ArgumentException("Line requires two distinct P points.");
            entity = new LineEntity(layer, NoLayers, points[0], points[1], null, NoDynamic);
        } else if (type == "polyline") {
            points = Points(e);
            if (points.Count < 2) throw new ArgumentException("Polyline requires at least two P points.");
            if (B(e, "closed", false) && points[0].DistanceTo(points[points.Count-1]) > MinimumGeometryDistance) points.Add(points[0]);
            entity = new Poly2d(points).GetEntity(layer, NoLayers, null, NoDynamic);
        } else if (type == "circle") {
            double radius = D(e, "radius", 0); if (radius <= 0) throw new ArgumentException("Circle radius must be positive.");
            entity = new Circle2d(P(e), radius, CircularDirection.Counterclockwise).GetEntity(layer, NoLayers, null, NoDynamic);
        } else if (type == "arc") {
            double radius = D(e, "radius", 0), sweep = D(e, "sweep", 0);
            if (radius <= 0 || sweep == 0 || Math.Abs(sweep) > 2*Math.PI) throw new ArgumentException("Invalid arc radius/sweep.");
            entity = new Arc2d(P(e), radius, D(e, "start", 0), sweep).GetEntity(layer, NoLayers, null, NoDynamic);
        } else if (type == "beziergroup") {
            points = Points(e);
            if (points.Count < 4 || (points.Count-1)%3 != 0) throw new ArgumentException("BezierGroup requires 3n+1 control points.");
            var curve = new BezierGroup2d(points);
            entity = !effectReference && B(e,"nativeSpline",false)
                ? CachedNativeSpline(e).GetEntity(layer,NoLayers,null,NoDynamic)
                : curve.GetEntity(layer,NoLayers,null,NoDynamic);
        } else if (type == "point") {
            entity = new PointEntity(layer, NoLayers, P(e), D(e, "rotation", 0), new NonnegativeDouble(D(e, "radius", DefaultPointRadius)), S(e, "label", ""));
        } else if (type == "text") {
            entity = TextFromRequest(e,layer,P(e),D(e,"rotation",0));
        } else throw new ArgumentException("Unsupported entity: " + e.Name);
        var continuous = entity as ContinuousEntity;
        bool exclude = B(e, "excludeFromPerimeter", !S(e,"tool",DefaultTool).Equals("Cut",StringComparison.OrdinalIgnoreCase));
        if (continuous != null && exclude) entity = continuous.With(null, null, null, true, null);
        entity=PreserveShortNativeLine(entity);
        if (!entity.IsValid()) {
            string detail=e.ToString(SaveOptions.DisableFormatting);
            if(detail.Length>DiagnosticEntityCharacterLimit)detail=detail.Substring(0,DiagnosticEntityCharacterLimit)+"...";
            throw new ArgumentException("Invalid native entity: " + e.Name + "; request=" + detail);
        }
        return entity;
    }
    static string SplineKey(XElement e)
    {
        var key=new StringBuilder();
        key.Append(D(e,"tolerance",DefaultSplineTolerance).ToString("R",CultureInfo.InvariantCulture)).Append('|')
            .Append(D(e,"thinError",LegacySplineThinError).ToString("R",CultureInfo.InvariantCulture)).Append('|').Append(B(e,"closed",false));
        foreach(var point in Points(e))key.Append('|').Append(point.X.ToString("R",CultureInfo.InvariantCulture)).Append(',').Append(point.Y.ToString("R",CultureInfo.InvariantCulture));
        return key.ToString();
    }
    static SplineData ConvertSpline(XElement e,string key,Point2d[] source)
    {
        return new SplineData(NativeSpline(source,D(e,"tolerance",DefaultSplineTolerance),B(e,"closed",false),D(e,"thinError",LegacySplineThinError)),source,key);
    }
    static string ShapeKey(XElement e,Point2d[] source)
    {
        var frame=new SplineFrame(source);
        var key=new StringBuilder();key.Append(D(e,"tolerance",DefaultSplineTolerance).ToString("R",CultureInfo.InvariantCulture)).Append('|')
            .Append(D(e,"thinError",LegacySplineThinError).ToString("R",CultureInfo.InvariantCulture)).Append('|').Append(B(e,"closed",false));
        foreach(var point in source) {
            var local=frame.Local(point);
            key.Append('|').Append(Math.Round(local.X,SplineShapeKeyDecimals).ToString("R",CultureInfo.InvariantCulture))
                .Append(',').Append(Math.Round(local.Y,SplineShapeKeyDecimals).ToString("R",CultureInfo.InvariantCulture));
        }
        return key.ToString();
    }
    static bool TryRepositionSpline(SplineData original,XElement request,Point2d[] source,string key,out SplineData result)
    {
        result=null;
        if(source.Length!=original.Source.Length)return false;
        var from=new SplineFrame(original.Source);var to=new SplineFrame(source);
        var candidate=new Spline2d(original.Points.Select(point=>to.World(from.Local(point))),original.Closed);
        if(!IsValidSpline(candidate))return false;
        var curve=new BezierGroup2d(source);
        if(candidate.Start.DistanceTo(curve.Start)>MinimumGeometryDistance||candidate.End.DistanceTo(curve.End)>MinimumGeometryDistance||candidate.IsClosed!=B(request,"closed",false))return false;
        double error=Math.Max(D(request,"tolerance",DefaultSplineTolerance),D(request,"thinError",LegacySplineThinError));
        var sourceDistance=new CurveDistanceQuery(curve);var candidateDistance=new CurveDistanceQuery(candidate);
        if(!curve.GetPoly(new PositiveDouble(error/SplineRefinementFactor)).Points.All(point=>candidateDistance.Within(point,error))||
           !candidate.GetPoly(new PositiveDouble(error/SplineRefinementFactor)).Points.All(point=>sourceDistance.Within(point,error)))return false;
        result=new SplineData(candidate,source,key);return true;
    }
    static SplineData LoadOrConvertSpline(XElement request,string key)
    {
        var source=Points(request).ToArray();SplineData data;
        if(TryReadSplineCache(key,request,source,out data)) {
            Interlocked.Increment(ref diskCacheHits);
            if(reuseEquivalentSplines) {var cached=data;ShapeSplines.TryAdd(ShapeKey(request,source),new Lazy<SplineData>(()=>cached));}
            return data;
        }
        if(reuseEquivalentSplines) {
            var first=ShapeSplines.GetOrAdd(ShapeKey(request,source),ignored=>new Lazy<SplineData>(()=>ConvertSpline(request,key,source))).Value;
            if(first.Key==key)data=first;
            else if(TryRepositionSpline(first,request,source,key,out data))Interlocked.Increment(ref shapeCacheHits);
            else data=ConvertSpline(request,key,source);
        } else data=ConvertSpline(request,key,source);
        WriteSplineCache(key,data);return data;
    }
    static byte[] Hash(byte[] bytes) {using(var sha=SHA256.Create())return sha.ComputeHash(bytes);}
    static byte[] CacheHash(string key) {return Hash(Encoding.UTF8.GetBytes(key));}
    static string CachePath(byte[] hash) {return Path.Combine(splineCacheDirectory,BitConverter.ToString(hash).Replace("-","")+".bin");}
    static void CacheNote(Exception error)
    {if(Interlocked.Exchange(ref cacheWarning,1)==0)Console.WriteLine("CACHE NOTE|Disk cache unavailable; conversion continues normally: "+error.Message.Replace('\r',' ').Replace('\n',' '));}
    static bool TryReadSplineCache(string key,XElement request,Point2d[] source,out SplineData data)
    {
        return TryReadSplineCacheEntry(key,sizeof(bool)+sizeof(int)+MaximumCachedSplinePoints*(long)SplineCachePointBytes,reader=> {
            bool closed=reader.ReadBoolean();
            if(closed!=B(request,"closed",false))throw new InvalidDataException("Invalid cached spline closure.");
            int remaining=MaximumCachedSplinePoints;
            return new SplineData(ReadSplineCachePoints(reader,2,ref remaining),closed,source,key);
        },out data);
    }
    static Point2d[] ReadSplineCachePoints(BinaryReader reader,int minimum,ref int remaining)
    {
        int count=reader.ReadInt32();
        if(count<minimum||count>remaining||count*(long)SplineCachePointBytes>reader.BaseStream.Length-reader.BaseStream.Position)
            throw new InvalidDataException("Invalid spline cache point count.");
        remaining-=count;
        var points=new Point2d[count];
        for(int i=0;i<count;i++) {
            double x=reader.ReadDouble(),y=reader.ReadDouble();
            if(double.IsNaN(x)||double.IsInfinity(x)||double.IsNaN(y)||double.IsInfinity(y))throw new InvalidDataException("Nonfinite cached spline point.");
            points[i]=new Point2d(x,y);
        }
        return points;
    }
    static bool TryReadSplineCacheEntry<T>(string key,long maximumPayload,Func<BinaryReader,T> read,out T data) where T:class
    {
        data=null;if(splineCacheDirectory==null)return false;
        var keyDigest=CacheHash(key);string path=CachePath(keyDigest);
        try {
            if(!File.Exists(path))return false;
            using(var reader=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))) {
                long length=reader.BaseStream.Length;
                if(length<=SplineCacheHeaderBytes||length>SplineCacheHeaderBytes+maximumPayload)throw new InvalidDataException("Invalid spline cache entry length.");
                if(reader.ReadInt32()!=SplineCacheRevision||!reader.ReadBytes(SplineCacheDigestBytes).SequenceEqual(keyDigest))throw new InvalidDataException("Stale spline cache entry.");
                var digest=reader.ReadBytes(SplineCacheDigestBytes);var payload=reader.ReadBytes((int)(length-SplineCacheHeaderBytes));
                if(payload.Length!=length-SplineCacheHeaderBytes)throw new InvalidDataException("Incomplete spline cache entry.");
                if(!digest.SequenceEqual(Hash(payload)))throw new InvalidDataException("Spline cache checksum mismatch.");
                using(var values=new BinaryReader(new MemoryStream(payload))) {
                    var result=read(values);
                    if(values.BaseStream.Position!=payload.Length)throw new InvalidDataException("Unexpected trailing spline cache data.");
                    data=result;return true;
                }
            }
        } catch(FileNotFoundException) {return false;}
        catch(DirectoryNotFoundException) {return false;}
        catch(Exception error) {
            CacheNote(error);try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}return false;
        }
    }
    static void WriteSplineCache(string key,SplineData data)
    {
        if(splineCacheDirectory==null||data.Points.Length>MaximumCachedSplinePoints)return;
        WriteSplineCacheEntry(key,writer=> {writer.Write(data.Closed);WriteSplineCachePoints(writer,data.Points);});
    }
    static void WriteSplineCachePoints(BinaryWriter writer,Point2d[] points)
    {
        writer.Write(points.Length);
        foreach(var point in points){writer.Write(point.X);writer.Write(point.Y);}
    }
    static void WriteSplineCacheEntry(string key,Action<BinaryWriter> write)
    {
        var keyDigest=CacheHash(key);string path=CachePath(keyDigest),stage=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            if(File.Exists(path))return;
            byte[] payload;
            using(var memory=new MemoryStream()) {
                using(var writer=new BinaryWriter(memory,Encoding.UTF8,true))write(writer);
                payload=memory.ToArray();
            }
            using(var writer=new BinaryWriter(new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))) {
                writer.Write(SplineCacheRevision);writer.Write(keyDigest);writer.Write(Hash(payload));writer.Write(payload);
            }
            File.Move(stage,path);
        } catch(Exception error) {if(!File.Exists(path))CacheNote(error);}
        finally {try{if(File.Exists(stage))File.Delete(stage);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    static void PruneSplineCache()
    {
        if(splineCacheDirectory==null)return;
        try {
            foreach(var file in new DirectoryInfo(splineCacheDirectory).GetFiles("*.tmp")) {
                var parts=file.Name.Split('.');Guid identity;
                if(parts.Length==4&&parts[0].Length==64&&parts[0].All(Uri.IsHexDigit)&&parts[1]=="bin"&&
                    Guid.TryParseExact(parts[2],"N",out identity)&&file.LastWriteTimeUtc<DateTime.UtcNow.AddHours(-CacheTemporaryFileAgeHours))file.Delete();
            }
            var files=new DirectoryInfo(splineCacheDirectory).GetFiles("*.bin").Where(file=>
                Path.GetFileNameWithoutExtension(file.Name).Length==64&&Path.GetFileNameWithoutExtension(file.Name).All(Uri.IsHexDigit)).OrderBy(file=>file.LastWriteTimeUtc).ToArray();
            long size=files.Sum(file=>file.Length),limit=splineCacheMegabytes*1024L*1024L;
            foreach(var file in files) {if(size<=limit)break;long length=file.Length;file.Delete();size-=length;}
        } catch(Exception error) {CacheNote(error);}
    }
    static Spline2d CachedNativeSpline(XElement e)
    {
        SplineData data;
        if(RequestedSplines.TryGetValue(e,out data))return data.Create();
        string key=SplineKey(e);
        if(!ConvertedSplines.TryGetValue(key,out data))ConvertedSplines.Add(key,data=LoadOrConvertSpline(e,key));
        // Native entities are transformed in place later; never share a mutable spline between patterns.
        return data.Create();
    }
    static XElement NativeSplineSection(XElement original,Point2d[] controls)
    {
        var section=new XElement(original.Name,original.Attributes(),controls.Select(point=>
            new XElement("P",new XAttribute("x",point.X),new XAttribute("y",point.Y))));
        section.SetAttributeValue("closed",false);
        section.SetAttributeValue("thinError",0);
        return section;
    }
    static Point2d Midpoint(Point2d a,Point2d b)
    { return new Point2d(a.X+(b.X-a.X)*.5,a.Y+(b.Y-a.Y)*.5); }
    static void SplitCubicPath(Point2d[] controls,out Point2d[] left,out Point2d[] right)
    {
        if(controls.Length==4) {
            // De Casteljau subdivision changes the parameter intervals, not the path.
            var a=Midpoint(controls[0],controls[1]);var b=Midpoint(controls[1],controls[2]);var c=Midpoint(controls[2],controls[3]);
            var d=Midpoint(a,b);var e=Midpoint(b,c);var join=Midpoint(d,e);
            left=new[]{controls[0],a,d,join};right=new[]{join,e,c,controls[3]};return;
        }
        int split=3*((controls.Length-1)/6);
        double strongest=SplineRecoveryCornerCosine;
        for(int k=3;k<controls.Length-1;k+=3) {
            double ax=controls[k].X-controls[k-1].X,ay=controls[k].Y-controls[k-1].Y;
            double bx=controls[k+1].X-controls[k].X,by=controls[k+1].Y-controls[k].Y;
            double length=Math.Sqrt(ax*ax+ay*ay)*Math.Sqrt(bx*bx+by*by);
            if(length<=MinimumGeometryDistance*MinimumGeometryDistance)continue;
            double cosine=(ax*bx+ay*by)/length;
            if(cosine<strongest){strongest=cosine;split=k;}
        }
        left=controls.Take(split+1).ToArray();right=controls.Skip(split).ToArray();
    }
    static void FitSplineSections(XElement original,Point2d[] controls,ref int remaining,List<SplineData> sections)
    {
        Point2d[] left,right;
        SplitCubicPath(controls,out left,out right);
        FitSplineSection(original,left,ref remaining,sections);
        FitSplineSection(original,right,ref remaining,sections);
    }
    static void FitSplineSection(XElement original,Point2d[] controls,ref int remaining,List<SplineData> sections)
    {
        if(remaining--<=0)throw new SplineFitException();
        var request=NativeSplineSection(original,controls);
        try { sections.Add(LoadOrConvertSpline(request,SplineKey(request))); }
        catch(SplineFitException) { FitSplineSections(original,controls,ref remaining,sections); }
    }
    static bool SameSplineCachePoint(Point2d a,Point2d b) {return a.X==b.X&&a.Y==b.Y;}
    static bool TryReadSplineRecovery(string key,XElement original,out List<SplineData> sections)
    {
        return TryReadSplineCacheEntry(key,sizeof(int)*(1+2*MaximumSplineRecoveryFits)+MaximumCachedSplinePoints*(long)SplineCachePointBytes,reader=> {
            int count=reader.ReadInt32(),remaining=MaximumCachedSplinePoints;
            if(count<2||count>MaximumSplineRecoveryFits)throw new InvalidDataException("Invalid spline recovery section count.");
            var source=Points(original).ToArray();
            var result=new List<SplineData>(count);
            var end=source[0];
            for(int index=0;index<count;index++) {
                var controls=ReadSplineCachePoints(reader,4,ref remaining);
                if((controls.Length-1)%3!=0||!SameSplineCachePoint(end,controls[0]))throw new InvalidDataException("Invalid spline recovery join.");
                end=controls[controls.Length-1];
                var points=ReadSplineCachePoints(reader,2,ref remaining);
                result.Add(new SplineData(points,false,controls,SplineKey(NativeSplineSection(original,controls))));
            }
            if(!SameSplineCachePoint(end,source[source.Length-1]))throw new InvalidDataException("Invalid spline recovery end point.");
            return result;
        },out sections);
    }
    static void WriteSplineRecovery(string key,List<SplineData> sections)
    {
        if(splineCacheDirectory==null||sections.Sum(section=>(long)section.Source.Length+section.Points.Length)>MaximumCachedSplinePoints)return;
        WriteSplineCacheEntry(key,writer=> {
            writer.Write(sections.Count);
            foreach(var section in sections) {
                WriteSplineCachePoints(writer,section.Source);
                WriteSplineCachePoints(writer,section.Points);
            }
        });
    }
    static bool PrepareSplines(XElement request,bool requireRetained)
    {
        var curves=request.Elements("Table").Elements("Pattern").Elements("BezierGroup").Where(e=>B(e,"nativeSpline",false)).ToArray();
        var unique=curves.GroupBy(SplineKey,StringComparer.Ordinal).Select(group=>new {Key=group.Key,Element=group.First(),Elements=group.ToArray()}).ToArray();
        entityProgressStart=unique.Length==0?SplineProgressStart:SplineProgressEnd;
        int workers=int.Parse(S(request,"conversionWorkers",DefaultConversionWorkers.ToString(CultureInfo.InvariantCulture)),CultureInfo.InvariantCulture);
        if(workers<1||workers>MaximumConversionWorkers)throw new ArgumentException("Conversion workers must be between 1 and "+MaximumConversionWorkers+".");
        workers=Math.Min(workers,Math.Max(1,unique.Length));
        var results=new SplineData[unique.Length];var repairs=new List<SplineData>[unique.Length];int finished=0;var progressLock=new object();
        try {
            Parallel.For(0,unique.Length,new ParallelOptions {MaxDegreeOfParallelism=workers},index=> {
                var original=unique[index].Element;
                try {
                    string key=unique[index].Key,recoveryKey=SplineRecoveryCachePrefix+key;
                    List<SplineData> sections;
                    if(TryReadSplineRecovery(recoveryKey,original,out sections)) {
                        Interlocked.Increment(ref recoveryCacheHits);
                        repairs[index]=sections;
                    } else {
                        try { results[index]=LoadOrConvertSpline(original,key); }
                        catch(SplineFitException) {
                            int remaining=MaximumSplineRecoveryFits;
                            sections=new List<SplineData>();
                            FitSplineSections(original,Points(original).ToArray(),ref remaining,sections);
                            WriteSplineRecovery(recoveryKey,sections);
                            repairs[index]=sections;
                        }
                    }
                }
                catch(Exception error) { throw new InvalidDataException("Spline in pattern '"+S(unique[index].Element.Parent,"name","Rhino pattern")+"': "+error.Message,error); }
                lock(progressLock) {
                    finished++;
                    Progress(SplineProgressStart+finished*(SplineProgressEnd-SplineProgressStart)/Math.Max(1,unique.Length),"Converting native splines "+finished+" / "+unique.Length);
                }
            });
        } catch(AggregateException error) { throw error.Flatten().InnerExceptions[0]; }
        var recovered=new HashSet<string>(StringComparer.Ordinal);
        for(int index=0;index<unique.Length;index++) {
            if(results[index]==null) {
                foreach(var element in unique[index].Elements) {
                    recovered.Add(S(element.Parent,"name","Rhino pattern"));
                    var sections=repairs[index].Select(data=> {
                        var section=NativeSplineSection(element,data.Source);
                        ConvertedSplines[data.Key]=data;RequestedSplines.Add(section,data);
                        return section;
                    }).ToArray();
                    element.ReplaceWith(sections);
                    totalEntities+=sections.Length-1;
                }
                continue;
            }
            ConvertedSplines.Add(unique[index].Key,results[index]);foreach(var element in unique[index].Elements)RequestedSplines.Add(element,results[index]);
        }
        foreach(string name in recovered.OrderBy(name=>name,StringComparer.Ordinal))
            Console.WriteLine("SPLINE SECTIONS|"+name.Replace('\r',' ').Replace('\n',' '));
        PruneSplineCache();
        Console.WriteLine("CACHE|splines="+curves.Length+" unique="+unique.Length+" reused="+(curves.Length-unique.Length)+" diskHits="+diskCacheHits+" recoveryHits="+recoveryCacheHits+" shapeHits="+shapeCacheHits+" workers="+workers);
        if(!requireRetained||unique.Length==0)return true;
        return splineCacheDirectory!=null&&Enumerable.Range(0,unique.Length).All(index=>
            File.Exists(CachePath(CacheHash(repairs[index]==null?unique[index].Key:SplineRecoveryCachePrefix+unique[index].Key))));
    }
    static bool IsValidSpline(Spline2d spline)
    {
        return spline.GetEntity(SplineValidationLayer,NoLayers,null,NoDynamic).IsValid();
    }
    static Spline2d NativeSpline(Point2d[] controls,double tolerance,bool closed,double thinError)
    {
        if(tolerance<=0)throw new ArgumentException("Spline tolerance must be positive inches.");
        var source=new BezierGroup2d(controls);
        double sampling=tolerance/SplineRefinementFactor;
        var sourceSamples=source.GetPoly(new PositiveDouble(sampling)).Points.ToArray();
        double interpolation=Math.Min(NativeDistanceInterpolation,sampling);
        var sourceDistance=new CurveDistanceQuery(source,interpolation);
        Func<Spline2d,bool> matches=candidate=> {
            if(!IsValidSpline(candidate)||candidate.IsClosed!=closed||
                candidate.Start.DistanceTo(source.Start)>MinimumGeometryDistance||candidate.End.DistanceTo(source.End)>MinimumGeometryDistance)return false;
            var samples=candidate.GetPoly(new PositiveDouble(tolerance/SplineRefinementFactor)).Points;
            var splineDistance=new CurveDistanceQuery(candidate,interpolation);
            return splineDistance.WithinAll(sourceSamples,tolerance)&&sourceDistance.WithinAll(samples.ToArray(),tolerance);
        };
        // The cubic spans of an imported native spline already meet at its original fit points.
        var knots=controls.Where((point,index)=>index%3==0).ToList();
        if(closed&&knots[0].DistanceTo(knots[knots.Count-1])<=MinimumGeometryDistance)knots.RemoveAt(knots.Count-1);
        if(knots.Count>= (closed?3:2)) {
            try {
                var original=new Spline2d(knots,closed);
                if(matches(original))return ThinSpline(source,original,thinError,sourceDistance);
            } catch(ArgumentException) {
                // Arbitrary Rhino cubics need not be fit-point interpolation splines.
            }
        }
        for(int attempt=0;attempt<SplineConversionAttempts;attempt++,sampling/=SplineRefinementFactor) {
            var spline=source.AsSpline(new PositiveDouble(sampling));
            if(spline.IsClosed!=closed)spline=new Spline2d(spline.ControlPoints,closed);
            if(matches(spline))return ThinSpline(source,spline,thinError,sourceDistance);
        }
        throw new SplineFitException();
    }
    static Spline2d ThinSpline(BezierGroup2d source,Spline2d spline,double error,CurveDistanceQuery sourceDistance)
    {
        if(error<0)throw new ArgumentException("Curve thinning error must be nonnegative inches.");
        if(error==0)return spline;
        int original=spline.ControlPoints.Count();
        var sourcePoints=source.GetPoly(new PositiveDouble(error/SplineRefinementFactor)).Points.ToArray();
        double trialError=error;
        for(int attempt=0;attempt<SplineConversionAttempts;attempt++,trialError/=SplineRefinementFactor)
        {
            var candidate=spline.Thin(new PositiveDouble(trialError));
            if(!IsValidSpline(candidate)||candidate.IsClosed!=spline.IsClosed||
                candidate.Start.DistanceTo(spline.Start)>MinimumGeometryDistance||candidate.End.DistanceTo(spline.End)>MinimumGeometryDistance)continue;
            if(candidate.ControlPoints.Count()>=original)return spline;
            var points=candidate.GetPoly(new PositiveDouble(error/SplineRefinementFactor)).Points;
            var candidateDistance=new CurveDistanceQuery(candidate);
            if(candidateDistance.WithinAll(sourcePoints,error)&&sourceDistance.WithinAll(points.ToArray(),error))
            {
                Console.WriteLine("SPLINE THIN points="+original+"->"+candidate.ControlPoints.Count()+" maxErrorInches="+error.ToString("R",CultureInfo.InvariantCulture));
                return candidate;
            }
        }
        Console.WriteLine("SPLINE THIN kept original to preserve endpoints and requested error.");
        return spline;
    }
    static bool IsEditableText(Entity entity) { return entity is TextEntity || entity is FontEntity; }

    static DiscreteEntity TextFromRequest(XElement e,Layer layer,Point2d center,double rotation)
    {
        double height=D(e,"height",DefaultTextHeight);
        if(height<=0)throw new ArgumentException("Text height must be positive.");
        string family=S(e,"fontFamily","");
        if(String.IsNullOrWhiteSpace(family))return new TextEntity(layer,NoLayers,center,rotation,e.Value,height,D(e,"characterRotation",0));
        var style=System.Drawing.FontStyle.Regular;
        if(B(e,"fontBold",false))style|=System.Drawing.FontStyle.Bold;
        if(B(e,"fontItalic",false))style|=System.Drawing.FontStyle.Italic;
        System.Drawing.Font font;
        try {font=new System.Drawing.Font(family,NativeFontPointSize,style,System.Drawing.GraphicsUnit.Point);}
        catch(ArgumentException) {
            if(style==System.Drawing.FontStyle.Regular)throw;
            font=new System.Drawing.Font(family,NativeFontPointSize,System.Drawing.FontStyle.Regular,System.Drawing.GraphicsUnit.Point);
        }
        try {
            var text=new FontEntity(layer,NoLayers,center,rotation,e.Value,font,height,new Point2d(1,1));
            return text.WithHeight(height);
        }
        catch {font.Dispose();throw;}
    }

    static IEnumerable<Entity> EntitiesFromRequest(XElement e)
    {
        if(e.Name.LocalName.Equals("Text",StringComparison.OrdinalIgnoreCase) && B(e,"mirrorY",false)) {
            Layer layer=ToolLayer(e);
            // TextEntity.Transform discards reflections and regenerates upright
            // glyphs. Preserve mirrored labels as native font stroke geometry.
            var text=TextFromRequest(e,layer,new Point2d(0,0),0);
            var transform=new Transform2d();
            transform.Scale(1,-1);transform.Rotate(D(e,"rotation",0));transform.Translate(P(e));
            int count=0;
            foreach(var primitive in text.AbsolutePrimitives) {
                Entity stroke=primitive.Clone();
                if(!stroke.Transform(transform))throw new InvalidOperationException("Could not mirror native text stroke.");
                var continuous=stroke as ContinuousEntity;
                if(continuous!=null && B(e,"excludeFromPerimeter",true))stroke=continuous.With(null,null,null,true,null);
                stroke=PreserveShortNativeLine(stroke);
                if(!stroke.IsValid())throw new InvalidDataException("Mirrored native text stroke is invalid.");
                count++;yield return stroke;
            }
            Console.WriteLine("TEXT MIRROR FLATTENED native-strokes="+count);
        } else yield return EntityFromRequest(e);
    }
    static List<Entity> ReplaceWithNativeEffects(XElement pattern,List<Tuple<string,Entity>> flat,bool clipboard,out bool incomplete)
    {
        var replaced=new HashSet<string>(StringComparer.Ordinal);
        var thinnedSeams=new HashSet<string>(StringComparer.Ordinal);
        bool preferThinning=pattern.Document!=null&&B(pattern.Document.Root,"forceSplineThinning",false);
        var requested=new HashSet<string>(S(pattern,"effectOrigins","").Split(new[]{';'},StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);
        var native=new List<Entity>();
        var referenceRequests=pattern.Elements().Where(node=>node.Name=="BezierGroup"&&B(node,"nativeSpline",false))
            .ToLookup(node=>S(node,"origin",""));
        var references=new Dictionary<string,Entity[]>(StringComparer.Ordinal);
        Func<bool> canSearch=()=>!clipboard||ProgressClock.ElapsedMilliseconds<ClipboardEffectSearchMilliseconds;
        foreach(var recipe in pattern.Elements("EffectSet")) {
            var ids=new HashSet<string>(S(recipe,"replace","").Split(new[]{';'},StringSplitOptions.RemoveEmptyEntries),StringComparer.Ordinal);
            requested.UnionWith(ids);
            if(preferThinning&&recipe.Elements("Source").Elements("Seam").Any()&&
                (recipe.Descendants("BezierGroup").Any(IsThinnedSpline)||ids.Any(id=>referenceRequests[id].Any(IsThinnedSpline)))) {
                thinnedSeams.UnionWith(ids);
                Console.WriteLine("THINNED SEAM CURVES|"+S(pattern,"name","Rhino pattern"));
                continue;
            }
            if(ids.Count==0||ids.Overlaps(replaced)||!canSearch())continue;
            var expected=flat.Where(item=>ids.Contains(item.Item1)).ToArray();
            if(expected.Select(item=>item.Item1).Distinct().Count()!=ids.Count)continue;
            List<Entity> candidate;
            try {
                // Compare against the prepared path before display/editing splines are thinned.
                var validation=expected.GroupBy(item=>item.Item1,StringComparer.Ordinal).SelectMany(group=>{
                    Entity[] unthinned;
                    if(!references.TryGetValue(group.Key,out unthinned))
                        references[group.Key]=unthinned=referenceRequests[group.Key].Select(node=>EntityFromRequest(node,true)).ToArray();
                    return group.Where(item=>!(item.Item2 is SplineEntity)||unthinned.Length==0)
                        .Concat(unthinned.Select(curve=>Tuple.Create(group.Key,curve)));
                }).ToArray();
                candidate=TryNativeEffectSet(recipe,validation,canSearch);
            } catch(Exception error) {
                Console.WriteLine("Native effect reference declined: "+error.Message);
                continue;
            }
            if(candidate==null)continue;
            replaced.UnionWith(ids);
            native.AddRange(candidate);
        }
        incomplete=requested.Any(id=>!replaced.Contains(id)&&!thinnedSeams.Contains(id));
        if(native.Count==0)return null;
        var curves=native.OfType<ContinuousEntity>().ToArray();
        Console.WriteLine("NATIVE EFFECTS|"+S(pattern,"name","Rhino pattern")+"|seams="+curves.Count(curve=>curve.HasSeam)+
            " notches="+curves.Sum(curve=>curve.DynamicEntities.OfType<NativeNotch>().Count()));
        native.AddRange(flat.Where(item=>!replaced.Contains(item.Item1)).Select(item=>item.Item2.Clone()));
        return native;
    }

    static List<Entity> TryNativeEffectSet(XElement recipe,Tuple<string,Entity>[] expected,Func<bool> canSearch)
    {
        bool retryAtSourceFit,retryClosedFit;
        string failure;
        var result=TryNativeEffectSet(recipe,expected,canSearch,NativeEffectSplineFitDivisor,out retryAtSourceFit,out retryClosedFit,out failure);
        if(result==null&&retryAtSourceFit&&canSearch()) {
            // PatternSmith can offset different fits of the same sew path differently near a sharp turn.
            // Retry the original fit, but require the same sew, cut and notch verification.
            result=TryNativeEffectSet(recipe,expected,canSearch,0,out retryAtSourceFit,out retryClosedFit,out failure);
            if(result!=null)Console.WriteLine("NATIVE EFFECT FIT|Reconstructed at the source spline tolerance.");
        }
        if(result==null&&retryClosedFit&&canSearch()) {
            result=TryNativeEffectSet(recipe,expected,canSearch,NativeClosedSeamFitDivisor,out retryAtSourceFit,out retryClosedFit,out failure);
            if(result!=null)Console.WriteLine("NATIVE EFFECT FIT|Refined the sew line of a closed seam.");
        }
        if(result==null&&canSearch()) {
            // Keep the rest of the sew line at the original fit. Only the adjacent spans can destabilize this corner.
            var corners=recipe.Elements("Source").Where(item=>item.Element("Seam")!=null&&item.Element("Seam").Attribute("StartStyle")!=null)
                .Select(item=>item.Elements().Where(node=>node.Name!="Seam"&&node.Name!="Notch").ToArray())
                .Where(geometry=>geometry.Length>1).SelectMany(geometry=>geometry)
                .Where(node=>node.Name=="BezierGroup"&&B(node,"nativeSpline",false)).Take(NativeEffectCornerFitAttempts);
            foreach(var span in corners) {
                if(!canSearch())break;
                result=TryNativeEffectSet(recipe,expected,canSearch,0,out retryAtSourceFit,out retryClosedFit,out failure,span);
                if(result==null)continue;
                Console.WriteLine("NATIVE EFFECT FIT|Refined one spline span at an allowance corner.");
                break;
            }
        }
        if(result==null&&failure!=null)Console.WriteLine("Native effect candidate declined: "+failure);
        return result;
    }

    static List<Entity> TryNativeEffectSet(XElement recipe,Tuple<string,Entity>[] expected,Func<bool> canSearch,int fitDivisor,
        out bool retryAtSourceFit,out bool retryClosedFit,out string failure,XElement refinedSpan=null)
    {
        failure=null;
        retryAtSourceFit=false;
        retryClosedFit=false;
        double tolerance=D(recipe,"tolerance",DefaultSplineTolerance);
        if(tolerance<=0)return null;
        bool hasSeam=recipe.Elements("Source").Any(node=>node.Element("Seam")!=null);
        var styles=new[]{SeamStyle.Square,SeamStyle.Extend,SeamStyle.Slant,SeamStyle.Mirror,SeamStyle.Return};
        var sourceItems=recipe.Elements("Source").ToArray();
        var sourceGeometry=sourceItems.Select(item=>item.Elements().Where(node=>node.Name!="Seam"&&node.Name!="Notch").ToArray()).ToArray();
        var stylePairs=styles.SelectMany(start=>styles.Select(end=>Tuple.Create(start,end)))
            .OrderBy(pair=>pair.Item1==pair.Item2?0:1);
        bool authored=hasSeam&&sourceItems.Where(item=>item.Element("Seam")!=null).All(item=>item.Element("Seam").Attribute("StartStyle")!=null);
        bool tightened=false;
        var bases=sourceGeometry.Select(geometry=>geometry
            .Select(element=> {
                if(element.Name!="BezierGroup"||!B(element,"nativeSpline",false))return EntityFromRequest(element) as ContinuousEntity;
                var source=new XElement(element);
                source.SetAttributeValue("thinError",0);
                double fit=D(source,"tolerance",DefaultSplineTolerance);
                double fitLimit=element==refinedSpan?tolerance/NativeEffectCornerFitDivisor:
                    fitDivisor>0?tolerance/fitDivisor:fit;
                if(fitLimit<fit) {
                    source.SetAttributeValue("tolerance",fitLimit);
                    try {
                        var curve=EntityFromRequest(source) as ContinuousEntity;
                        tightened=true;
                        return curve;
                    }
                    catch(SplineFitException) { source.SetAttributeValue("tolerance",fit); }
                    catch(InvalidDataException) { source.SetAttributeValue("tolerance",fit); }
                }
                return EntityFromRequest(source) as ContinuousEntity;
            }).ToArray()).ToArray();
        retryAtSourceFit=hasSeam&&tightened;
        if(bases.Any(sources=>sources.Length==0||sources.Any(source=>source==null)))
            throw new InvalidDataException("A native effect requires continuous source geometry.");
        bool openSeam=hasSeam&&HasOpenSeamChain(sourceItems,bases,tolerance/NativeEffectSamplingDivisor);
        bool reflected=hasSeam&&B(recipe.Parent,"sourceFlipped",false);
        var directions=hasSeam&&!openSeam?ClosedSeamDirections(sourceItems,bases,tolerance,reflected):null;
        retryClosedFit=directions!=null&&sourceGeometry.SelectMany(spans=>spans).Any(span=>span.Name=="BezierGroup"&&B(span,"nativeSpline",false));
        double edgeTolerance=D(recipe.Document.Root,"nativeSeamEdgeTolerance",DefaultNativeSeamEdgeTolerance);
        var seamLayers=new HashSet<Guid>();
        if(edgeTolerance>tolerance) {
            seamLayers.UnionWith(sourceItems.SelectMany(item=>item.Elements("Seam")).Select(seam=>ToolLayer(seam).Id));
            // A tool shared with the original sew path stays at the normal tolerance.
            seamLayers.ExceptWith(bases.SelectMany(sources=>sources).Select(source=>source.Layer.Id));
        }
        Entity[] cutCheck=reflected?ReflectEffectGeometry(expected.Select(item=>item.Item2)):expected.Select(item=>item.Item2).ToArray();
        Func<IEnumerable<Entity>,bool> matches=trial=>NativeGeometryMatches(
            ExpandNativeEffects(reflected?ReflectEffectGeometry(trial):trial),cutCheck,tolerance,seamLayers,edgeTolerance);
        // On a guide-only tool, seam style and side cannot change the original sew line.
        if(hasSeam&&!sourceItems.Any(item=>item.Element("Seam")==null&&
            item.Elements("Notch").Any(notch=>ImportNotchExecution(notch)==NativeNotchExecution.Inline))) {
            var effectLayers=new HashSet<Guid>(sourceItems.SelectMany(item=>item.Elements())
                .Where(node=>node.Name=="Seam"||node.Name=="Notch").Select(node=>ToolLayer(node).Id));
            foreach(var guides in bases.SelectMany(sources=>sources).Where(source=>!effectLayers.Contains(source.Layer.Id))
                .GroupBy(source=>source.Layer.Id)) {
                if(!NativeGeometryMatches(guides,expected.Select(item=>item.Item2).Where(entity=>entity.Layer.Id==guides.Key),tolerance)) {
                    failure="The sew path differs from the prepared geometry.";
                    return null;
                }
            }
        }
        foreach(var style in openSeam&&!authored?stylePairs:stylePairs.Take(1))
        foreach(int sign in hasSeam&&!authored?new[]{1,-1}:new[]{1}) {
            if(!canSearch())break;
            try {
                var result=BuildNativeEffectGeometry(sourceItems,bases,expected,tolerance,style,sign,authored,directions);
                if(matches(result)) {
                    if(directions!=null&&directions.Any(spans=>spans.Any(reverse=>reverse)))
                        Console.WriteLine("NATIVE EFFECT FIT|Verified the original paths with a counterclockwise closed seam.");
                    return CompactNativeEffectGeometry(sourceItems,sourceGeometry,bases,result,expected,tolerance,style,sign,authored,
                        matches,canSearch,refinedSpan,directions);
                }
                failure="Its generated paths differ from the prepared geometry or tools.";
            } catch(Exception error) {
                if(failure==null)failure=error.Message;
            }
        }
        return null;
    }

    static Entity[] ReflectEffectGeometry(IEnumerable<Entity> entities)
    {
        var mirror=new Transform2d();mirror.Scale(1,-1);
        return entities.Select(entity=> {
            var copy=entity.Clone();
            if(!copy.Transform(mirror))throw new InvalidDataException("Could not verify the native effect in the unmirrored pattern.");
            return copy;
        }).ToArray();
    }

    static bool[][] ClosedSeamDirections(XElement[] items,ContinuousEntity[][] bases,double tolerance,bool reflected)
    {
        var spans=bases.SelectMany((sources,i)=>sources.Select((curve,j)=>new {Curve=curve,Source=i,Span=j}))
            .Where(span=>items[span.Source].Element("Seam")!=null).ToArray();
        if(spans.Length==0)return null;
        var reversed=new bool[spans.Length];
        var loop=BuildSampledLoop(spans.Select(span=>span.Curve),new PositiveDouble(tolerance/NativeEffectSamplingDivisor),tolerance,reversed);
        if(loop==null)return null;
        var points=loop.Points.ToArray();var origin=points[0];double area=0;
        for(int i=1;i<points.Length;i++)
            area+=(points[i-1].X-origin.X)*(points[i].Y-origin.Y)-(points[i-1].Y-origin.Y)*(points[i].X-origin.X);
        if(Math.Abs(area)<=tolerance*tolerance)return null;
        // In stored pattern coordinates the outside seam must run counterclockwise, including mirrored copies.
        bool reverseLoop=(area<0)!=reflected;
        var directions=bases.Select(spansInSource=>new bool[spansInSource.Length]).ToArray();
        for(int i=0;i<spans.Length;i++)directions[spans[i].Source][spans[i].Span]=reversed[i]!=reverseLoop;
        return directions;
    }

    static bool HasOpenSeamChain(XElement[] items,ContinuousEntity[][] bases,double endpointTolerance)
    {
        // Use the path sampling tolerance to classify the chain, not to move endpoints or accept an offset.
        var spans=bases.Where((sources,index)=>items[index].Element("Seam")!=null)
            .SelectMany(sources=>sources).Where(source=>!source.IsClosed).ToArray();
        if(spans.Length<2)return spans.Length!=0;
        var endpoints=spans.SelectMany(span=>new[]{span.Start,span.End}).ToArray();
        if(endpoints.All(point=>endpoints.Where(other=>other.DistanceTo(point)<=endpointTolerance).Take(3).Count()==2))return false;
        var chain=new EntityCollection(spans).GetGroupedEntities(PerimeterOptions.OnlyContinuous);
        return !chain.PerimeterIsClosed||chain.Perimeter.Count!=spans.Length;
    }

    static List<Entity> BuildNativeEffectGeometry(XElement[] items,ContinuousEntity[][] bases,Tuple<string,Entity>[] expected,
        double tolerance,Tuple<SeamStyle,SeamStyle> style,int sign,bool authored,bool[][] directions)
    {
        var result=new List<Entity>();
        for(int index=0;index<items.Length;index++) {
            var item=items[index];
            var sources=bases[index].Select(source=>(ContinuousEntity)source.Clone()).ToArray();
            var allowance=item.Element("Seam");
            if(allowance!=null) {
                var layer=ToolLayer(allowance);
                var seam=new Seam(layer,sign*D(allowance,"Width",0),
                    authored?ReadEffectChoice<SeamStyle>(allowance,"StartStyle"):style.Item1,
                    authored?ReadEffectChoice<SeamStyle>(allowance,"EndStyle"):style.Item2);
                for(int i=0;i<sources.Length;i++)
                    sources[i]=sources[i].With(null,seam,null,ToolMap[layer].ProcessType==ProcessType.Cut?(bool?)false:null,null);
            }
            var dynamics=sources.Select(_=>new List<DynamicEntity>()).ToArray();
            foreach(var request in item.Elements("Notch")) {
                bool placed=false;
                for(int i=0;i<sources.Length;i++) {
                    var notch=CreateExportNotch(sources[i],request,expected,tolerance);
                    if(notch==null)continue;
                    dynamics[i].Add(notch);placed=true;break;
                }
                if(!placed)throw new InvalidDataException("The editable notch does not match its prepared strokes.");
            }
            for(int i=0;i<sources.Length;i++) {
                var source=sources[i];
                if(dynamics[i].Count>0)source=source.With(dynamicEntities:new ReadOnlyCollection<DynamicEntity>(dynamics[i]));
                if(directions!=null&&directions[index][i]&&source.HasSeam) {
                    // Reverse swaps the ends but keeps the signed width. The seam must still cut on the same side.
                    double width=source.Seam.Width;
                    source.Reverse();
                    source=source.With(seam:source.Seam.WithWidth(-width));
                }
                if(!source.IsValid())throw new InvalidDataException("An editable effect made its source invalid.");
                result.Add(source);
            }
        }
        return result;
    }

    static List<Entity> CompactNativeEffectGeometry(XElement[] items,XElement[][] geometry,ContinuousEntity[][] bases,
        List<Entity> verified,Tuple<string,Entity>[] expected,double tolerance,Tuple<SeamStyle,SeamStyle> style,int sign,bool authored,
        Func<IEnumerable<Entity>,bool> matches,Func<bool> canSearch,XElement refinedSpan,bool[][] directions)
    {
        for(int i=0;i<bases.Length;i++)
        for(int j=0;j<bases[i].Length;j++) {
            if(!canSearch())return verified;
            var source=bases[i][j] as SplineEntity;
            if(source==null)continue;
            var spline=source.Geometry;
            int count=spline.ControlPoints.Count();
            if(count<=NativeEffectCompactPointThreshold)continue;
            double requested=D(geometry[i][j],"thinError",LegacySplineThinError);
            if(requested<=0)continue;
            Func<Spline2d,bool> accept=thin=> {
                if(!canSearch())return false;
                bool accepted=false;
                var previous=(SplineEntity)bases[i][j];
                try {
                    int reduced=thin.ControlPoints.Count();
                    int previousCount=previous.Geometry.ControlPoints.Count();
                    if(reduced>=previousCount||thin.IsClosed!=spline.IsClosed||
                        thin.Start.DistanceTo(spline.Start)>MinimumGeometryDistance||thin.End.DistanceTo(spline.End)>MinimumGeometryDistance)
                        return false;
                    var candidate=thin.GetEntity(source.Layer,NoLayers,null,NoDynamic) as ContinuousEntity;
                    if(candidate==null||!candidate.IsValid())return false;
                    if(requested<tolerance&&!NativeGeometryMatches(new[]{candidate},new[]{source},requested))return false;
                    bases[i][j]=candidate.With(null,null,null,source.ExcludeFromPerimeter,null);
                    var trial=BuildNativeEffectGeometry(items,bases,expected,tolerance,style,sign,authored,directions);
                    if(!matches(trial))return false;
                    verified=trial;accepted=true;
                    Console.WriteLine("NATIVE EFFECT SPLINE THIN points="+previousCount+"->"+reduced);
                    return true;
                } catch(InvalidDataException) {
                    // A thinner spline may move its offset or dynamic notch beyond tolerance.
                } catch(ArgumentException) {
                    // The SDK can reject a degenerate thinned result.
                } catch(InvalidOperationException) {
                    // A candidate can invalidate a native join even when the source spline is valid.
                } finally {
                    if(!accepted)bases[i][j]=previous;
                }
                return false;
            };

            if(geometry[i][j]==refinedSpan&&!spline.IsClosed&&count>=NativeEffectRegionalPointThreshold&&
                CompactSplineRegions(spline,accept,canSearch))continue;
            var anchors=items[i].Elements("Notch").Select(node=>P(node.Element("P"))).ToArray();
            if(anchors.Length>0 && CompactSplineAtNotches(spline,anchors,tolerance,accept))continue;
            double error=Math.Min(requested,tolerance);
            for(int attempt=0;attempt<NativeEffectCompactAttempts&&canSearch();attempt++,error/=2) {
                try { if(accept(spline.Thin(new PositiveDouble(error))))break; }
                catch(ArgumentException) { }
                catch(InvalidOperationException) { }
            }
        }
        return verified;
    }

    static bool CompactSplineRegions(Spline2d spline,Func<Spline2d,bool> accept,Func<bool> canSearch)
    {
        var points=spline.ControlPoints.ToArray();
        var keep=Enumerable.Repeat(true,points.Length).ToArray();
        var blocks=new Stack<Tuple<int,int>>();
        int first=NativeEffectEndpointKnots,last=points.Length-NativeEffectEndpointKnots;
        int middle=(first+last)/2;
        blocks.Push(Tuple.Create(first,middle));
        blocks.Push(Tuple.Create(middle,last));
        bool improved=false;
        int attempts=0;
        while(blocks.Count>0&&attempts<NativeEffectRegionalAttempts&&canSearch()) {
            var block=blocks.Pop();
            bool reduced=false;
            foreach(int stride in NativeEffectRegionalStrides) {
                if(attempts>=NativeEffectRegionalAttempts||!canSearch())break;
                var next=(bool[])keep.Clone();
                int removed=0;
                for(int i=block.Item1;i<block.Item2;i++)
                    if(next[i]&&(i-block.Item1)%stride!=0) {next[i]=false;removed++;}
                if(removed<NativeEffectRegionalMinimumReduction)continue;
                attempts++;
                try {
                    var fit=new Spline2d(points.Where((point,i)=>next[i]),spline.IsClosed);
                    if(!accept(fit))continue;
                } catch(ArgumentException) {continue;}
                keep=next;
                improved=reduced=true;
                break;
            }
            if(!reduced&&block.Item2-block.Item1>=NativeEffectRegionalSplitKnots) {
                // Leave an offset-sensitive region dense, but still try reducing the rest of the curve.
                middle=(block.Item1+block.Item2)/2;
                blocks.Push(Tuple.Create(block.Item1,middle));
                blocks.Push(Tuple.Create(middle,block.Item2));
            }
        }
        return improved;
    }

    static bool CompactSplineAtNotches(Spline2d spline,Point2d[] anchors,double tolerance,Func<Spline2d,bool> accept)
    {
        var points=spline.ControlPoints.ToArray();
        var locked=new HashSet<int>();
        var guide=new CurveDistanceQuery(spline.GetPoly(new PositiveDouble(tolerance/NativeEffectSamplingDivisor)).Points.ToArray());
        foreach(var anchor in anchors) {
            if(!guide.Within(anchor,tolerance))continue;
            int closest=0;
            for(int i=1;i<points.Length;i++)
                if(points[i].DistanceTo(anchor)<points[closest].DistanceTo(anchor))closest=i;
            for(int i=closest-NativeEffectNotchKnotRadius;i<=closest+NativeEffectNotchKnotRadius;i++)
                if(spline.IsClosed)locked.Add((i+points.Length)%points.Length);
                else if(i>=0&&i<points.Length)locked.Add(i);
        }
        if(locked.Count==0)return false;
        for(int i=0;i<NativeEffectEndpointKnots;i++) {
            locked.Add(i);locked.Add(points.Length-i-1);
        }
        // SDK Thin can resample around a notch. Retaining its original neighbors keeps that local tangent.
        foreach(int stride in NativeEffectKnotStrides) {
            try {
                var sparse=new Spline2d(points.Where((point,i)=>i%stride==0||locked.Contains(i)),spline.IsClosed);
                if(accept(sparse))return true;
            } catch(ArgumentException) { }
        }
        return false;
    }

    static NativeNotch CreateExportNotch(ContinuousEntity source,XElement request,Tuple<string,Entity>[] flat,double tolerance)
    {
        var guide=source.HasSeam?source.With(seam:Seam.EmptySeam):source;
        var anchor=P(request.Element("P"));
        if(guide.ClosestCurvePoint(anchor).DistanceTo(anchor)>tolerance &&
            !new CurveDistanceQuery(guide.GetPoly(new PositiveDouble(tolerance/NativeEffectSamplingDivisor)).Points.ToArray())
                .Within(anchor,tolerance))
            return null;
        double length=guide.GetArcLength(),distance=guide.GetNotchDistance(anchor);
        if(length<=MinimumGeometryDistance||distance<-tolerance||distance>length+tolerance)
            return null;
        var effect=new XElement(request);
        effect.SetAttributeValue("Placement","Start");
        distance=Math.Max(0,Math.Min(length,distance));
        bool fractional=S(effect,"DistanceUnits","Native")=="Fractional";
        var layer=ToolLayer(effect);
        var ids=new HashSet<string>(S(request,"pieces","").Split(new[]{';'},StringSplitOptions.RemoveEmptyEntries),StringComparer.Ordinal);
        var expected=flat.Where(item=>ids.Contains(item.Item1)).Select(item=>item.Item2).ToArray();
        if(expected.Length==0)return null;
        Point2d target=StrokeCenter(expected);
        Func<double,NativeNotch> at=station=> {
            effect.SetAttributeValue("Distance",fractional?station/length:station);
            return ReadImportNotch(effect,source,NativeNotchExecution.Discrete,layer);
        };
        string preferred=S(request,"Side","Internal");
        var stations=new List<double>{distance};
        if(source.HasSeam) {
            // Reshaping the sew curve can shift its percentage station without moving the drawn notch.
            stations.Add(guide.GetNotchDistance(guide.ClosestCurvePoint(target)));
        }
        foreach(double start in stations) {
            if(double.IsNaN(start)||start<-tolerance||start>length+tolerance)continue;
            double initial=Math.Max(0,Math.Min(length,start));
            foreach(var side in new[]{preferred,preferred=="Internal"?"External":"Internal"}) {
                effect.SetAttributeValue("Side",side);
                var probe=RefineNativeNotchStation(source,at,initial,length,target,tolerance,strokes=>NativeGeometryMatches(strokes,expected,tolerance));
                if(probe!=null) {
                    return ImportNotchExecution(effect)==NativeNotchExecution.Discrete?probe:
                        ReadImportNotch(effect,source,NativeNotchExecution.Inline,layer);
                }
            }
        }
        return null;
    }

    static NativeNotch RefineNativeNotchStation(ContinuousEntity source,Func<double,NativeNotch> at,
        double initial,double length,Point2d target,double tolerance,Func<Entity[],bool> matches)
    {
        double low=Math.Max(0,initial-tolerance*NativeNotchStationRefinementReach);
        double high=Math.Min(length,initial+tolerance*NativeNotchStationRefinementReach);
        double station=initial;
        for(int step=0;step<=NativeNotchStationRefinementAttempts;step++) {
            var probe=at(station);
            var strokes=source.GetDynamicEntityPrimitives(probe).ToArray();
            if(matches(strokes))return probe;
            if(step==NativeNotchStationRefinementAttempts||strokes.Length==0)break;
            double sample=station+tolerance<=high?station+tolerance:Math.Max(low,station-tolerance);
            if(Math.Abs(sample-station)<=MinimumGeometryDistance)break;
            var neighbor=source.GetDynamicEntityPrimitives(at(sample)).ToArray();
            if(neighbor.Length==0)break;
            // Correct PS's approximate arc-length lookup using the motion of the actual notch strokes.
            Point2d from=StrokeCenter(strokes),to=StrokeCenter(neighbor);
            double x=to.X-from.X,y=to.Y-from.Y,squared=x*x+y*y;
            if(squared<=MinimumGeometryDistance*MinimumGeometryDistance)break;
            double next=station+(sample-station)*((target.X-from.X)*x+(target.Y-from.Y)*y)/squared;
            next=Math.Max(low,Math.Min(high,next));
            if(Math.Abs(next-station)<=MinimumGeometryDistance)break;
            station=next;
        }
        return null;
    }

    static Point2d StrokeCenter(IEnumerable<Entity> strokes)
    {
        var bounds=strokes.Select(stroke=>stroke.GetBounds()).ToArray();
        return new Point2d((bounds.Min(box=>box.Min.X)+bounds.Max(box=>box.Max.X))/2,
            (bounds.Min(box=>box.Min.Y)+bounds.Max(box=>box.Max.Y))/2);
    }

    static IEnumerable<Entity> ExpandNativeEffects(IEnumerable<Entity> entities)
    {
        var items=entities.ToArray();
        var seamed=items.OfType<ContinuousEntity>().Where(entity=>entity.HasSeam).ToArray();
        var chain=seamed.Length<2?null:new EntityCollection(seamed).GetGroupedEntities(PerimeterOptions.OnlyContinuous);
        var pathOptions=new PerimeterPathOptions();
        foreach(var entity in items) {
            var source=entity as ContinuousEntity;
            if(source==null) {yield return entity;continue;}
            var notches=source.DynamicEntities.OfType<NativeNotch>().ToArray();
            bool inline=notches.Any(notch=>notch.ExecutionStyle==NativeNotchExecution.Inline);
            if(source.HasSeam||!inline)yield return entity;
            if(source.HasSeam)
                foreach(var cut in ReadImportAllowance(source,chain,inline)) {
                    if(cut==null||!cut.IsValid())throw new InvalidDataException("Could not generate the native cutting edge.");
                    yield return cut;
                }
            else if(inline)
                foreach(var cut in source.GetSplicedDynamics(ContinuousEntity.GetInlineDynamicPrimitiveConstructors(
                    source,source.With(dynamicEntities:NoDynamic),pathOptions)))yield return cut;
            foreach(var notch in notches.Where(notch=>notch.ExecutionStyle==NativeNotchExecution.Discrete))
                foreach(var primitive in source.GetDynamicEntityPrimitives(notch))yield return primitive;
        }
    }

    static bool NativeGeometryMatches(IEnumerable<Entity> candidate,IEnumerable<Entity> prepared,double tolerance,
        ISet<Guid> seamLayers=null,double edgeTolerance=DefaultNativeSeamEdgeTolerance)
    {
        var first=candidate.ToArray();var second=prepared.ToArray();
        var a=first.OfType<ContinuousEntity>().ToArray();var b=second.OfType<ContinuousEntity>().ToArray();
        if(a.Length==0||b.Length==0||a.Length!=first.Length||b.Length!=second.Length)return false;
        double step=tolerance/NativeEffectSamplingDivisor;
        var sampling=new PositiveDouble(step);
        var expected=b.ToLookup(curve=>curve.Layer.Id);
        foreach(var group in a.GroupBy(curve=>curve.Layer.Id)) {
            var left=group.ToArray();var right=expected[group.Key].ToArray();
            double allowance=(seamLayers!=null&&seamLayers.Contains(group.Key)?edgeTolerance:tolerance)-2*step;
            if(right.Length==0 || Math.Abs(left.Sum(curve=>curve.GetArcLength())-right.Sum(curve=>curve.GetArcLength()))>
                tolerance*Math.Max(left.Length,right.Length) ||
                !EquivalentEffectCoverage(left,right,sampling,allowance))return false;
        }
        return expected.Count==a.Select(curve=>curve.Layer.Id).Distinct().Count();
    }

    static bool EquivalentEffectCoverage(ContinuousEntity[] a,ContinuousEntity[] b,PositiveDouble sampling,double tolerance)
    {
        var first=a.Select(curve=>curve.GetPoly(sampling).Points.ToArray()).ToArray();
        var second=b.Select(curve=>curve.GetPoly(sampling).Points.ToArray()).ToArray();
        return CoversNativeEffects(first,second,tolerance)&&CoversNativeEffects(second,first,tolerance);
    }

    static bool CoversNativeEffects(Point2d[][] from,Point2d[][] to,double tolerance)
    {
        var queries=to.Select(path=>new CurveDistanceQuery(path)).ToArray();
        foreach(var points in from) {
            if(points.Length<2)return false;
            for(int i=0;i<points.Length;i++) {
                var point=points[i];
                if(!queries.Any(target=>target.Within(point,tolerance)))return false;
                if(i==0)continue;
                var previous=points[i-1];
                var middle=new Point2d((previous.X+point.X)/2,(previous.Y+point.Y)/2);
                if(!queries.Any(target=>target.Within(middle,tolerance)))return false;
            }
        }
        return true;
    }

    static bool IsThinnedSpline(XElement request)
    {
        return request.Name=="BezierGroup"&&B(request,"nativeSpline",false)&&D(request,"thinError",LegacySplineThinError)>0;
    }

    static Tuple<Pattern,Point2d> RefitElementPerimeter(XElement request,string name)
    {
        Progress(entityProgressStart+(totalEntities==0?0:completedEntities*(EntityProgressEnd-entityProgressStart)/totalEntities),
            "Checking "+name+" without spline thinning");
        var refit=new XElement(request);
        // Keep the parent settings available to native-effect verification during the retry.
        if(request.Document!=null)new XDocument(new XElement(request.Document.Root.Name,request.Document.Root.Attributes(),refit));
        foreach(var curve in refit.Elements().Where(IsThinnedSpline))curve.SetAttributeValue("thinError",0);
        try {
            Point2d location;
            var pattern=PatternFromRequest(refit,out location,false,false,refittingElement:true);
            if(pattern.PerimeterType!=PerimeterType.Derived)return null;
            Console.WriteLine("SPLINE PERIMETER REFIT|"+name.Replace('\r',' ').Replace('\n',' '));
            return Tuple.Create(pattern,location);
        }
        catch(InvalidDataException error) { Console.WriteLine("Spline perimeter refit declined: "+error.Message); }
        catch(ArgumentException error) { Console.WriteLine("Spline perimeter refit declined: "+error.Message); }
        return null;
    }

    static Pattern PatternFromRequest(XElement e,out Point2d copyLocation,bool clipboard,bool boxFallback,bool refittingElement=false)
    {
        string name=S(e,"name",S(e,"id","Rhino pattern"));
        var entities=new List<Entity>();
        var flat=e.Element("EffectSet")==null?null:new List<Tuple<string,Entity>>();
        var sources=new List<string>();
        var inwardSlits=new HashSet<Guid>();
        int ordinal=0;var requests=e.Elements().Where(node=>node.Name!="EffectSet").ToArray();
        foreach(var requested in requests) {
            ordinal++;
            if(!refittingElement)Progress(entityProgressStart+(totalEntities==0?0:completedEntities*(EntityProgressEnd-entityProgressStart)/totalEntities),"Converting "+name+": entity "+ordinal+" / "+requests.Length);
            try {
                foreach(var entity in EntitiesFromRequest(requested)) {
                    entities.Add(entity);
                    sources.Add(S(requested,"rhinoSource",""));
                    if(entity is LineEntity&&B(requested,"inwardSlit",false)&&ToolMap[entity.Layer].ProcessType==ProcessType.Cut)
                        inwardSlits.Add(entity.PersistentId);
                    if(flat!=null)flat.Add(Tuple.Create(S(requested,"origin",""),entity));
                }
            }
            catch(Exception error) {
                throw new ArgumentException("Pattern '"+name+"' ("+S(e,"id","unknown")+"), entity "+ordinal+" ("+requested.Name+"): "+error.Message,error);
            }
            if(!refittingElement)completedEntities++;
        }
        bool incomplete=flat==null&&e.Attribute("effectOrigins")!=null;
        if(flat!=null)Progress(entityProgressStart+(totalEntities==0?0:completedEntities*(EntityProgressEnd-entityProgressStart)/totalEntities),
            "Verifying editable seams and notches for "+name);
        var native=flat==null?null:ReplaceWithNativeEffects(e,flat,clipboard,out incomplete);
        Exception nativeError=null;
        if(native!=null) {
            try {
                bool ignored;
                var pattern=AssemblePattern(e,native.Select(entity=>entity.Clone()).ToList(),out copyLocation,clipboard,false,out ignored);
                if(incomplete)Console.WriteLine("NATIVE EFFECT FALLBACK|"+name+"|Some editable effects did not match the prepared curves.");
                return pattern;
            }
            catch(Exception error) { nativeError=error; }
        }
        bool openCut;
        Func<Tuple<Pattern,Point2d>> recoverElement=null;
        if(!refittingElement&&!clipboard&&!B(e,"annotation",false)&&requests.Any(IsThinnedSpline))
            recoverElement=()=>RefitElementPerimeter(e,name);
        var prepared=AssemblePattern(e,entities,out copyLocation,clipboard,!refittingElement,out openCut,
            refittingElement?null:sources,boxFallback,inwardSlits,recoverElement);
        if(openCut&&native!=null) {
            // An already-open path can keep verified native effects without closing its cuts.
            try {
                Point2d nativeLocation;bool nativeOpen;
                var candidate=AssemblePattern(e,native,out nativeLocation,clipboard,true,out nativeOpen);
                if(nativeOpen) {prepared=candidate;copyLocation=nativeLocation;nativeError=null;}
            } catch(Exception error) { nativeError=error; }
        }
        if(!clipboard&&openCut)Console.WriteLine("OPEN CUT BOX|"+name.Replace('\r',' ').Replace('\n',' '));
        if(nativeError!=null||incomplete)Console.WriteLine("NATIVE EFFECT FALLBACK|"+name+"|"+
            (nativeError==null?"Some editable effects did not match the prepared curves.":nativeError.Message));
        return prepared;
    }
    static Pattern AssemblePattern(XElement e,List<Entity> entities,out Point2d copyLocation,bool clipboard,bool allowOpenCutPaths,out bool openCut,List<string> sources=null,bool boxFallback=false,HashSet<Guid> inwardSlits=null,Func<Tuple<Pattern,Point2d>> recoverElement=null)
    {
        openCut=false;
        string name=S(e,"name",S(e,"id","Rhino pattern"));
        if (entities.Count == 0) throw new ArgumentException("Pattern has no entities.");
        bool tableInfo=B(e,"fitAnnotation",false);
        if(B(e,"annotation",false)&&(tableInfo||B(e,"fitTitle",false)))
            FitTableAnnotation(entities,D(e,"minimumLabelHeight",0),tableInfo?WorkspaceHeaderTextScale:1);
        var bounds = entities.Select(x => x.GetBounds()).ToList();
        double minX=bounds.Min(b=>b.Min.X), minY=bounds.Min(b=>b.Min.Y), maxX=bounds.Max(b=>b.Max.X), maxY=bounds.Max(b=>b.Max.Y);
        var center = new Point2d((minX+maxX)/2, (minY+maxY)/2);
        double rotation=B(e,"annotation",false)?DefaultSourceRotation:D(e,"sourceRotation",DefaultSourceRotation);
        var shift = new Transform2d(); shift.Translate(-center.X, -center.Y);
        // PatternSmith copies reflect after rotating; reverse those operations here.
        bool flipped=B(e,"sourceFlipped",false);
        if(flipped)shift.Scale(1,-1);
        if(rotation!=0)shift.Rotate(-rotation);
        // Entity.Transform returns bool and mutates each native entity in place.
        for(int index=0;index<entities.Count;index++) {
            if(!entities[index].Transform(shift))throw new InvalidOperationException("Could not translate native entity into pattern coordinates.");
            // Translation can move a boundary-length line across the native
            // rounding threshold; validate its final local representation too.
            entities[index]=PreserveShortNativeLine(entities[index]);
        }
        var pattern = new Pattern(entities, PerimeterType.Derived, center, rotation, name);
        string perimeter=S(e,"perimeter",DefaultPerimeter);
        if(!new[]{"Auto","Derived","Element","Box"}.Any(p=>p.Equals(perimeter,StringComparison.OrdinalIgnoreCase)))throw new ArgumentException("Pattern perimeter must be Auto, Derived, Element or Box.");
        bool cutting=entities.OfType<ContinuousEntity>().Any(entity=>!entity.ExcludeFromPerimeter&&
            (ToolMap[entity.Layer].ProcessType==ProcessType.Cut || entity.HasSeam&&ToolMap[entity.Seam.Layer].ProcessType==ProcessType.Cut));
        bool autoPerimeter=perimeter.Equals("Auto",StringComparison.OrdinalIgnoreCase);
        if(perimeter.Equals("Box",StringComparison.OrdinalIgnoreCase)||autoPerimeter&&!cutting)
            pattern=new Pattern(entities,PerimeterType.Box,center,rotation,name);
        else {
            var outsideSources=sources==null?null:new List<string>();
            try { pattern=ValidateDerivedPerimeter(pattern,sources,normalize:!clipboard&&!B(e,"annotation",false),inwardSlits:inwardSlits,
                outsideSources:outsideSources,edgeNotchMoveInches:clipboard||e.Document==null?0:D(e.Document.Root,"edgeNotchMoveInches",0),
                nativeEdgeSlitTolerance:D(e,"nativeEdgeSlitTolerance",0)); }
            catch(InvalidDataException error) {
                var recovered=recoverElement==null?null:recoverElement();
                if(recovered!=null) { copyLocation=recovered.Item2;return recovered.Item1; }
                if(outsideSources!=null)foreach(string source in outsideSources)Console.WriteLine("OUTSIDE CUT OBJECT|"+source);
                bool openFallback=allowOpenCutPaths&&autoPerimeter&&(clipboard||!pattern.ImportedPatternHasValidPerimeter());
                if(!openFallback&&(!boxFallback||B(e,"annotation",false))) {
                    if(!clipboard&&sources!=null&&!B(e,"annotation",false))Console.WriteLine("BOX PERIMETER AVAILABLE");
                    throw;
                }
                // This is a workspace and placement wrapper only; no rectangular cutting curve is created.
                pattern=new Pattern(entities,PerimeterType.Box,center,rotation,name);
                openCut=openFallback;
                if(!openFallback)Console.WriteLine("BOX PERIMETER FALLBACK|"+name.Replace('\r',' ').Replace('\n',' ')+"|"+error.Message);
            }
        }
        // The perimeter is a placement footprint, not a restriction on which geometry can be nested.
        pattern=pattern.With(allowNesting:!B(e,"annotation",false));
        if(e.Attribute("copies")!=null) {
            double step=D(e,"rotationStep",-1);
            pattern=pattern.With(constraints:pattern.Constraints.With(
                quota:new QuotaConstraint((int)D(e,"copies",1),1,false),
                rotation:step<0?RotationConstraint.FullRotation:new RotationConstraint(new NonnegativeDouble(step))));
        }
        // Pattern recenters its local entities; reflect the resulting adjustment
        // around the original center to keep a mirrored copy from translating.
        copyLocation=flipped?new Point2d(pattern.Location.X,2*center.Y-pattern.Location.Y):pattern.Location;
        Console.WriteLine("PATTERN " + name + " native=" + pattern.PerimeterType + " center=" + center + " entities=" + entities.Count);
        return pattern;
    }
    static bool PatternHasMaterial(XElement pattern,XElement table)
    {
        return !B(pattern,"annotation",false)&&B(pattern,"materialAssigned",B(pattern,"enforceMaterial",B(table,"materialAssigned",DefaultMaterialAssigned)));
    }
    static HSLColor ResolveFillColor(XElement fill,HSLColor material)
    {
        FillSource source;
        if(!Enum.TryParse(S(fill,"source",""),out source)||!Enum.IsDefined(typeof(FillSource),source))
            throw new InvalidDataException("Invalid PatternSmith fill source.");
        if(source==FillSource.Off)return null;
        if(source==FillSource.Material)return material;
        string hex=S(fill,"color","");
        uint argb;
        if(hex.Length!=9||hex[0]!='#'||!UInt32.TryParse(hex.Substring(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out argb))
            throw new InvalidDataException("A custom PatternSmith fill requires an #AARRGGBB color.");
        var color=System.Drawing.Color.FromArgb(unchecked((int)argb));
        return new HSLColor(color.GetHue()/360.0,color.GetSaturation(),color.GetBrightness(),color.A/255.0);
    }
    static Pattern ApplyFills(Pattern pattern,XElement fills,HSLColor material)
    {
        if(material==null)return pattern.With(patternFillColorStyle:PatternFillColorStyle.None,patternFillStriped:false,
            quotaFillColorStyle:PatternFillColorStyle.None,quotaFillStriped:false,copyFillColorStyle:CopyFillColorStyle.None,copyFillStriped:false);
        var patternFill=fills.Element("Pattern");var quotaFill=fills.Element("Quota");var copyFill=fills.Element("Copy");
        if(patternFill==null||quotaFill==null||copyFill==null)throw new InvalidDataException("Missing PatternSmith fill settings.");
        var patternColor=ResolveFillColor(patternFill,material);
        var quotaColor=ResolveFillColor(quotaFill,material);
        var copyColor=ResolveFillColor(copyFill,material);
        // Store explicit colors for all three roles; Copy has no native Material color source.
        return pattern.With(
            patternFillColorStyle:patternColor==null?PatternFillColorStyle.None:PatternFillColorStyle.Custom,
            patternFillColor:patternColor,patternFillStriped:patternColor!=null&&B(patternFill,"striped",false),
            quotaFillColorStyle:quotaColor==null?PatternFillColorStyle.None:PatternFillColorStyle.Custom,
            quotaFillColor:quotaColor,quotaFillStriped:quotaColor!=null&&B(quotaFill,"striped",false),
            copyFillColorStyle:copyColor==null?CopyFillColorStyle.None:CopyFillColorStyle.Custom,
            copyFillColor:copyColor,copyFillStriped:copyColor!=null&&B(copyFill,"striped",false));
    }
    static void FitTableAnnotation(List<Entity> entities,double minimumLabelHeight,double textScale)
    {
        var originalTexts=entities.Where(IsEditableText).Cast<DiscreteEntity>().ToArray();if(originalTexts.Length==0)return;
        double angle=originalTexts[0].Rotation;
        var local=new Transform2d();local.Rotate(-angle);
        var world=new Transform2d();world.Rotate(angle);
        var copies=entities.Select(entity=>entity.Clone()).ToList();
        foreach(var entity in copies)if(!entity.Transform(local))throw new InvalidOperationException("Could not measure exported table information.");
        var frames=copies.OfType<PolyEntity>().Where(entity=>entity.IsClosed&&!entity.ExcludeFromPerimeter).ToArray();
        if(frames.Length!=1)throw new InvalidDataException("Exported table information needs one rectangular frame.");
        var frame=frames[0];var area=frame.GetBounds();var points=frame.GetPoly(new PositiveDouble(AnnotationRowToleranceInches)).Points.ToArray();
        if(points.Length!=5||points.Any(point=>
            Math.Min(Math.Abs(point.X-area.Min.X),Math.Abs(point.X-area.Max.X))>AnnotationRowToleranceInches||
            Math.Min(Math.Abs(point.Y-area.Min.Y),Math.Abs(point.Y-area.Max.Y))>AnnotationRowToleranceInches))
            throw new InvalidDataException("Exported table information has a nonrectangular frame.");
        var texts=copies.Where(IsEditableText).Cast<DiscreteEntity>().ToArray();var boxes=texts.Select(text=>text.GetBounds()).ToArray();
        var anchors=texts.Select(text=>text.Center).ToArray();
        // Retain the existing visible inset, measuring the final native glyphs rather than the earlier Rhino name.
        double padding=boxes.SelectMany(box=>new[]{box.Min.X-area.Min.X,area.Max.X-box.Max.X,box.Min.Y-area.Min.Y,area.Max.Y-box.Max.Y})
            .Where(value=>value>AnnotationRowToleranceInches).DefaultIfEmpty(AnnotationRowToleranceInches).Min();
        var rows=GroupAnnotationRows(anchors);
        var widths=boxes.Select((box,index)=>2*Math.Max(anchors[index].X-box.Min.X,box.Max.X-anchors[index].X)).ToArray();
        double width=area.Max.X-area.Min.X;
        foreach(var row in rows) {
            double required=2*padding*row.Count;foreach(int index in row)required+=widths[index];
            width=Math.Max(width,required);
        }
        var centers=new double[rows.Count];double top=Double.NegativeInfinity,bottom=Double.PositiveInfinity;
        for(int at=0;at<rows.Count;at++) {
            var row=rows[at];double lower=row.Min(index=>boxes[index].Min.Y-anchors[index].Y),upper=row.Max(index=>boxes[index].Max.Y-anchors[index].Y);
            centers[at]=Math.Max(anchors[row[0]].Y,top+2*padding-lower);top=centers[at]+upper;bottom=Math.Min(bottom,centers[at]+lower);
        }
        double shift=area.Max.Y-padding-top,right=area.Min.X+width;
        for(int at=0;at<rows.Count;at++) {
            var row=rows[at];double edge=right-padding;
            for(int item=row.Count-1;item>=0;item--) {
                int index=row[item];double x=row.Count==1?area.Min.X+width/2:item==0?area.Min.X+padding+widths[index]/2:edge-widths[index]/2;
                copies[copies.IndexOf(texts[index])]=texts[index].WithCenter(new Point2d(x,centers[at]+shift));
                edge=x-widths[index]/2-2*padding;
            }
        }
        double lowerEdge=Math.Min(area.Min.Y,bottom+shift-padding);
        copies[copies.IndexOf(frame)]=new Poly2d(new[]{new Point2d(area.Min.X,lowerEdge),new Point2d(right,lowerEdge),new Point2d(right,area.Max.Y),new Point2d(area.Min.X,area.Max.Y),new Point2d(area.Min.X,lowerEdge)})
            .GetEntity(frame.Layer,frame.SecondaryLayers,null,NoDynamic);
        double labelHeight=originalTexts.Select(text=>InformationTextHeight(text)).DefaultIfEmpty(0).Max();
        double targetHeight=Math.Max(minimumLabelHeight,labelHeight)*textScale;
        if(labelHeight>0&&targetHeight>labelHeight) {
            // Keep the lower-left edge facing the parts stationary; enlarge the header away from them.
            double factor=targetHeight/labelHeight;
            var scale=new Transform2d();scale.Translate(-area.Min.X,-lowerEdge);scale.Scale(factor,factor);scale.Translate(area.Min.X,lowerEdge);
            for(int index=0;index<copies.Count;index++) {
                var text=copies[index] as FontEntity;
                if(text!=null)copies[index]=text.WithHeight(text.Height*factor).WithCenter(scale.Transform(text.Center));
                else if(!copies[index].Transform(scale))throw new InvalidOperationException("Could not enlarge exported table information.");
            }
        }
        foreach(var entity in copies)if(!entity.Transform(world))throw new InvalidOperationException("Could not position exported table information.");
        entities.Clear();entities.AddRange(copies);
    }
    static List<List<int>> GroupAnnotationRows(Point2d[] anchors)
    {
        var rows=new List<List<int>>();
        foreach(int index in Enumerable.Range(0,anchors.Length).OrderBy(index=>anchors[index].Y).ThenBy(index=>anchors[index].X)) {
            var row=rows.FirstOrDefault(items=>Math.Abs(anchors[items[0]].Y-anchors[index].Y)<=AnnotationRowToleranceInches);
            if(row==null){row=new List<int>();rows.Add(row);}row.Add(index);
        }
        return rows;
    }
    static Pattern ValidateDerivedPerimeter(Pattern pattern,List<string> sources=null,bool normalize=false,HashSet<Guid> inwardSlits=null,
        List<string> outsideSources=null,double edgeNotchMoveInches=0,double nativeEdgeSlitTolerance=0)
    {
        if(pattern.PerimeterType!=PerimeterType.Derived||ValidatedPerimeters.Contains(pattern.Entities))return pattern;
        if(!pattern.ImportedPatternHasValidPerimeter())throw new InvalidDataException("Pattern '"+pattern.Name+"' has an open or disconnected cutting perimeter; a boxed replacement was not exported.");
        Autometrix.Core.Entities.Cycles.EntityGroupResult groups;
        if(pattern.HasInvalidDerivedPerimeter(out groups))
        {
            var outside=pattern.GetInternalEntitiesOutsideDerivedPerimeter();
            var marks=outside.OfType<ContinuousEntity>().Where(entity=>entity.ExcludeFromPerimeter&&!entity.HasSeam&&IsNonCuttingMark(entity)).ToArray();
            var slits=outside.OfType<LineEntity>().Where(entity=>inwardSlits!=null&&inwardSlits.Contains(entity.PersistentId)).ToArray();
            var verified=new HashSet<Entity>();
            var verifiedSlits=new List<Tuple<LineEntity,bool>>();
            Line2d[] edges=null;
            if((marks.Length>0||slits.Length>0)&&groups.PerimeterIsClosed)
            {
                var step=new PositiveDouble(InsidePlotSamplingInches);
                var boundary=BuildPlotCheckPerimeter(groups.Perimeter,step);
                if(boundary!=null)
                {
                    edges=boundary.PolygonSegments.ToArray();
                    double contactTolerance=InsidePlotSamplingInches*InsidePlotContactFactor;
                    foreach(var mark in marks)
                    {
                        var points=mark.GetPoly(step).Points.ToArray();
                        if(points.Length<2||points.Zip(points.Skip(1),(a,b)=>PlotSpanWithinCut(boundary,edges,a,b,contactTolerance)).Any(inside=>!inside))continue;
                        verified.Add(mark);
                    }
                    foreach(var slit in slits)
                    {
                        // Only a known slit seated on the cut edge and pointing into the part may use this allowance.
                        double a=boundary.DistanceTo(slit.A),b=boundary.DistanceTo(slit.B);
                        bool fromA=a<=contactTolerance&&InsideCutLoop(edges,slit.B);
                        bool fromB=b<=contactTolerance&&InsideCutLoop(edges,slit.A);
                        if((fromA||fromB)&&PlotSpanWithinCut(boundary,edges,slit.A,slit.B,contactTolerance)&&verified.Add(slit))
                            verifiedSlits.Add(Tuple.Create(slit,fromA&&(!fromB||a<=b)));
                    }
                }
            }
            var remaining=outside.Where(entity=>!verified.Contains(entity)).ToList();
            if(outside.Count>0&&remaining.All(entity=>IsEditableText(entity)&&IsNonCuttingMark(entity)))
            {
                if(verifiedSlits.Count>0)Console.WriteLine("EDGE SLITS VERIFIED|"+pattern.Name+"|"+verifiedSlits.Count);
                var normalized=normalize?TryNormalizeElementPerimeter(pattern):null;
                if(normalized==null&&normalize&&verifiedSlits.Count>0&&nativeEdgeSlitTolerance>0)
                    normalized=TryAttachNormalizedEdgeSlits(pattern,groups.Perimeter,verifiedSlits,
                        Math.Min(nativeEdgeSlitTolerance,NativeEdgeSlitEndpointToleranceInches));
                if(normalized==null&&verifiedSlits.Count>0&&edgeNotchMoveInches>0)
                    normalized=TryMoveVerifiedEdgeNotches(pattern,groups.Perimeter,edges,verifiedSlits,Math.Min(edgeNotchMoveInches,EdgeNotchMove.MaximumInches));
                if(normalized!=null)
                {
                    pattern=normalized;
                    Console.WriteLine("ELEMENT PERIMETER RESTORED|"+pattern.Name);
                }
                else
                {
                    if(remaining.Count>0)Console.WriteLine("OUTSIDE LABEL|"+pattern.Name+"|Non-cutting text retained; native nesting clearance may include its bounds.");
                    if(verified.Count>verifiedSlits.Count)Console.WriteLine("INSIDE PLOT|"+pattern.Name+"|"+(verified.Count-verifiedSlits.Count).ToString(CultureInfo.InvariantCulture));
                }
            }
            else
            {
                var patternEntities=pattern.Entities.ToList();
                if(outsideSources!=null&&sources!=null&&patternEntities.Count==sources.Count)
                    foreach(string source in remaining.Select(entity=>patternEntities.IndexOf(entity)).Where(index=>index>=0)
                        .Select(index=>sources[index]).Distinct(StringComparer.Ordinal))
                    {
                        Guid originalId;
                        if(Guid.TryParseExact(source,"N",out originalId))outsideSources.Add(source);
                    }
                string reason=remaining.Count==0?"invalid cutting perimeter":String.Join(", ",remaining.Take(MaximumPerimeterFailureDetails).Select(entity=>
                    entity.Layer.Name+" "+entity.GetType().Name+" #"+(patternEntities.IndexOf(entity)+1)))+" outside the cutting perimeter";
                throw new InvalidDataException("Pattern '"+pattern.Name+"': "+reason+"; a boxed replacement was not exported.");
            }
        }
        pattern.GetNestingPerimeter();
        ValidatedPerimeters.Add(pattern.Entities);
        return pattern;
    }
    static Pattern TryAttachNormalizedEdgeSlits(Pattern pattern,IEnumerable<ContinuousEntity> perimeter,
        List<Tuple<LineEntity,bool>> slits,double tolerance)
    {
        try {
            // A slit side is relative to its host curve. Normalize before attaching any effects.
            var oriented=TryNormalizeElementPerimeter(pattern,allowUnresolvedInternals:true);
            if(oriented==null)return null;
            var outlineIds=new HashSet<Guid>(perimeter.Select(edge=>edge.PersistentId));
            var replaced=new HashSet<Guid>(slits.Select(entry=>entry.Item1.PersistentId));
            if(outlineIds.Overlaps(replaced))return null;
            var hosts=oriented.Entities.OfType<ContinuousEntity>().Where(edge=>outlineIds.Contains(edge.PersistentId)&&
                !edge.HasSeam&&edge.DynamicEntities.Count==0).ToArray();
            var attachments=new Dictionary<Guid,List<Tuple<NativeNotch,LineEntity>>>();
            foreach(var entry in slits) {
                var expected=entry.Item1;
                var start=entry.Item2?expected.A:expected.B;var tip=entry.Item2?expected.B:expected.A;
                bool attached=false;
                foreach(var host in hosts) {
                    var seated=host.ClosestCurvePoint(start);
                    if(seated.DistanceTo(start)>tolerance)continue;
                    double length=host.GetArcLength(),depth=seated.DistanceTo(tip);
                    if(length<=MinimumGeometryDistance||depth<=MinimumGeometryDistance)continue;
                    double initial=Math.Max(0,Math.Min(length,host.GetNotchDistance(seated)));
                    Func<double,NativeNotch> at=station=> {
                        var position=new Autometrix.Core.Entities.Notches.Position(station,Autometrix.Core.Entities.Notches.Placement.Start,
                            Autometrix.Core.Entities.Notches.DistanceUnits.Native,Autometrix.Core.Entities.Notches.Side.Internal,length);
                        return new NativeNotch(expected.Layer,NativeNotchStyle.Slit,new PositiveDouble(depth),new NonnegativeDouble(0),position,NativeNotchExecution.Discrete);
                    };
                    var slit=RefineNativeNotchStation(host,at,initial,length,Midpoint(start,tip),tolerance,
                        strokes=>MatchesNativeEdgeSlitStroke(strokes,expected,tolerance));
                    if(slit==null)continue;
                    List<Tuple<NativeNotch,LineEntity>> list;
                    if(!attachments.TryGetValue(host.PersistentId,out list))attachments.Add(host.PersistentId,list=new List<Tuple<NativeNotch,LineEntity>>());
                    list.Add(Tuple.Create(slit,expected));attached=true;break;
                }
                if(!attached)return null;
            }
            var entities=oriented.Entities.Where(entity=>!replaced.Contains(entity.PersistentId)).Select(entity=> {
                List<Tuple<NativeNotch,LineEntity>> list;
                return attachments.TryGetValue(entity.PersistentId,out list)?((ContinuousEntity)entity).With(
                    dynamicEntities:new ReadOnlyCollection<DynamicEntity>(list.Select(item=>(DynamicEntity)item.Item1).ToArray())):entity;
            });
            var candidate=oriented.With(entities:new EntityCollection(entities));
            // PatternSmith can normalize again while loading or editing. Reject a slit that would change sides.
            var confirmed=TryNormalizeElementPerimeter(candidate);
            if(confirmed==null)return null;
            var actualHosts=confirmed.Entities.OfType<ContinuousEntity>().Where(edge=>attachments.ContainsKey(edge.PersistentId))
                .ToDictionary(edge=>edge.PersistentId);
            foreach(var match in attachments) {
                ContinuousEntity host;
                if(!actualHosts.TryGetValue(match.Key,out host))return null;
                var actual=host.DynamicEntities.OfType<NativeNotch>().ToArray();
                if(actual.Length!=match.Value.Count||actual.Where((slit,index)=>
                    slit.Position.Side!=Autometrix.Core.Entities.Notches.Side.Internal||
                    !MatchesNativeEdgeSlitStroke(host.GetDynamicEntityPrimitives(slit).ToArray(),match.Value[index].Item2,tolerance)).Any())return null;
            }
            Console.WriteLine("NATIVE EDGE SLITS|"+pattern.Name.Replace('\r',' ').Replace('\n',' ')+"|"+slits.Count);
            return confirmed;
        }
        catch(ArgumentException) {return null;}
        catch(InvalidOperationException) {return null;}
    }
    static bool MatchesNativeEdgeSlitStroke(Entity[] strokes,LineEntity expected,double tolerance)
    {
        var line=strokes.Length==1?strokes[0] as LineEntity:null;
        return line!=null&&line.IsValid()&&line.Layer.Id==expected.Layer.Id&&
            (line.A.DistanceTo(expected.A)<=tolerance&&line.B.DistanceTo(expected.B)<=tolerance||
             line.A.DistanceTo(expected.B)<=tolerance&&line.B.DistanceTo(expected.A)<=tolerance);
    }
    static Pattern TryMoveVerifiedEdgeNotches(Pattern pattern,IEnumerable<ContinuousEntity> perimeter,Line2d[] edges,
        List<Tuple<LineEntity,bool>> slits,double limit)
    {
        var outlineIds=new HashSet<Guid>(perimeter.Select(curve=>curve.PersistentId));
        if(slits.Any(slit=>outlineIds.Contains(slit.Item1.PersistentId)))return null;
        int attempts=(int)Math.Ceiling(limit/EdgeNotchMove.StepInches);
        var moves=new Dictionary<Guid,LineEntity>();
        for(int trial=1;trial<=attempts;trial++) {
            double distance=Math.Min(limit,trial*EdgeNotchMove.StepInches);
            moves.Clear();
            foreach(var entry in slits) {
                var slit=entry.Item1;
                double length=slit.A.DistanceTo(slit.B);
                if(length<=MinimumGeometryDistance)break;
                double scale=(entry.Item2?distance:-distance)/length;
                double dx=(slit.B.X-slit.A.X)*scale,dy=(slit.B.Y-slit.A.Y)*scale;
                var a=new Point2d(slit.A.X+dx,slit.A.Y+dy);var b=new Point2d(slit.B.X+dx,slit.B.Y+dy);
                var segment=new Line2d(a,b);
                if(!InsideCutLoop(edges,a)||!InsideCutLoop(edges,b)||edges.Any(edge=>edge.IsIntersecting(segment)))break;
                var moved=slit.With(geometry:segment);
                if(!moved.IsValid()||moved.PersistentId!=slit.PersistentId||moved.Layer.Id!=slit.Layer.Id)break;
                moves.Add(slit.PersistentId,moved);
            }
            if(moves.Count!=slits.Count)continue;
            try {
                var candidate=pattern.With(entities:new EntityCollection(pattern.Entities.Select(entity=> {
                    LineEntity moved;return moves.TryGetValue(entity.PersistentId,out moved)?moved:entity;
                }).ToArray()));
                Autometrix.Core.Entities.Cycles.EntityGroupResult groups;
                if(candidate.PerimeterType!=PerimeterType.Derived||!candidate.Location.Equals(pattern.Location)||candidate.Rotation!=pattern.Rotation||
                    !candidate.ImportedPatternHasValidPerimeter()||candidate.HasInvalidDerivedPerimeter(out groups)||
                    !groups.PerimeterIsClosed||!outlineIds.SetEquals(groups.Perimeter.Select(curve=>curve.PersistentId)))continue;
                Console.WriteLine("EDGE NOTCH MOVE|"+slits.Count+"|"+distance.ToString("R",CultureInfo.InvariantCulture)+"|"+pattern.Name.Replace('\r',' ').Replace('\n',' '));
                return candidate;
            }
            catch(ArgumentException) { }
            catch(InvalidOperationException) { }
        }
        return null;
    }
    static Pattern TryNormalizeElementPerimeter(Pattern pattern,bool allowUnresolvedInternals=false)
    {
        try
        {
            // Reapply the native Element outline in counterclockwise order before writing the project.
            var candidate=pattern.WithCounterClockwisePerimeter();
            Autometrix.Core.Entities.Cycles.EntityGroupResult groups;
            if(candidate.PerimeterType!=PerimeterType.Derived||candidate.PersistentId!=pattern.PersistentId||
                !candidate.Location.Equals(pattern.Location)||candidate.Rotation!=pattern.Rotation||
                candidate.Entities.Count!=pattern.Entities.Count||!allowUnresolvedInternals&&candidate.HasInvalidDerivedPerimeter(out groups))return null;
            var originals=pattern.Entities.ToDictionary(entity=>entity.PersistentId);
            var sampling=new PositiveDouble(InsidePlotSamplingInches);
            double tolerance=InsidePlotSamplingInches*(InsidePlotContactFactor-2);
            foreach(var entity in candidate.Entities)
            {
                Entity original;
                if(!originals.TryGetValue(entity.PersistentId,out original))return null;
                originals.Remove(entity.PersistentId);
                if(Object.ReferenceEquals(original,entity))continue;
                var before=original as ContinuousEntity;var after=entity as ContinuousEntity;
                // Reversing a path with editable effects could change the produced cut or notch.
                if(before==null||after==null||before.GetType()!=after.GetType()||before.Layer.Id!=after.Layer.Id||
                    before.ExcludeFromPerimeter!=after.ExcludeFromPerimeter||before.HasSeam||after.HasSeam||
                    before.DynamicEntities.Count!=0||after.DynamicEntities.Count!=0||
                    Math.Abs(before.GetArcLength()-after.GetArcLength())>tolerance||
                    !EquivalentEffectCoverage(new[]{before},new[]{after},sampling,tolerance))return null;
            }
            return candidate;
        }
        catch(Exception error)
        {
            Console.WriteLine("ELEMENT NORMALIZATION SKIPPED|"+pattern.Name+"|"+error.Message);
            return null;
        }
    }
    static bool IsNonCuttingMark(Entity entity)
    {
        ToolReference tool;
        if(!ToolMap.TryGetValue(entity.Layer,out tool))return false;
        var process=tool.ProcessType;
        return process==ProcessType.Reference||process==ProcessType.Mark||process==ProcessType.Inkjet||process==ProcessType.Print;
    }
    static bool InsideCutLoop(Line2d[] edges,Point2d point)
    {
        bool inside=false;
        foreach(var edge in edges)
            if((edge.A.Y>point.Y)!=(edge.B.Y>point.Y)&&
                point.X<edge.A.X+(edge.B.X-edge.A.X)*(point.Y-edge.A.Y)/(edge.B.Y-edge.A.Y))inside=!inside;
        return inside;
    }
    static bool PlotSpanWithinCut(Poly2d boundary,Line2d[] edges,Point2d start,Point2d end,double tolerance)
    {
        var middle=Midpoint(start,end);
        double radius=start.DistanceTo(end)*0.5;
        // SDK containment has its own boundary band, wider than this comparison's tolerance.
        bool inside=InsideCutLoop(edges,middle);
        if(inside&&radius>MinimumGeometryDistance)
        {
            var span=new Line2d(start,end);
            if(edges.All(edge=>!edge.IsIntersecting(span)&&edge.DistanceTo(span)>InsidePlotSamplingInches))return true;
        }
        // The tolerance band of one straight edge is convex, so two close ends certify the whole span.
        if(edges.Any(edge=>edge.DistanceTo(start)<=tolerance&&edge.DistanceTo(end)<=tolerance))return true;
        double distance=boundary.DistanceTo(middle);
        if((inside?-distance:distance)+radius<=tolerance)return true;
        if((!inside&&distance>tolerance)||radius<=InsidePlotSamplingInches)return false;
        // A path can exit a concave cutout even if its endpoints are both inside.
        return PlotSpanWithinCut(boundary,edges,start,middle,tolerance)&&PlotSpanWithinCut(boundary,edges,middle,end,tolerance);
    }
    static Poly2d BuildPlotCheckPerimeter(IEnumerable<ContinuousEntity> entities,PositiveDouble sampling)
    { return BuildSampledLoop(entities,sampling,InsidePlotSamplingInches); }

    static Poly2d BuildSampledLoop(IEnumerable<ContinuousEntity> entities,PositiveDouble sampling,double joinTolerance,bool[] reversed=null)
    {
        var pieces=entities.Select(entity=>entity.GetPoly(sampling).Points.ToArray()).ToArray();
        if(pieces.Length==0||pieces.Any(piece=>piece.Length<2))return null;
        var ring=pieces[0].ToList();
        var used=new bool[pieces.Length];used[0]=true;
        double searchRadius=joinTolerance*LoopEndpointSearchFactor;
        var index=pieces.Length>=MinimumIndexedLoopPieces&&joinTolerance>=MinimumIndexedLoopTolerance&&!double.IsInfinity(searchRadius)
            ?SampledLoopEndpointIndex.Create(pieces):null;
        for(int joined=1;joined<pieces.Length;joined++)
        {
            var end=ring[ring.Count-1];
            bool reverse;
            int next=index!=null?index.Find(pieces,used,end,searchRadius,joinTolerance,out reverse)
                :FindSampledLoopPiece(pieces,used,end,joinTolerance,out reverse);
            if(next<0)return null;
            var piece=pieces[next];
            if(reversed!=null)reversed[next]=reverse;
            if(reverse)for(int i=piece.Length-2;i>=0;i--)ring.Add(piece[i]);
            else for(int i=1;i<piece.Length;i++)ring.Add(piece[i]);
            used[next]=true;
        }
        if(ring.Count<4||ring[0].DistanceTo(ring[ring.Count-1])>joinTolerance)return null;
        ring[ring.Count-1]=ring[0];return new Poly2d(ring);
    }

    static int FindSampledLoopPiece(Point2d[][] pieces,bool[] used,Point2d end,double tolerance,out bool reverse)
    {
        int next=-1;reverse=false;
        for(int i=1;i<pieces.Length;i++) {
            if(used[i])continue;
            var points=pieces[i];
            bool atStart=end.DistanceTo(points[0])<=tolerance;
            bool atEnd=end.DistanceTo(points[points.Length-1])<=tolerance;
            if(!atStart&&!atEnd)continue;
            if(next>=0||atStart==atEnd)return -1;
            next=i;reverse=atEnd;
        }
        return next;
    }

    sealed class SampledLoopEndpointIndex
    {
        readonly double[] x,y;
        readonly int[] byX,byY;

        SampledLoopEndpointIndex(int count)
        {x=new double[count];y=new double[count];byX=new int[count];byY=new int[count];}

        internal static SampledLoopEndpointIndex Create(Point2d[][] pieces)
        {
            var result=new SampledLoopEndpointIndex(2*(pieces.Length-1));
            for(int i=0;i<result.x.Length;i++) {
                var points=pieces[1+i/2];
                var point=points[(i&1)==0?0:points.Length-1];
                if(double.IsInfinity(point.X)||double.IsInfinity(point.Y)||double.IsNaN(point.X)||double.IsNaN(point.Y))return null;
                result.x[i]=point.X;result.y[i]=point.Y;result.byX[i]=result.byY[i]=i;
            }
            Array.Sort(result.x,result.byX);
            Array.Sort(result.y,result.byY);
            return result;
        }

        static int Bound(double[] values,double origin,double offset,bool upper)
        {
            int lo=0,hi=values.Length;
            while(lo<hi) {
                int mid=lo+(hi-lo)/2;
                double delta=values[mid]-origin;
                if(delta<offset||(upper&&delta==offset))lo=mid+1;
                else hi=mid;
            }
            return lo;
        }

        internal int Find(Point2d[][] pieces,bool[] used,Point2d end,double radius,double tolerance,out bool reverse)
        {
            int left=Bound(x,end.X,-radius,false),right=Bound(x,end.X,radius,true);
            int bottom=Bound(y,end.Y,-radius,false),top=Bound(y,end.Y,radius,true);
            // Pick the tighter axis, even when a long straight edge has many coincident X or Y coordinates.
            bool useX=right-left<=top-bottom;
            var candidates=useX?byX:byY;
            int stop=useX?right:top,next=-1;
            reverse=false;
            for(int i=useX?left:bottom;i<stop;i++) {
                int endpoint=candidates[i],piece=1+endpoint/2;
                if(used[piece])continue;
                var points=pieces[piece];
                bool atEnd=(endpoint&1)!=0;
                if(!(end.DistanceTo(points[atEnd?points.Length-1:0])<=tolerance))continue;
                if(next>=0)return -1;
                next=piece;reverse=atEnd;
            }
            return next;
        }
    }
    sealed class PreviewAppearance
    {
        readonly Dictionary<Guid,int> copies=new Dictionary<Guid,int>();
        readonly HashSet<Guid> currentMaterialCopies=new HashSet<Guid>();
        internal readonly Dictionary<Guid,HSLColor> Groups=new Dictionary<Guid,HSLColor>();
        internal HSLColor Material;

        internal void AddCopy(Guid pattern,bool currentMaterial)
        {
            int count;copies.TryGetValue(pattern,out count);copies[pattern]=count+1;
            if(currentMaterial)currentMaterialCopies.Add(pattern);
        }

        internal HSLColor Color(Pattern pattern,out bool striped)
        {
            int count;copies.TryGetValue(pattern.PersistentId,out count);
            bool quota=count>=pattern.Constraints.Quota.TotalQuota&&pattern.QuotaFillColorStyle!=PatternFillColorStyle.None;
            var style=quota?pattern.QuotaFillColorStyle:pattern.PatternFillColorStyle;
            striped=quota?pattern.QuotaFillStriped:pattern.PatternFillStriped;
            if(style==PatternFillColorStyle.Material) {
                if(currentMaterialCopies.Contains(pattern.PersistentId)&&Material!=null)return Material;
                style=pattern.PatternFillColorStyle==PatternFillColorStyle.Material?PatternFillColorStyle.Custom:pattern.PatternFillColorStyle;
                striped=pattern.PatternFillStriped;
                quota=false;
            }
            if(style==PatternFillColorStyle.Custom)return quota?pattern.QuotaFillColor:pattern.PatternFillColor;
            if(style==PatternFillColorStyle.Grade) {
                var grade=pattern.ExtendedPatternProperties.GetProperty<PatternGradeProperty>();
                return grade==null?null:grade.Grade.Color;
            }
            HSLColor group;
            return style==PatternFillColorStyle.Group&&Groups.TryGetValue(pattern.Group,out group)?group:null;
        }
    }
    static System.Windows.Media.Imaging.BitmapSource MakePreview(PresentationProject project)
    {
        var current=project.CurrentMaterialTemplate;
        var appearance=new PreviewAppearance { Material=current==null?null:current.Color };
        foreach(var group in project.PatternGroups)appearance.Groups[group.Key]=group.Value.Color;
        foreach(var nest in project.Nests)
            foreach(var copy in nest.Copies)appearance.AddCopy(copy.Source.PersistentId,nest.Material.Template==current);
        return MakePreview(project.Patterns,appearance);
    }
    static System.Windows.Media.Brush PreviewFillBrush(HSLColor fill,bool striped)
    {
        var color=fill.Color;
        if(!striped)return new System.Windows.Media.SolidColorBrush(color);
        var gap=System.Windows.Media.Color.FromArgb(0,color.R,color.G,color.B);
        double step=PreviewStripePeriodPixels/2;
        return new System.Windows.Media.LinearGradientBrush {
            MappingMode=System.Windows.Media.BrushMappingMode.Absolute,SpreadMethod=System.Windows.Media.GradientSpreadMethod.Repeat,
            StartPoint=new System.Windows.Point(0,0),EndPoint=new System.Windows.Point(step,step),
            GradientStops=new System.Windows.Media.GradientStopCollection {
                new System.Windows.Media.GradientStop(color,0),new System.Windows.Media.GradientStop(color,0.5),
                new System.Windows.Media.GradientStop(gap,0.5),new System.Windows.Media.GradientStop(gap,1)
            }
        };
    }
    static void DrawPreviewFill(System.Windows.Media.DrawingContext draw,Pattern pattern,PreviewAppearance appearance,
        PositiveDouble sampling,Func<Point2d,Point2d,System.Windows.Point> project)
    {
        bool striped;
        var color=appearance.Color(pattern,out striped);
        if(color==null||color.Color.A==0)return;
        Poly2d ring;
        try { ring=BuildSampledLoop(pattern.GetPerimeterWithNotches(false).Perimeter,sampling,InsidePlotSamplingInches); }
        catch(Exception error) { Console.WriteLine("Pattern fill preview unavailable for "+pattern.Name+": "+error.Message);return; }
        if(ring==null)return;

        double cos=Math.Cos(pattern.Rotation),sin=Math.Sin(pattern.Rotation);
        var points=ring.Points.Select(point=>project(new Point2d(point.X*cos-point.Y*sin,point.X*sin+point.Y*cos),pattern.Location)).ToArray();
        var path=new System.Windows.Media.StreamGeometry();
        using(var geometry=path.Open()) {
            geometry.BeginFigure(points[0],true,true);
            for(int i=1;i<points.Length-1;i++)geometry.LineTo(points[i],false,false);
        }
        path.Freeze();
        var brush=PreviewFillBrush(color,striped);brush.Freeze();
        draw.DrawGeometry(brush,null,path);
    }
    static void DrawPreviewPath(System.Windows.Media.DrawingContext draw,System.Windows.Media.Brush fill,System.Windows.Media.Pen pen,
        IEnumerable<IList<Point2d>> figures,Func<Point2d,System.Windows.Point> pixel,bool closed)
    {
        var path=new System.Windows.Media.StreamGeometry { FillRule=System.Windows.Media.FillRule.EvenOdd };
        using(var geometry=path.Open())
            foreach(var points in figures) {
                if(points.Count<2)continue;
                geometry.BeginFigure(pixel(points[0]),fill!=null,closed);
                for(int i=1;i<points.Count;i++)geometry.LineTo(pixel(points[i]),pen!=null,false);
            }
        path.Freeze();draw.DrawGeometry(fill,pen,path);
    }
    static void DrawPreviewFont(System.Windows.Media.DrawingContext draw,System.Windows.Media.Brush brush,System.Windows.Media.Pen pen,
        IEnumerable<ContinuousEntity> glyphs,PositiveDouble sampling,Func<Point2d,System.Windows.Point> pixel)
    {
        var closed=new List<IList<Point2d>>();var open=new List<IList<Point2d>>();
        var pieces=new List<Point2d[]>();
        foreach(var glyph in glyphs) {
            var points=glyph.GetPoly(sampling).Points.ToArray();
            if(points.Length<2)continue;
            if(glyph.IsClosed)closed.Add(points);else pieces.Add(points);
        }
        // The SDK may put one contour's lines and Beziers in different positions in the same glyph cache.
        while(pieces.Count>0) {
            var points=pieces[0].ToList();pieces.RemoveAt(0);
            bool ring=false;
            while(true) {
                var end=points[points.Count-1];
                if(points.Count>2&&end.DistanceTo(points[0])<=PreviewGlyphJoinInches){ring=true;break;}
                int next=pieces.FindIndex(part=>part[0].DistanceTo(end)<=PreviewGlyphJoinInches||
                    part[part.Length-1].DistanceTo(end)<=PreviewGlyphJoinInches);
                if(next<0)break;
                var joined=pieces[next];pieces.RemoveAt(next);
                points.AddRange((joined[0].DistanceTo(end)<=PreviewGlyphJoinInches?joined.AsEnumerable():joined.Reverse()).Skip(1));
            }
            (ring?closed:open).Add(points);
        }
        if(closed.Count>0)DrawPreviewPath(draw,brush,null,closed,pixel,true);
        if(open.Count>0)DrawPreviewPath(draw,null,pen,open,pixel,false);
    }
    static System.Windows.Media.Imaging.BitmapSource MakePreview(IEnumerable<Pattern> patterns,PreviewAppearance appearance)
    {
        var workspace=patterns.ToArray();
        var placed=workspace.SelectMany(pattern=>WorkspaceDisplayItems(pattern,true).Select(item=>new {item.Entity,item.FontPrimitives,Origin=pattern.Location})).ToArray();
        var bounds=placed.SelectMany(item=>(item.FontPrimitives??new[]{item.Entity}).Select(entity=>new {Bounds=entity.GetBounds(),item.Origin})).ToArray();
        double minX=bounds.Min(item=>item.Bounds.Min.X+item.Origin.X),minY=bounds.Min(item=>item.Bounds.Min.Y+item.Origin.Y);
        double maxX=bounds.Max(item=>item.Bounds.Max.X+item.Origin.X),maxY=bounds.Max(item=>item.Bounds.Max.Y+item.Origin.Y);
        double width=maxX-minX,height=maxY-minY;
        double scale=Math.Min((PreviewWidthPixels-2*PreviewMarginPixels)/Math.Max(MinimumGeometryDistance,width),
            (PreviewHeightPixels-2*PreviewMarginPixels)/Math.Max(MinimumGeometryDistance,height));
        double left=(PreviewWidthPixels-width*scale)/2,top=(PreviewHeightPixels-height*scale)/2;
        var sampling=new PositiveDouble(Math.Max(MinimumGeometryDistance,0.5/scale));
        Func<Point2d,Point2d,System.Windows.Point> pixel=(point,origin)=>
            new System.Windows.Point(left+(point.X+origin.X-minX)*scale,top+(maxY-origin.Y-point.Y)*scale);
        var visual=new System.Windows.Media.DrawingVisual();
        using(var draw=visual.RenderOpen())
        {
            foreach(var pattern in workspace)DrawPreviewFill(draw,pattern,appearance,sampling,pixel);
            foreach(var item in placed)
            {
                var entity=item.Entity;double originX=item.Origin.X,originY=item.Origin.Y;
                ToolReference tool;
                if(!ToolMap.TryGetValue(entity.Layer,out tool))tool=new ToolReference(ProcessType.Reference,0);
                System.Windows.Media.SolidColorBrush brush;
                if(!PreviewToolBrushes.TryGetValue(tool.ProcessType+":"+tool.Index.ToString(CultureInfo.InvariantCulture),out brush))
                    brush=tool.ProcessType==ProcessType.Cut?System.Windows.Media.Brushes.Crimson:
                        tool.ProcessType==ProcessType.Reference?System.Windows.Media.Brushes.Gray:System.Windows.Media.Brushes.Teal;
                if(brush.Color.A==0)continue;
                var pen=new System.Windows.Media.Pen(brush,PreviewStrokePixels);pen.Freeze();
                Func<Point2d,System.Windows.Point> project=point=>pixel(point,item.Origin);
                if(item.FontPrimitives!=null) {
                    DrawPreviewFont(draw,brush,pen,item.FontPrimitives.OfType<ContinuousEntity>(),sampling,project);
                    continue;
                }
                var text=IsEditableText(entity)?(DiscreteEntity)entity:null;
                if(text==null&&!(entity is ContinuousEntity))
                {
                    var box=entity.GetBounds();
                    draw.DrawEllipse(null,pen,
                        new System.Windows.Point(left+((box.Min.X+box.Max.X)/2+originX-minX)*scale,top+(maxY-originY-(box.Min.Y+box.Max.Y)/2)*scale),PreviewStrokePixels,PreviewStrokePixels);
                    continue;
                }
                var curves=text!=null?text.AbsolutePrimitives.OfType<ContinuousEntity>():entity is ContinuousEntity?new[]{(ContinuousEntity)entity}:Enumerable.Empty<ContinuousEntity>();
                foreach(var curve in curves)
                    DrawPreviewPath(draw,null,pen,new[]{curve.GetPoly(sampling).Points.ToArray()},project,curve.IsClosed);
            }
        }
        // Fit the ink rather than the model bounds so pen joins and glyph overhangs stay inside the PNG.
        var rendered=visual.Drawing;
        var ink=rendered.Bounds;
        if(!ink.IsEmpty&&ink.Width>0&&ink.Height>0) {
            double fit=Math.Min((PreviewWidthPixels-2*PreviewMarginPixels)/ink.Width,
                (PreviewHeightPixels-2*PreviewMarginPixels)/ink.Height);
            var transform=new System.Windows.Media.Matrix(fit,0,0,fit,
                (PreviewWidthPixels-ink.Width*fit)/2-ink.X*fit,(PreviewHeightPixels-ink.Height*fit)/2-ink.Y*fit);
            visual=new System.Windows.Media.DrawingVisual();
            using(var draw=visual.RenderOpen()) {
                draw.PushTransform(new System.Windows.Media.MatrixTransform(transform));
                draw.DrawDrawing(rendered);
                draw.Pop();
            }
        }
        var image=new System.Windows.Media.Imaging.RenderTargetBitmap(PreviewWidthPixels,PreviewHeightPixels,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(visual);image.Freeze();return image;
    }
    static PreviewAppearance ReadMergedPreviewAppearance(XElement root,Func<XElement,XElement> resolve)
    {
        XNamespace a="http://autometrix.com/xml",n="http://autometrix.com/xml/nesting";
        var current=resolve(root.Element(a+"CurrentMaterialTemplate"));
        Func<XElement,HSLColor> color=node=> {
            var value=resolve(node);
            return value==null||!value.HasElements?null:new HSLColor((double)value.Element(a+"Hue"),
                (double)value.Element(a+"Saturation"),(double)value.Element(a+"Lightness"),(double)value.Element(a+"Alpha"));
        };
        var appearance=new PreviewAppearance { Material=color(current==null?null:current.Element(n+"Color")) };
        var groups=root.Element(a+"PatternGroups");
        if(groups!=null)foreach(var item in groups.Elements()) {
            var group=resolve(item.Elements().FirstOrDefault(element=>element.Name.LocalName=="Value")??item);
            Guid id;
            if(Guid.TryParse((string)group.Element(a+"Id"),out id))appearance.Groups[id]=color(group.Element(a+"Color"));
        }
        foreach(var nest in root.Element(a+"Nests").Elements().Select(resolve)) {
            var material=resolve(nest.Element(n+"Material"));
            bool matches=current!=null&&material!=null&&resolve(material.Element(n+"MaterialTemplate"))==current;
            var copies=nest.Element(n+"Copies");
            if(copies==null)continue;
            foreach(var copy in copies.Elements().Select(resolve)) {
                var source=resolve(copy.Element(n+"Source"));Guid id;
                if(source!=null&&Guid.TryParse((string)source.Element(a+"PersistentId"),out id))appearance.AddCopy(id,matches);
            }
        }
        return appearance;
    }
    static void ReadPreviewTools(XElement root)
    {
        PreviewToolBrushes.Clear();var tools=root.Element("PreviewTools");if(tools==null)return;
        foreach(var item in tools.Elements("Tool"))
        {
            ProcessType process;int index;uint argb;string color=S(item,"color","").TrimStart('#');
            if(!Enum.TryParse<ProcessType>(S(item,"process",""),false,out process)||!Enum.IsDefined(typeof(ProcessType),process)||
                !Int32.TryParse(S(item,"index",""),NumberStyles.Integer,CultureInfo.InvariantCulture,out index)||index<0||
                color.Length!=8||!UInt32.TryParse(color,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out argb))
                throw new ArgumentException("Invalid preview tool process, slot or #AARRGGBB color.");
            var brush=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)(argb>>24),(byte)(argb>>16),(byte)(argb>>8),(byte)argb));brush.Freeze();
            PreviewToolBrushes.Add(process+":"+index.ToString(CultureInfo.InvariantCulture),brush);
        }
    }
    struct WorkspaceDisplayItem
    {
        internal readonly Entity Entity;
        internal readonly Entity[] FontPrimitives;
        internal WorkspaceDisplayItem(Entity entity,Entity[] fontPrimitives){Entity=entity;FontPrimitives=fontPrimitives;}
    }
    static Entity RotatedWorkspaceGeometry(Entity entity,Transform2d turn)
    {
        var copy=entity.Clone();
        if(!copy.Transform(turn))throw new InvalidOperationException("Could not orient a pattern in the definition workspace.");
        return copy;
    }
    static IEnumerable<WorkspaceDisplayItem> WorkspaceDisplayItems(Pattern pattern,bool expandFonts)
    {
        var entities=pattern.Entities.AsEnumerable();
        if(pattern.Entities.OfType<ContinuousEntity>().Any(curve=>curve.HasSeam||curve.DynamicEntities.OfType<NativeNotch>().Any())) {
            try { entities=ExpandNativeEffects(pattern.Entities).ToArray(); }
            catch(Exception error) { Console.WriteLine("Native effect preview unavailable for "+pattern.Name+": "+error.Message); }
        }
        bool rotated=pattern.Rotation!=0;
        var turn=new Transform2d();if(rotated)turn.Rotate(pattern.Rotation);
        // Transform the saved outlines, since the PS10 merge reader regenerates PS11 font outlines at a different scale.
        foreach(var entity in entities) {
            var font=entity as FontEntity;
            if(font!=null&&(rotated||expandFonts))
                yield return new WorkspaceDisplayItem(font,font.AbsolutePrimitives.Select(primitive=>rotated?RotatedWorkspaceGeometry(primitive,turn):primitive).ToArray());
            else yield return new WorkspaceDisplayItem(rotated?RotatedWorkspaceGeometry(entity,turn):entity,null);
        }
    }
    static IEnumerable<Entity> WorkspaceEntities(Pattern pattern)
    {
        foreach(var item in WorkspaceDisplayItems(pattern,false)) {
            if(item.FontPrimitives==null)yield return item.Entity;
            else foreach(var primitive in item.FontPrimitives)yield return primitive;
        }
    }
    static void ZeroCutThroughNest(List<Copy> copies,HashSet<Guid> overcut)
    {
        if(!copies.Any(copy=>overcut.Contains(copy.Source.PersistentId)))return;
        double bottom=double.PositiveInfinity;
        foreach(var copy in copies) {
            bottom=Math.Min(bottom,copy.GetBounds().Min.Y);
            if(!copy.Source.Entities.OfType<ContinuousEntity>().Any(entity=>entity.HasSeam||entity.DynamicEntities.OfType<NativeNotch>().Any()))continue;
            foreach(var entity in ExpandNativeEffects(copy.Source.Entities)) {
                var actual=entity.Clone();
                if(!actual.Transform(copy.CopyTransform))throw new InvalidOperationException("Could not find the bottom of an Overcut nest.");
                bottom=Math.Min(bottom,actual.GetBounds().Min.Y);
            }
        }
        if(double.IsNaN(bottom)||double.IsInfinity(bottom)||bottom>=0)return;
        for(int i=0;i<copies.Count;i++) {
            var copy=copies[i];var origin=copy.Location;
            copies[i]=copy.WithLocation(new Point2d(origin.X,origin.Y-bottom));
        }
        Console.WriteLine("OVERCUT NEST SHIFT " + (-bottom).ToString("R",CultureInfo.InvariantCulture));
    }
    static Point2d RotateWorkspacePoint(Point2d point,double angle)
    {
        double c=Math.Cos(angle),s=Math.Sin(angle);
        return new Point2d(c*point.X-s*point.Y,s*point.X+c*point.Y);
    }
    static Entity[] WorkspaceComparisonGeometry(Pattern pattern,double rotation,Point2d offset)
    {
        var move=new Transform2d();move.Rotate(rotation);move.Translate(offset.X,offset.Y);
        return ExpandNativeEffects(pattern.Entities).Select(entity=>{
            var moved=entity.Clone();
            if(!moved.Transform(move))throw new InvalidDataException("Could not compare linked workspace patterns.");
            return moved;
        }).ToArray();
    }
    static double WorkspaceLoopArea(ContinuousEntity curve,PositiveDouble sampling)
    {
        var points=curve.GetPoly(sampling).Points.ToArray();
        if(points.Length<3)return 0;
        var origin=points[0];double area=0;
        for(int i=1;i+1<points.Length;i++)
            area+=(points[i].X-origin.X)*(points[i+1].Y-origin.Y)-(points[i].Y-origin.Y)*(points[i+1].X-origin.X);
        return area;
    }
    static bool SameWorkspaceElement(Entity first,Entity second,PositiveDouble sampling,double tolerance)
    {
        if(first.Layer.Id!=second.Layer.Id||!first.SecondaryLayers.Select(layer=>layer.Id).SequenceEqual(second.SecondaryLayers.Select(layer=>layer.Id)))return false;
        var a=first as ContinuousEntity;var b=second as ContinuousEntity;
        if(a!=null&&b!=null) {
            if(a.IsClosed!=b.IsClosed||a.ExcludeFromPerimeter!=b.ExcludeFromPerimeter||a.Start.DistanceTo(b.Start)>tolerance||
                a.End.DistanceTo(b.End)>tolerance||Math.Abs(a.GetArcLength()-b.GetArcLength())>tolerance)return false;
            if(a.IsClosed&&Math.Sign(WorkspaceLoopArea(a,sampling))!=Math.Sign(WorkspaceLoopArea(b,sampling)))return false;
            return EquivalentEffectCoverage(new[]{a},new[]{b},sampling,tolerance);
        }
        var da=first as DiscreteEntity;var db=second as DiscreteEntity;
        if(da==null||db==null||da.GetType()!=db.GetType()||da.Center.DistanceTo(db.Center)>tolerance||
            Math.Abs(Math.IEEERemainder(da.Rotation-db.Rotation,2*Math.PI))>tolerance)return false;
        var ta=da as TextEntity;var tb=db as TextEntity;
        if(ta!=null)return ta.Text==tb.Text&&Math.Abs(ta.Height-tb.Height)<=tolerance&&Math.Abs(ta.CharacterRotation-tb.CharacterRotation)<=tolerance;
        var pa=da as PointEntity;var pb=db as PointEntity;
        return pa!=null&&pa.Label==pb.Label&&pa.Radius.Equals(pb.Radius);
    }
    static bool CanShareWorkspacePattern(Pattern original,Pattern instance,double tolerance)
    {
        // A redundant unassigned workspace definition can use the already assigned nested source.
        // Competing material assignments must remain independent.
        bool unassigned=String.IsNullOrEmpty(instance.Constraints.MaterialId.MaterialId);
        if(original.PerimeterType!=instance.PerimeterType||original.AllowNesting!=instance.AllowNesting||
            !unassigned&&(!String.Equals(original.Constraints.MaterialId.MaterialId,instance.Constraints.MaterialId.MaterialId,StringComparison.OrdinalIgnoreCase)||
                original.Constraints.MaterialId.ConstraintType!=instance.Constraints.MaterialId.ConstraintType)||
            !original.Constraints.Rotation.Equals(instance.Constraints.Rotation))return false;
        var sourceEffects=original.Entities.OfType<ContinuousEntity>().ToArray();
        var copyEffects=instance.Entities.OfType<ContinuousEntity>().ToArray();
        if(sourceEffects.Count(x=>x.HasSeam)!=copyEffects.Count(x=>x.HasSeam)||
            sourceEffects.Sum(x=>x.DynamicEntities.Count)!=copyEffects.Sum(x=>x.DynamicEntities.Count))return false;
        try {
            var zero=new Point2d(0,0);
            var difference=new Point2d(instance.Location.X-original.Location.X,instance.Location.Y-original.Location.Y);
            var a=WorkspaceComparisonGeometry(original,original.Rotation,zero);
            var b=WorkspaceComparisonGeometry(instance,instance.Rotation,difference).ToList();
            if(a.Length!=b.Count)return false;
            double step=tolerance/NativeEffectSamplingDivisor;
            var sampling=new PositiveDouble(step);
            foreach(var entity in a) {
                int index=b.FindIndex(candidate=>SameWorkspaceElement(entity,candidate,sampling,tolerance-2*step));
                if(index<0)return false;
                b.RemoveAt(index);
            }
            return true;
        } catch(ArgumentException) {return false;}
          catch(InvalidDataException) {return false;}
          catch(InvalidOperationException) {return false;}
    }
    static void ShareWorkspacePatterns(List<Pattern> patterns,List<Nest> nests,Dictionary<Guid,string> sourceKeys,
        Dictionary<Guid,Pattern> tableWorkspacePoses,Dictionary<Guid,string> partStates,double tolerance)
    {
        var placed=new HashSet<Guid>(nests.SelectMany(nest=>nest.Copies).Select(copy=>copy.Source.PersistentId));
        var shared=new Dictionary<Guid,Pattern>();
        var variants=new Dictionary<Guid,Pattern>();
        foreach(var group in patterns.Where(pattern=>sourceKeys.ContainsKey(pattern.PersistentId)).GroupBy(pattern=>sourceKeys[pattern.PersistentId])) {
            var originals=new List<Pattern>();
            foreach(var pattern in group.OrderBy(pattern=>String.IsNullOrEmpty(pattern.Constraints.MaterialId.MaterialId))
                .ThenBy(pattern=>placed.Contains(pattern.PersistentId))) {
                var match=originals.FirstOrDefault(original=>CanShareWorkspacePattern(original,pattern,tolerance));
                if(match==null)originals.Add(pattern);
                else shared.Add(pattern.PersistentId,match);
            }
            var standalone=group.FirstOrDefault(pattern=>!placed.Contains(pattern.PersistentId));
            Pattern primary=null;
            if(standalone!=null&&!shared.TryGetValue(standalone.PersistentId,out primary))primary=standalone;
            if(primary==null)primary=originals[0];
            // Changed copies are still editable patterns, but should not stack over the original.
            foreach(var variant in originals.Where(pattern=>pattern!=primary)) {
                Pattern tablePose;
                if(tableWorkspacePoses.TryGetValue(variant.PersistentId,out tablePose))variants.Add(variant.PersistentId,tablePose);
            }
        }
        if(shared.Count==0&&variants.Count==0)return;
        for(int index=0;index<nests.Count;index++) {
            var nest=nests[index];
            if(!nest.Copies.Any(copy=>shared.ContainsKey(copy.Source.PersistentId)||variants.ContainsKey(copy.Source.PersistentId)))continue;
            nests[index]=nest.With(copies:nest.Copies.Select(copy=>{
                Pattern source;
                if(shared.TryGetValue(copy.Source.PersistentId,out source)) {
                    var local=RotateWorkspacePoint(new Point2d(source.Location.X-copy.Source.Location.X,source.Location.Y-copy.Source.Location.Y),
                        -copy.Source.Rotation);
                    // Shift the pivot into the shared source's frame, then keep the existing nest transform.
                    copy=copy.WithLocation(copy.CopyTransform.Transform(local)).WithRotation(copy.Rotation+source.Rotation-copy.Source.Rotation).WithSource(source);
                }
                return variants.TryGetValue(copy.Source.PersistentId,out source)?copy.WithSource(source):copy;
            }));
        }
        patterns.RemoveAll(pattern=>shared.ContainsKey(pattern.PersistentId));
        for(int i=0;i<patterns.Count;i++) {
            Pattern variant;
            if(variants.TryGetValue(patterns[i].PersistentId,out variant))patterns[i]=variant;
        }
        foreach(var key in shared.Keys)partStates.Remove(key);
        Console.WriteLine("WORKSPACE PATTERNS SHARED|"+shared.Count.ToString(CultureInfo.InvariantCulture));
    }
    static Entity InformationFrame(Layer layer,double left,double bottom,double right,double top)
    {
        return new Poly2d(new[]{new Point2d(left,top),new Point2d(left,bottom),new Point2d(right,bottom),new Point2d(right,top),new Point2d(left,top)})
            .GetEntity(layer,NoLayers,null,NoDynamic);
    }
    static Pattern InformationPattern(IEnumerable<Entity> entities,string name)
    {
        return new Pattern(entities,PerimeterType.Derived,new Point2d(0,0),0,name).With(allowNesting:false,
            patternFillColorStyle:PatternFillColorStyle.None,quotaFillColorStyle:PatternFillColorStyle.None,copyFillColorStyle:CopyFillColorStyle.None);
    }
    sealed class WorkspaceNest
    {
        public readonly Guid Id;
        public readonly string Material;
        public readonly double Width,Length;
        public readonly Copy[] Copies;
        public WorkspaceNest(Guid id,string material,double width,double length,IEnumerable<Copy> copies)
        {Id=id;Material=material;Width=width;Length=length;Copies=copies.ToArray();}
    }

    static IEnumerable<Entity> HeaderWithoutPreview(Pattern header,Layer layer)
    {
        var preview=header.Entities.OfType<PolyEntity>().SingleOrDefault(entity=>entity.IsClosed&&
            !entity.ExcludeFromPerimeter&&entity.Layer.Name==TableInformation.PreviewLayer);
        if(preview==null)return header.Entities;
        var box=preview.GetBounds();
        var left=preview.Points.Where(point=>point.X==box.Min.X).ToArray();
        double bottom=left.Min(point=>point.Y),top=left.Max(point=>point.Y);
        // The divider identifies the label width when the preview no longer matches it.
        double split=header.Entities.OfType<LineEntity>().Where(entity=>entity.ExcludeFromPerimeter&&entity.Layer.Name==TableInformation.PreviewLayer)
            .Select(entity=>entity.GetBounds()).Where(bounds=>bounds.Min.X>box.Min.X&&bounds.Max.X<box.Max.X&&
                bounds.Width<=MinimumGeometryDistance&&Math.Abs(bounds.Max.Y-top)<=MinimumGeometryDistance&&
                bounds.Min.Y>=bottom-MinimumGeometryDistance&&bounds.Min.Y<top)
            .Select(bounds=>(double?)bounds.Min.X).FirstOrDefault()??box.Center.X;
        return header.Entities.Where(entity=>entity.Layer.Name!=TableInformation.PreviewLayer).Concat(new[]{
            InformationFrame(layer,box.Min.X,bottom,split,top)});
    }

    static bool ClipPreviewParameter(double direction,double distance,ref double first,ref double last)
    {
        if(direction==0)return distance>=0;
        double t=distance/direction;
        if(direction<0)first=Math.Max(first,t);else last=Math.Min(last,t);
        return first<=last;
    }
    static bool ClipPreviewSegment(Point2d a,Point2d b,double width,double length,out Point2d start,out Point2d end)
    {
        double dx=b.X-a.X,dy=b.Y-a.Y,first=0,last=1;
        start=a;end=b;
        if(!ClipPreviewParameter(-dx,a.X,ref first,ref last)||!ClipPreviewParameter(dx,length-a.X,ref first,ref last)||
            !ClipPreviewParameter(-dy,a.Y,ref first,ref last)||!ClipPreviewParameter(dy,width-a.Y,ref first,ref last))return false;
        start=new Point2d(Math.Max(0,Math.Min(length,a.X+first*dx)),Math.Max(0,Math.Min(width,a.Y+first*dy)));
        end=new Point2d(Math.Max(0,Math.Min(length,a.X+last*dx)),Math.Max(0,Math.Min(width,a.Y+last*dy)));
        return start.DistanceTo(end)>MinimumGeometryDistance;
    }
    static IEnumerable<Point2d[]> PreviewPaths(Point2d[] points,ITransform2d transform,double width,double length)
    {
        if(points.Length<2)yield break;
        var run=new List<Point2d>();
        var previous=transform.Transform(points[0]);
        for(int i=1;i<points.Length;i++) {
            var current=transform.Transform(points[i]);
            Point2d a,b;
            bool visible=ClipPreviewSegment(previous,current,width,length,out a,out b);
            previous=current;
            if(!visible) {
                if(run.Count>1) {yield return run.ToArray();run.Clear();}
                continue;
            }
            if(run.Count>0&&run[run.Count-1].DistanceTo(a)>MinimumGeometryDistance) {
                yield return run.ToArray();run.Clear();
            }
            if(run.Count==0)run.Add(a);
            run.Add(b);
        }
        if(run.Count>1)yield return run.ToArray();
    }
    static string PreviewLabelText(string text)
    {return System.Text.RegularExpressions.Regex.Replace(text??"", @"\s+", " ").Trim();}

    static Tuple<DiscreteEntity,string> FindWorkspacePreviewLabel(Pattern source,Dictionary<Guid,string> partLabels)
    {
        string name;
        bool authored=partLabels.TryGetValue(source.PersistentId,out name);
        if(!authored) {
            name=source.Name;
            if(name.EndsWith(FaceDownSuffix,StringComparison.OrdinalIgnoreCase))name=name.Substring(0,name.Length-FaceDownSuffix.Length);
        }
        name=PreviewLabelText(name);
        if(name.Length==0)return null;
        var original=source.Entities.Where(IsEditableText).Cast<DiscreteEntity>()
            .Where(text=>PreviewLabelText(WorkspaceHeaderText.Content(text)).Equals(name,StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(InformationTextHeight).FirstOrDefault();
        // A legacy part name alone is not evidence of a label. A marked Rhino
        // part can still have one when its mirrored text was exported as strokes.
        return original==null&&!authored?null:Tuple.Create(original,name);
    }

    static Entity WorkspacePreviewLabel(Copy copy,Tuple<DiscreteEntity,string> label,WorkspaceNest nest,
        Layer layer,double scale,double originX,double originY)
    {
        if(label==null)return null;
        var bounds=copy.GetBounds();
        double left=Math.Max(0,bounds.Min.X),right=Math.Min(nest.Length,bounds.Max.X);
        double bottom=Math.Max(0,bounds.Min.Y),top=Math.Min(nest.Width,bounds.Max.Y);
        if(right<=left||top<=bottom)return null;
        var native=label.Item1;
        var center=bounds.Center;
        double angle=0,characterRotation=0;
        if(native!=null) {
            // Use the native entity's copy transform so flips and half-turns agree with the nest.
            var placed=(DiscreteEntity)native.Clone();
            if(!placed.Transform(copy.CopyTransform))return null;
            center=placed.Center;angle=placed.Rotation;
            var strokeText=placed as TextEntity;
            if(strokeText!=null)characterRotation=strokeText.CharacterRotation;
        }
        if(center.X<=left||center.X>=right||center.Y<=bottom||center.Y>=top)center=new Point2d((left+right)/2,(bottom+top)/2);
        var at=new Point2d(originX+center.X*scale,originY+center.Y*scale);
        double height=(native==null?Math.Min(right-left,top-bottom)*WorkspacePreviewFallbackLabelHeight:InformationTextHeight(native))*scale;
        if(!(height>MinimumGeometryDistance))return null;
        var text=new TextEntity(layer,NoLayers,at,angle,label.Item2,height,characterRotation);
        var ink=text.GetBounds();
        double availableX=Math.Min(center.X-left,right-center.X)*scale,availableY=Math.Min(center.Y-bottom,top-center.Y)*scale;
        double neededX=Math.Max(at.X-ink.Min.X,ink.Max.X-at.X),neededY=Math.Max(at.Y-ink.Min.Y,ink.Max.Y-at.Y);
        double fit=Math.Min(1,Math.Min(availableX/Math.Max(neededX,MinimumGeometryDistance),availableY/Math.Max(neededY,MinimumGeometryDistance)));
        if(fit<1)text=new TextEntity(layer,NoLayers,at,angle,label.Item2,height*fit,characterRotation);
        return text.IsValid()?text:null;
    }

    static Pattern AddWorkspaceTablePreview(Pattern header,WorkspaceNest nest,Layer layer,Dictionary<Guid,string> partLabels,double displayWidth,double displayLength)
    {
        if(!(nest.Length>MinimumGeometryDistance)||!(nest.Width>MinimumGeometryDistance)||nest.Copies.Length==0)return header;
        try {
            var frame=header.Entities.OfType<PolyEntity>().Single(entity=>entity.IsClosed&&!entity.ExcludeFromPerimeter);
            var box=frame.GetBounds();
            double split=box.Max.X,top=box.Max.Y,bottom=box.Min.Y,height=top-bottom;
            double panelLength=height*(displayLength/displayWidth);
            double inset=WorkspaceTablePreviewInsetRatio*Math.Min(height,panelLength);
            double originX=split+inset,originY=bottom+inset;
            double scale=Math.Min((height-2*inset)/Math.Max(displayWidth,nest.Width),
                (panelLength-2*inset)/Math.Max(displayLength,nest.Length));
            if(!(scale>0)||!(panelLength>MinimumGeometryDistance)||Double.IsInfinity(split+panelLength))return header;
            var entities=header.Entities.Where(entity=>!Object.ReferenceEquals(entity,frame)).ToList();
            entities.Insert(0,InformationFrame(layer,box.Min.X,bottom,split+panelLength,top));
            entities.Add(new LineEntity(layer,NoLayers,new Point2d(split,top),new Point2d(split,bottom),null,NoDynamic)
                .With(excludeFromPerimeter:true));
            var sampling=new PositiveDouble(Math.Max(InsidePlotSamplingInches,nest.Length/WorkspaceTablePreviewSamplesAcross));
            var sampled=new Dictionary<Guid,Point2d[][]>();
            var labels=new Dictionary<Guid,Tuple<DiscreteEntity,string>>();
            foreach(var copy in nest.Copies) {
                Point2d[][] paths;
                if(!sampled.TryGetValue(copy.Source.PersistentId,out paths)) {
                    paths=ExpandNativeEffects(copy.Source.Entities).OfType<ContinuousEntity>().Select(curve=> {
                        var points=curve.GetPoly(sampling).Points.ToArray();
                        return curve.IsClosed&&points.Length>2&&points[0].DistanceTo(points[points.Length-1])>MinimumGeometryDistance
                            ?points.Concat(new[]{points[0]}).ToArray():points;
                    }).Where(points=>points.Length>1).ToArray();
                    sampled.Add(copy.Source.PersistentId,paths);
                    labels.Add(copy.Source.PersistentId,FindWorkspacePreviewLabel(copy.Source,partLabels));
                }
                var transform=copy.CopyTransform;
                foreach(var path in paths)
                    foreach(var clipped in PreviewPaths(path,transform,nest.Width,nest.Length)) {
                        var drawn=((ContinuousEntity)new Poly2d(clipped.Select(point=>new Point2d(originX+point.X*scale,originY+point.Y*scale)))
                            .GetEntity(layer,NoLayers,null,NoDynamic)).With(null,null,null,true,null);
                        if(drawn.IsValid())entities.Add(drawn);
                    }
                try {
                    var label=WorkspacePreviewLabel(copy,labels[copy.Source.PersistentId],nest,layer,scale,originX,originY);
                    if(label!=null)entities.Add(label);
                }
                catch(Exception error) {Console.WriteLine("TABLE PREVIEW LABEL SKIPPED|"+copy.Source.Name+"|"+error.Message);}
            }
            return header.With(entities:new EntityCollection(entities));
        }
        catch(Exception error) {
            Console.WriteLine("TABLE PREVIEW SKIPPED|"+header.Name+"|"+error.Message);
            return header;
        }
    }
    static Pattern[] WorkspaceTablePreviews(XElement settings,Pattern[] headers,Dictionary<Guid,Guid> headerNests,IEnumerable<WorkspaceNest> tables,
        Dictionary<Guid,string> partLabels)
    {
        if(settings==null||!B(settings,"tablePreviews",TableInformation.DefaultPreviews)||headerNests.Count==0)return headers;
        var nests=tables.Where(table=>table.Id!=Guid.Empty).GroupBy(table=>table.Id).Where(group=>group.Count()==1)
            .ToDictionary(group=>group.Key,group=>group.Single());
        if(nests.Count==0)return headers;
        double displayWidth=D(settings,"tableDisplayWidth",NestMeasurements.DefaultDisplayWidthInches);
        double displayLength=D(settings,"tableDisplayLength",NestMeasurements.DefaultDisplayLengthInches);
        if(displayWidth<=0)displayWidth=nests.Values.Max(table=>table.Width);
        if(displayLength<=0)displayLength=nests.Values.Max(table=>table.Length);
        if(displayWidth<=MinimumGeometryDistance||displayLength<=MinimumGeometryDistance)return headers;
        var layer=new Layer(TableInformation.PreviewLayer);
        return headers.Select(header=> {
            Guid id;WorkspaceNest table;
            return headerNests.TryGetValue(header.PersistentId,out id)&&nests.TryGetValue(id,out table)
                ?AddWorkspaceTablePreview(header,table,layer,partLabels,displayWidth,displayLength):header;
        }).ToArray();
    }
    static double InformationTextHeight(Entity entity)
    {
        var font=entity as FontEntity;if(font!=null)return font.Height;
        var text=entity as TextEntity;return text==null?0:text.Height;
    }
    static DiscreteEntity SizeMaterialName(DiscreteEntity entity,double height)
    {
        var font=entity as FontEntity;
        if(height<=0)return entity;
        if(font==null)return ((TextEntity)entity).With(height:height);
        var reference=new FontEntity(font.Layer,font.SecondaryLayers,font.Center,font.Rotation,MaterialNameFontSample,font.Font,height,new Point2d(1,1));
        return reference.WithHeight(height).WithText(font.Text);
    }
    static Entity ScaleInformationEntity(Entity entity,double factor)
    {
        var font=entity as FontEntity;
        if(font!=null)return font.WithHeight(font.Height*factor).WithCenter(new Point2d(font.Center.X*factor,font.Center.Y*factor));
        var scale=new Transform2d();scale.Scale(factor,factor);
        if(!entity.Transform(scale))throw new InvalidDataException("Could not resize exported table information.");
        return entity;
    }
    static Entity OnInformationLayer(Entity entity,Layer layer)
    {
        var font=entity as FontEntity;
        if(font!=null) {
            // Rebuild glyphs at the writer's base font size before resizing or converting to the target font format.
            var baseFont=new System.Drawing.Font(font.Font.FontFamily.Name,NativeFontPointSize,font.Font.Style,System.Drawing.GraphicsUnit.Point);
            return new FontEntity(layer,NoLayers,font.Center,font.Rotation,font.Text,baseFont,font.Height,new Point2d(1,1))
                .WithWidthAndHeight(font.Width,font.Height);
        }
        return entity.With(layer,NoLayers,null,null,null);
    }
    sealed class WorkspaceHeaderText
    {
        public readonly DiscreteEntity Entity;
        public readonly RectangularBounds Bounds;
        public readonly bool IsCount;
        public WorkspaceHeaderText(DiscreteEntity entity,bool isIdentity)
        {
            Entity=entity;Bounds=entity.GetBounds();
            IsCount=!isIdentity&&(IsPartCount(entity)||IsSectionCount(entity));
        }
        public static bool IsPartCount(DiscreteEntity entity) { return IsCountOf(entity,"part","parts"); }
        public static bool IsSectionCount(DiscreteEntity entity) { return IsCountOf(entity,"section","sections"); }
        static bool IsCountOf(DiscreteEntity entity,string singular,string plural)
        {
            string value=Content(entity);
            int space=value.IndexOf(' ');long count;
            if(space<1||!Int64.TryParse(value.Substring(0,space),NumberStyles.None,CultureInfo.InvariantCulture,out count))return false;
            string suffix=value.Substring(space+1).Trim();
            return suffix.Equals(singular,StringComparison.OrdinalIgnoreCase)||suffix.Equals(plural,StringComparison.OrdinalIgnoreCase);
        }
        public DiscreteEntity Align(double edge,bool right)
        {
            return Entity.WithCenter(new Point2d(Entity.Center.X+edge-(right?Bounds.Max.X:Bounds.Min.X),Entity.Center.Y));
        }
        public static string Content(DiscreteEntity entity)
        {
            var font=entity as FontEntity;return (font!=null?font.Text:((TextEntity)entity).Text).Trim();
        }
        public static DiscreteEntity WithText(DiscreteEntity entity,string value)
        {
            var font=entity as FontEntity;
            if(font!=null)return font.WithText(value);
            return ((TextEntity)entity).With(text:value);
        }
    }
    static class WorkspaceHeaderSize
    {
        static readonly char[] Separators={'x','X','\u00d7'}; // Recognize vNest's x and edited multiplication signs.
        static WorkspaceHeaderText FormatSize(DiscreteEntity source,string length,string width,string compactFont)
        {
            if(compactFont!=null) {
                length=Compact(length);
                width=Compact(width);
            }
            string value=length+" x "+width;
            // Shared PS10/11 merges can contain older stroke labels that cannot display compact glyphs.
            var label=compactFont!=null&&value.IndexOf('\u2044')>=0&&source is TextEntity
                ?TextFromRequest(new XElement("Text",new XAttribute("fontFamily",compactFont),
                    new XAttribute("height",InformationTextHeight(source)),value),source.Layer,source.Center,source.Rotation)
                :WorkspaceHeaderText.WithText(source,value);
            return new WorkspaceHeaderText(label,false);
        }
        static string Compact(string value)
        {
            double inches;
            return value.IndexOf('/')>=0&&NestMeasurements.TryDimension(value,out inches)?NestMeasurements.CompactInches(inches):value;
        }
        static bool TryDimension(string value,out string formatted)
        {
            double number;
            if(NestMeasurements.TryDimension(value,out number)) {formatted=NestMeasurements.PlainFractions(value.Trim());return true;}
            formatted=null;return false;
        }
        static bool TryTriplet(DiscreteEntity[] texts,int index,out string length,out string width)
        {
            length=width=null;
            if(index+2>=texts.Length)return false;
            string symbol=WorkspaceHeaderText.Content(texts[index+1]);
            return symbol.Length==1&&Separators.Contains(symbol[0])&&
                TryDimension(WorkspaceHeaderText.Content(texts[index]),out length)&&TryDimension(WorkspaceHeaderText.Content(texts[index+2]),out width);
        }
        public static bool IsTriplet(DiscreteEntity[] texts,int index)
        {
            string length,width;return TryTriplet(texts,index,out length,out width);
        }
        public static WorkspaceHeaderText Read(DiscreteEntity[] texts,int index,string compactFont,out int count)
        {
            var source=texts[index];string length,width;
            if(TryTriplet(texts,index,out length,out width)) {count=3;return FormatSize(source,length,width,compactFont);}
            count=1;
            string[] split=WorkspaceHeaderText.Content(source).Split(Separators);
            return split.Length==2&&TryDimension(split[0],out length)&&TryDimension(split[1],out width)?FormatSize(source,length,width,compactFont):null;
        }
    }
    sealed class WorkspaceHeaderRow
    {
        public readonly WorkspaceHeaderText Identity;
        public readonly WorkspaceHeaderText[] Counts;
        public readonly WorkspaceHeaderText[] Details;
        public readonly WorkspaceHeaderText Size;
        public WorkspaceHeaderRow(DiscreteEntity[] texts,bool hasIdentity,string compactFont)
        {
            if(hasIdentity)Identity=new WorkspaceHeaderText(texts[0],true);
            var details=new List<WorkspaceHeaderText>();
            for(int i=hasIdentity?1:0;i<texts.Length;i++) {
                int consumed=1;
                var size=Size==null?WorkspaceHeaderSize.Read(texts,i,compactFont,out consumed):null;
                if(size==null)details.Add(new WorkspaceHeaderText(texts[i],false));
                else {
                    Size=size;
                    i+=consumed-1;
                }
            }
            Counts=details.Where(text=>text.IsCount).ToArray();Details=details.Where(text=>!text.IsCount).ToArray();
        }
    }
    static DiscreteEntity[][] WorkspaceHeaderTextRows(IEnumerable<Entity> entities,out bool stacked)
    {
        var texts=entities.Where(IsEditableText).Cast<DiscreteEntity>().ToArray();
        var rows=GroupAnnotationRows(texts.Select(text=>text.Center).ToArray()).AsEnumerable().Reverse()
            .Select(row=>row.Select(index=>texts[index]).ToArray()).ToArray();
        stacked=rows.Select(row=>row.Where(text=>!WorkspaceHeaderText.IsSectionCount(text)).ToArray())
            .All(row=>row.Length==1||row.Length==3&&WorkspaceHeaderSize.IsTriplet(row,0));
        return rows;
    }
    static int?[] WorkspaceSectionCounts(XElement settings,Guid?[] sources,WorkspaceNest[] tables)
    {
        if(settings==null)return null;
        double start=D(settings,"sectionStart",NestMeasurements.DefaultSectionStartInches);
        double spacing=D(settings,"sectionSpacing",NestMeasurements.DefaultSectionSpacingInches);
        var nests=tables.ToLookup(table=>table.Id);
        return sources.Select(id=> {
            var table=id.HasValue?nests[id.Value].FirstOrDefault():null;
            return table==null||table.Copies.Length==0?(int?)null:
                NestMeasurements.LastOccupiedSection(MaterialUsageForTable(table.Material,table.Copies,0).Item3,start,spacing);
        }).ToArray();
    }
    static string CompactTableFractionFont(XElement settings)
    {
        return settings!=null&&B(settings,"compactFractions",false)&&!B(settings,"sharedStrokeText",DefaultSharedStrokeText)
            ?S(settings,"fontFamily",DefaultUsageFontFamily):null;
    }
    static Pattern[] NormalizeWorkspaceHeaders(Pattern[] headers,Layer layer,bool sharedStrokeText=false,int?[] sections=null,string compactFont=null)
    {
        if(headers.Length==0)return headers;
        var prepared=headers.Select((header,index)=> {
            var section=sections==null?(int?)null:sections[index];
            var entities=HeaderWithoutPreview(header,layer).Where(entity=>!section.HasValue||!IsEditableText(entity)||
                !WorkspaceHeaderText.IsSectionCount((DiscreteEntity)entity)).Select(entity=> {
                var font=sharedStrokeText?entity as FontEntity:null;
                return font==null?OnInformationLayer(entity,layer):
                    new TextEntity(layer,NoLayers,font.Center,font.Rotation,font.Text,font.Height,0);
            }).ToArray();
            var text=entities.Where(IsEditableText).Cast<DiscreteEntity>().FirstOrDefault();
            if(text!=null&&text.Rotation!=0) {
                var turn=new Transform2d();turn.Rotate(-text.Rotation);
                foreach(var entity in entities)if(!entity.Transform(turn))throw new InvalidDataException("Could not orient exported table information.");
            }
            bool stacked;
            var rows=WorkspaceHeaderTextRows(entities,out stacked);
            var material=rows.Length>=LegacyHeaderIdentityRows?rows[stacked?0:1][0]:null;
            // Material glyphs may be taller than the font sample; they must not increase the font size on a later merge.
            double height=entities.Where(entity=>!Object.ReferenceEquals(entity,material)).Select(InformationTextHeight).DefaultIfEmpty(0).Max();
            return new {header.Name,Entities=entities,Material=material,Height=height,Section=section};
        }).ToArray();
        double maximumHeight=prepared.Max(header=>header.Height);
        var fitted=prepared.Select(header=> {
            double factor=header.Height>0?maximumHeight/header.Height:1;
            var entities=header.Entities.Select(entity=> {
                if(factor>1)entity=ScaleInformationEntity(entity,factor);
                return entity;
            }).ToArray();
            if(header.Material!=null) {
                int material=Array.IndexOf(header.Entities,header.Material);
                entities[material]=SizeMaterialName((DiscreteEntity)entities[material],maximumHeight);
            }
            var frame=entities.OfType<PolyEntity>().SingleOrDefault(entity=>entity.IsClosed&&!entity.ExcludeFromPerimeter);
            if(frame==null)throw new InvalidDataException("Exported table information needs one rectangular frame.");
            var boxes=entities.Select(entity=>entity.GetBounds()).ToArray();
            var content=entities.Where(entity=>!Object.ReferenceEquals(entity,frame)).Select(entity=>entity.GetBounds()).DefaultIfEmpty(frame.GetBounds()).ToArray();
            bool stacked;
            var textRows=WorkspaceHeaderTextRows(entities,out stacked);
            if(header.Section.HasValue) {
                int row=Array.FindIndex(textRows,texts=>texts.Any(WorkspaceHeaderText.IsPartCount));
                if(row>0) {
                    var part=textRows[row].First(WorkspaceHeaderText.IsPartCount);
                    string caption=header.Section.Value.ToString(CultureInfo.InvariantCulture)+(header.Section.Value==1?" section":" sections");
                    var count=WorkspaceHeaderText.WithText(part,caption).WithCenter(new Point2d(part.Center.X,textRows[row-1][0].Center.Y));
                    textRows[row-1]=textRows[row-1].Concat(new[]{count}).ToArray();
                }
            }
            // The enclosed header leads each row with an identity. Older headers put each field on its own row.
            var rows=textRows.Select((row,index)=>new WorkspaceHeaderRow(row,!stacked||index<LegacyHeaderIdentityRows,compactFont)).ToArray();
            return new {header.Name,Rows=rows,Entities=entities.Where(entity=>!Object.ReferenceEquals(entity,frame)&&!IsEditableText(entity)).ToArray(),
                Left=boxes.Min(box=>box.Min.X),Right=boxes.Max(box=>box.Max.X),Height=boxes.Max(box=>box.Max.Y)-boxes.Min(box=>box.Min.Y),
                ContentBottom=content.Min(box=>box.Min.Y),ContentTop=content.Max(box=>box.Max.Y)};
        }).ToArray();
        var allRows=fitted.SelectMany(header=>header.Rows).ToArray();
        double inset=maximumHeight*InformationTextPaddingFactor,gap=maximumHeight*WorkspaceHeaderColumnGapRatio;
        double leftWidth=allRows.Select(row=>row.Identity==null?0:row.Identity.Bounds.Width).DefaultIfEmpty(0).Max();
        double middleWidth=allRows.Select(row=>row.Counts.Sum(text=>text.Bounds.Width)+Math.Max(0,row.Counts.Length-1)*gap).DefaultIfEmpty(0).Max();
        double rightWidth=allRows.Select(row=>row.Details.Sum(text=>text.Bounds.Width)+Math.Max(0,row.Details.Length-1)*gap+
            (row.Size==null?0:row.Size.Bounds.Width+(row.Details.Length>0?gap:0))).DefaultIfEmpty(0).Max();
        double leftGap=leftWidth>0&&(middleWidth>0||rightWidth>0)?gap:0;
        double rightGap=middleWidth>0&&rightWidth>0?maximumHeight*WorkspaceHeaderDetailsGapRatio:0;
        double width=Math.Max(fitted.Max(header=>header.Right-header.Left),2*inset+leftWidth+leftGap+middleWidth+rightGap+rightWidth);
        double heightAll=fitted.Max(header=>Math.Max(header.Height,header.ContentTop-header.ContentBottom+2*inset));
        return fitted.Select(header=> {
            double x=(header.Left+header.Right)/2,y=(header.ContentTop+header.ContentBottom)/2;
            double left=x-width/2,right=x+width/2;
            double leftEdge=left+inset,rightEdge=right-inset;
            double middleEdge=Math.Max(leftEdge+leftWidth+leftGap+middleWidth,
                Math.Min(rightEdge-rightWidth-rightGap,leftEdge+(rightEdge-leftEdge)*WorkspaceHeaderMiddleAnchor));
            var entities=new List<Entity> { InformationFrame(layer,left,y-heightAll/2,right,y+heightAll/2) };
            entities.AddRange(header.Entities);
            foreach(var row in header.Rows) {
                if(row.Identity!=null)entities.Add(row.Identity.Align(leftEdge,false));
                double edge=middleEdge;
                foreach(var count in row.Counts.Reverse()) {
                    entities.Add(count.Align(edge,true));edge-=count.Bounds.Width+gap;
                }
                edge=rightEdge;
                if(row.Size!=null) {
                    entities.Add(row.Size.Align(edge,true));
                    edge-=row.Size.Bounds.Width+gap;
                }
                foreach(var detail in row.Details.Reverse()) {
                    entities.Add(detail.Align(edge,true));edge-=detail.Bounds.Width+gap;
                }
            }
            return InformationPattern(entities,header.Name);
        }).ToArray();
    }
    static Pattern[] ArrangeWorkspaceInformation(Pattern[] workspace,Pattern[] headers,Pattern summary,double workspaceGap,double headerGap)
    {
        if(headers.Length==0&&summary==null)return new Pattern[0];
        var bounds=workspace.Length==0?new double[4]:MergeBounds(workspace);
        double left=bounds[2]+workspaceGap,top=bounds[3];
        var placed=new List<Pattern>();
        Func<Pattern,Pattern> place=pattern=> {
            var boxes=pattern.Entities.Select(entity=>entity.GetBounds()).ToArray();
            double maxY=boxes.Max(box=>box.Max.Y);
            var result=pattern.With(location:new Point2d(left-boxes.Min(box=>box.Min.X),top-maxY));
            top-=maxY-boxes.Min(box=>box.Min.Y);
            return result;
        };
        if(summary!=null) {placed.Add(place(summary));top-=UsageToHeaderGap;}
        foreach(var header in headers) {placed.Add(place(header));top-=headerGap;}
        return placed.ToArray();
    }
    static Tuple<string,int,double> MaterialUsageForTable(string name,IEnumerable<Copy> placements,double allowance)
    {
        int count=0;double occupied=0;
        foreach(var copy in placements) {
            occupied=Math.Max(occupied,copy.GetBounds().Max.X);
            count++;
        }
        return Tuple.Create(name,count,count>0?occupied+allowance:0);
    }
    static string FormatRoundedUpLength(double length,int precision)
    {
        double scale=Math.Pow(10,precision);
        return (NestMeasurements.CeilingUnits(length*scale)/scale).ToString("F"+precision.ToString(CultureInfo.InvariantCulture),CultureInfo.InvariantCulture);
    }
    static Pattern BuildWorkspaceMaterialUsage(XElement settings,IEnumerable<Tuple<string,int,double>> tables,Layer layer)
    {
        var usage=tables.Where(table=>table.Item2>0).GroupBy(table=>table.Item1,StringComparer.OrdinalIgnoreCase)
            .OrderBy(group=>group.Key,StringComparer.OrdinalIgnoreCase)
            .Select(group=>Tuple.Create(group.Key,group.Sum(table=>table.Item2),group.Sum(table=>table.Item3))).ToArray();
        if(usage.Length==0)return null;
        int yardDecimals=UsagePrecision.Clamp(D(settings,"yardDecimals",UsagePrecision.DefaultYards));
        double height=Math.Max(DefaultUsageTextHeight,D(settings,"minimumLabelHeight",DefaultUsageTextHeight));
        double padding=height*InformationTextPaddingFactor,gap=height*UsageRowGapFactor;
        string family=B(settings,"sharedStrokeText",DefaultSharedStrokeText)?"":S(settings,"fontFamily",DefaultUsageFontFamily);
        bool compact=CompactTableFractionFont(settings)!=null;
        var origin=new Point2d(0,0);
        Func<string,double,DiscreteEntity> makeText=(content,size)=>TextFromRequest(
            new XElement("Text",new XAttribute("height",size),new XAttribute("fontFamily",family),content),layer,origin,0);
        var headings=new[]{"Material","yds","ft + in","in","Parts"};
        var rows=new[]{headings}.Concat(usage.Select(item=>new[]{item.Item1,FormatRoundedUpLength(item.Item3/NestMeasurements.InchesPerYard,yardDecimals),
            NestMeasurements.Feet(item.Item3),compact?NestMeasurements.CompactInches(item.Item3):NestMeasurements.Inches(item.Item3),
            item.Item2.ToString(CultureInfo.InvariantCulture)}))
            .Select((row,index)=>row.Select((text,column)=> {
                var label=makeText(text,index==0?height*UsageHeadingTextFactor:height);
                return index>0&&column==0?SizeMaterialName(label,height):label;
            }).ToArray()).ToArray();
        var widths=Enumerable.Range(0,headings.Length).Select(column=>rows.Max(row=>row[column].GetBounds().Width)+2*padding).ToArray();
        double width=widths.Sum();
        var entities=new List<Entity>();
        double y=-padding;
        for(int rowIndex=0;rowIndex<rows.Length;rowIndex++) {
            var row=rows[rowIndex];
            double x=0,rowHeight=row.Max(text=>text.GetBounds().Height);
            for(int column=0;column<row.Length;column++) {
                var box=row[column].GetBounds();
                double centerX=column==0?x+padding-box.Min.X:x+widths[column]-padding-box.Max.X;
                entities.Add(row[column].WithCenter(new Point2d(centerX,y-box.Max.Y)));
                x+=widths[column];
            }
            y-=rowHeight+(rowIndex==0?height*UsageHeadingGapFactor:rowIndex<rows.Length-1?gap:0);
        }
        entities.Insert(0,InformationFrame(layer,0,y-padding,width,0));
        return InformationPattern(entities,MaterialUsagePatternName);
    }
    static XDocument ReadMergeProject(ZipArchive archive)
    {
        if(archive.Entries.Count>MaximumMergeArchiveEntries)throw new InvalidDataException("The existing project contains too many archive entries.");
        var entries=archive.Entries.Where(entry=>entry.FullName=="project.xml").ToArray();
        if(entries.Length!=1||entries[0].Length>MaximumMergeXmlBytes)throw new InvalidDataException("The project XML is missing, duplicated or too large.");
        using(var stream=entries[0].Open())using(var reader=XmlReader.Create(stream,new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaximumMergeXmlBytes})) {
            var document=XDocument.Load(reader);
            if(document.Root==null||document.Root.Name!=XName.Get("PresentationProject","http://autometrix.com/xml"))throw new InvalidDataException("The selected file is not a PatternSmith project.");
            return document;
        }
    }
    static Pattern[] MergePatterns(XElement root)
    {
        XNamespace a="http://autometrix.com/xml";
        var source=root.Element(a+"Patterns");if(source==null)throw new InvalidDataException("The project has no pattern collection.");
        var collection=new XElement(source);
        foreach(var attribute in root.Attributes().Where(attribute=>attribute.IsNamespaceDeclaration))
            if(collection.Attribute(attribute.Name)==null)collection.Add(new XAttribute(attribute));
        var dictionary=new XmlDictionary();
        var serializer=new DataContractSerializer(typeof(Pattern[]),new DataContractSerializerSettings {
            RootName=dictionary.Add("Patterns"),RootNamespace=dictionary.Add(a.NamespaceName),MaxItemsInObjectGraph=Int32.MaxValue});
        // Only patterns are read. MaterialCollection's global-library import callback is never invoked.
        using(var reader=XmlReader.Create(new StringReader(collection.ToString(SaveOptions.DisableFormatting)),new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaximumMergeXmlBytes}))
            return (Pattern[])serializer.ReadObject(reader);
    }
    [DataContract(Name="ClipboardPatternContainer",Namespace="http://autometrix.com/xml")]
    sealed class WorkspaceClipboard
    {
        // PS11 serializes its base-class tool map before the workspace pattern collection.
        [DataMember(Order=0)] public ReadOnlyDictionary<Layer,ToolReference> ToolReferenceMap;
        [DataMember(Order=1)] public Dictionary<Guid,Autometrix.Core.Imaging.BackgroundPhotoFilePaths> FilePaths;
        [DataMember(Order=2)] public ReadOnlyCollection<Group> PatternGroups;
        [DataMember(Order=3)] public ReadOnlyCollection<Pattern> Patterns;
        [DataMember(Order=4)] public string ProjectFileName;
    }
    [DataContract(Name="ClipboardEntityContainer",Namespace="http://autometrix.com/xml")]
    sealed class EditorClipboard
    {
        [DataMember(Order=0)] public ReadOnlyDictionary<Layer,ToolReference> ToolReferenceMap;
        [DataMember(Order=1)] public EntityCollection Entities;
    }
    static XElement SerializeClipboard(object container)
    {
        var xml=new StringBuilder();
        using(var writer=XmlWriter.Create(xml))Autometrix.Core.Serialization.Operations.Write(container,writer,null);
        return XElement.Parse(xml.ToString());
    }
    [DataContract(Namespace="http://autometrix.com/xml")]
    sealed class WorkspaceUsageFragment
    {
        [DataMember(Order=0)] public Pattern[] Patterns;
        [DataMember(Order=1)] public ToolReferenceMap ToolReferences;
    }
    static void MarkWorkspaceInformation(XElement root,Guid? summary,HashSet<Guid> headers,Dictionary<Guid,Guid> headerNests)
    {
        XNamespace a=root.Name.Namespace;
        foreach(var pattern in root.Element(a+"Patterns").Elements()) {
            Guid? id=(Guid?)pattern.Element(a+"PersistentId");
            if(id.HasValue&&id==summary)pattern.Add(new XElement(a+MaterialUsageMarker,true));
            else if(id.HasValue&&headers.Contains(id.Value)) {
                pattern.Add(new XElement(a+TableInformationMarker,true));
                Guid table;
                if(headerNests.TryGetValue(id.Value,out table))pattern.Add(new XElement(a+TableInformation.NestIdMember,table));
            }
        }
    }
    static Dictionary<Guid,string> ReadWorkspacePartLabels(XElement root)
    {
        XNamespace a=root.Name.Namespace;
        return root.Element(a+"Patterns").Elements().Where(pattern=>pattern.Element(a+TableInformation.PartLabelMember)!=null)
            .ToDictionary(pattern=>(Guid)pattern.Element(a+"PersistentId"),pattern=>(string)pattern.Element(a+TableInformation.PartLabelMember));
    }
    static void MarkWorkspacePartLabels(XElement root,Dictionary<Guid,string> partLabels)
    {
        XNamespace a=root.Name.Namespace;
        foreach(var pattern in root.Element(a+"Patterns").Elements()) {
            Guid id;string label;
            if(Guid.TryParse((string)pattern.Element(a+"PersistentId"),out id)&&partLabels.TryGetValue(id,out label))
                pattern.Add(new XElement(a+TableInformation.PartLabelMember,label));
        }
    }
    static HashSet<Guid> RemoveWorkspaceInformation(XElement root,out Dictionary<Guid,Guid?> headerIds)
    {
        XNamespace a=root.Name.Namespace,p="http://autometrix.com/xml/plotting",e="http://autometrix.com/xml/entities",
            z="http://schemas.microsoft.com/2003/10/Serialization/";
        var collection=root.Element(a+"Patterns");
        var information=collection.Elements().Where(node=>(bool?)node.Element(a+MaterialUsageMarker)==true||(bool?)node.Element(a+TableInformationMarker)==true).ToArray();
        var patternIds=new HashSet<Guid>(information.Select(node=>(Guid)node.Element(a+"PersistentId")));
        headerIds=new Dictionary<Guid,Guid?>();
        if(information.Length==0)return patternIds;
        var definitions=root.DescendantsAndSelf().Attributes(z+"Id").ToDictionary(id=>id.Value,id=>id.Parent,StringComparer.Ordinal);
        Func<XElement,XElement> resolve=node=>node==null||node.Attribute(z+"Ref")==null?node:definitions[(string)node.Attribute(z+"Ref")];
        XNamespace n="http://autometrix.com/xml/nesting";
        var nestsByLabel=root.Element(a+"Nests").Elements().Select(resolve)
            .ToLookup(nest=>(string)nest.Element(n+"Name")+TableInformation.NameSuffix,StringComparer.OrdinalIgnoreCase);
        foreach(var header in information.Where(node=>(bool?)node.Element(a+TableInformationMarker)==true)) {
            Guid? id=(Guid?)header.Element(a+TableInformation.NestIdMember);
            if(!id.HasValue) {
                var names=nestsByLabel[(string)header.Element(a+"Name")??""].Take(2).ToArray();
                if(names.Length==1)id=(Guid?)names[0].Element(n+"PersistentId");
            }
            headerIds.Add((Guid)header.Element(a+"PersistentId"),id);
        }
        // Cached font outlines can own another layer definition inside the removed information boxes.
        var layers=new HashSet<XElement>(information.SelectMany(node=>node.Descendants(e+"Layer"))
            .Where(layer=>layer.Attribute(z+"Id")!=null));
        var tools=root.Element(a+"ToolReferences");
        var removed=new HashSet<XElement>(information.Concat(tools.Elements().Where(entry=>layers.Contains(resolve(entry.Element(p+"Key"))))));
        var ids=new HashSet<string>(removed.SelectMany(node=>node.DescendantsAndSelf().Attributes(z+"Id")).Select(id=>id.Value),StringComparer.Ordinal);
        if(root.Descendants().Attributes(z+"Ref").Any(reference=>ids.Contains(reference.Value)&&!reference.Parent.AncestorsAndSelf().Any(removed.Contains)))
            throw new InvalidDataException("A generated information box is referenced by other project content. Remove that link before merging.");
        foreach(var node in removed)node.Remove();
        foreach(var parent in new[]{collection,tools})if(parent.Attribute(z+"Size")!=null)parent.SetAttributeValue(z+"Size",parent.Elements().Count());
        return patternIds;
    }
    static IEnumerable<WorkspaceNest> ReadMergedWorkspaceNests(XElement root,Func<XElement,XElement> resolve,Pattern[] patterns)
    {
        XNamespace a=root.Name.Namespace,n="http://autometrix.com/xml/nesting";
        var sources=patterns.ToDictionary(pattern=>pattern.PersistentId);
        foreach(var nest in root.Element(a+"Nests").Elements().Select(resolve)) {
            var collection=resolve(nest.Element(n+"Copies"));
            if(collection==null||!collection.HasElements)continue;
            var material=resolve(nest.Element(n+"Material"));
            var template=resolve(material.Element(n+"MaterialTemplate"));
            var copies=collection.Elements().Select(resolve).Select(copy=>ReadMergedCopy(copy,sources[(Guid)resolve(copy.Element(n+"Source")).Element(a+"PersistentId")]));
            var materialPattern=resolve(template.Element(n+"MaterialPattern"));
            double width=materialPattern==null?0:MergedWorkspaceMeasure(resolve(materialPattern.Element(n+"Width")),a);
            double length=MergedWorkspaceMeasure(resolve(material.Element(n+"Length")),a);
            yield return new WorkspaceNest((Guid?)nest.Element(n+"PersistentId")??Guid.Empty,(string)template.Element(n+"Name"),width,length,copies);
        }
    }
    static double MergedWorkspaceMeasure(XElement value,XNamespace project)
    {return value==null?0:(double?)value.Element(project+"Value")??0;}
    static Copy ReadMergedCopy(XElement copy,Pattern pattern)
    {
        XNamespace n="http://autometrix.com/xml/nesting",g="http://autometrix.com/xml/geometry";
        var location=copy.Element(n+"Location");
        return new Copy(pattern,new Point2d((double)location.Element(g+"X"),(double)location.Element(g+"Y")),
            (double)copy.Element(n+"Rotation"),(Axis)Enum.Parse(typeof(Axis),(string)copy.Element(n+"Flip")));
    }
    static void AppendWorkspaceInformation(XElement root,XElement settings,Pattern[] information,Pattern summary,Dictionary<Guid,Guid> headerNests)
    {
        var tools=information.SelectMany(pattern=>pattern.Entities).Select(entity=>entity.Layer).Distinct()
            .ToDictionary(layer=>layer,layer=>new ToolReference(ProcessType.Reference,0));
        var document=new XDocument(SerializeClipboard(new WorkspaceUsageFragment {
            Patterns=information,ToolReferences=new ToolReferenceMap(tools)}));
        Guid? summaryId=summary==null?(Guid?)null:summary.PersistentId;
        MarkWorkspaceInformation(document.Root,summaryId,new HashSet<Guid>(information.Select(pattern=>pattern.PersistentId).Where(id=>id!=summaryId)),headerNests);
        if(!B(settings,"sharedStrokeText",DefaultSharedStrokeText)&&!B(settings,"legacyTableFontSizing",DefaultLegacyTableFontSizing))StorePatternSmith11FontSizes(document);
        XNamespace z="http://schemas.microsoft.com/2003/10/Serialization/";
        string prefix="usage_"+Guid.NewGuid().ToString("N")+"_";
        foreach(var attribute in document.Descendants().Attributes().Where(attribute=>attribute.Name==z+"Id"||attribute.Name==z+"Ref"))
            attribute.Value=prefix+attribute.Value;
        AppendMergeCollection(root,document.Root,"Patterns");AppendMergeCollection(root,document.Root,"ToolReferences");
    }
    static void WriteWorkspaceClipboard(string output,List<Pattern> patterns,Dictionary<Guid,string> partStates)
    {
        var tools=new ReadOnlyDictionary<Layer,ToolReference>(ToolMap);
        var container=new WorkspaceClipboard {
            ToolReferenceMap=tools,
            // Native paste queries this dictionary even for patterns with no photos.
            FilePaths=new Dictionary<Guid,Autometrix.Core.Imaging.BackgroundPhotoFilePaths>(),
            PatternGroups=new List<Group>().AsReadOnly(),Patterns=patterns.AsReadOnly(),ProjectFileName=""
        };
        var workspace=new XDocument(SerializeClipboard(container));
        if(partStates.Count>0)AddPartStates(workspace,partStates,clipboard:true);
        var entities=new List<Entity>();
        foreach(var pattern in patterns) {
            var pose=new Transform2d();pose.Rotate(pattern.Rotation);pose.Translate(pattern.Location.X,pattern.Location.Y);
            foreach(var entity in pattern.Entities) {
                var copy=entity.Clone();
                if(!copy.Transform(pose))throw new InvalidOperationException("Could not position PatternSmith editor geometry.");
                entities.Add(copy);
            }
        }
        var editor=SerializeClipboard(new EditorClipboard {ToolReferenceMap=tools,Entities=new EntityCollection(entities)});
        var document=new XDocument(new XElement("PatternSmithClipboard",workspace.Root,editor));
        using(var writer=XmlWriter.Create(output,new XmlWriterSettings{Encoding=new UTF8Encoding(false)}))document.Save(writer);
    }
    static void AddPartStates(XDocument document,Dictionary<Guid,string> states,bool clipboard=false)
    {
        XNamespace a=document.Root.Name.Namespace;
        int written=0;
        var patterns=document.Root.Element(a+"Patterns");
        if(clipboard)patterns=patterns.Element(XName.Get("list",vTools.Commands.PatternSmithPartContract.CollectionNamespace));
        foreach(var pattern in patterns.Elements()) {
            Guid id;string state;
            if(!Guid.TryParse((string)pattern.Element(a+"PersistentId"),out id)||!states.TryGetValue(id,out state))continue;
            pattern.Add(new XElement(a+vTools.Commands.PatternSmithPartContract.StateMember,state));written++;
            // Pattern.With replaces the outer pattern but retains its constraints
            // during ordinary workspace edits such as move and rename.
            var constraints=pattern.Element(a+"Constraints");
            if(constraints!=null)constraints.Add(new XElement(XName.Get(vTools.Commands.PatternSmithPartContract.StateMember,
                vTools.Commands.PatternSmithPartContract.ConstraintNamespace),state));
        }
        if(written!=states.Count)throw new InvalidDataException("Could not match vTools metadata to the serialized patterns.");
    }
    static bool StorePatternSmith11FontSizes(XDocument document)
    {
        XNamespace p="http://autometrix.com/xml/plotting",e="http://autometrix.com/xml/entities",
            g="http://autometrix.com/xml/geometry",i="http://www.w3.org/2001/XMLSchema-instance";
        var patterns=document.Root.Element(document.Root.Name.Namespace+"Patterns");
        var fonts=patterns.Descendants(p+"Entity").Where(node=>((string)node.Attribute(i+"type")??"").Split(':').Last()=="Font");
        int resized=0;
        foreach(var font in fonts) {
            var fontData=font.Element(e+"Font");
            var size=fontData==null?null:fontData.Element("Size");
            var scale=font.Element(e+"ScaleFactor");
            var x=scale==null?null:scale.Element(g+"X");var y=scale==null?null:scale.Element(g+"Y");
            var outlines=font.Element(e+"Entities");
            if(size==null||x==null||y==null||outlines==null)throw new InvalidDataException("A table label has incomplete native font metrics.");
            double sy=(double)y,aspect=(double)x/sy;
            float points=(float)((double)size*sy*FontPointsPerInch);
            if(points<=0||Single.IsNaN(points)||Single.IsInfinity(points)||aspect<=0||Double.IsNaN(aspect)||Double.IsInfinity(aspect))
                throw new InvalidDataException("A table label has invalid native font metrics.");
            // PS10 normalizes the font to 40 pt and stores local outlines in inches. PS11 edits the
            // physical font and expects the local outline cache in points, while absolute geometry stays in inches.
            size.SetValue(points);x.SetValue(aspect);y.SetValue(1.0);
            foreach(var coordinate in outlines.Descendants().Where(value=>value.Name==g+"X"||value.Name==g+"Y"))
                coordinate.SetValue((double)coordinate*FontPointsPerInch);
            resized++;
        }
        return resized>0;
    }
    static void FontOutlineSpan(XElement outlines,XNamespace geometry,out double width,out double height)
    {
        width=height=0;
        if(outlines==null)return;
        double left=Double.PositiveInfinity,right=Double.NegativeInfinity,bottom=left,top=right;
        foreach(var coordinate in outlines.Descendants()) {
            if(coordinate.Name==geometry+"X") {double x=(double)coordinate;left=Math.Min(left,x);right=Math.Max(right,x);}
            else if(coordinate.Name==geometry+"Y") {double y=(double)coordinate;bottom=Math.Min(bottom,y);top=Math.Max(top,y);}
        }
        width=Math.Max(0,right-left);height=Math.Max(0,top-bottom);
    }
    static int StorePatternSmith10FontSizes(XDocument document)
    {
        XNamespace p="http://autometrix.com/xml/plotting",e="http://autometrix.com/xml/entities",
            g="http://autometrix.com/xml/geometry",i="http://www.w3.org/2001/XMLSchema-instance";
        var patterns=document.Root.Element(document.Root.Name.Namespace+"Patterns");
        int converted=0;
        foreach(var font in patterns.Descendants(p+"Entity").Where(node=>((string)node.Attribute(i+"type")??"").Split(':').Last()=="Font")) {
            var metrics=font.Element(e+"Font");
            var size=metrics==null?null:metrics.Element("Size");
            var scale=font.Element(e+"ScaleFactor");
            var x=scale==null?null:scale.Element(g+"X");var y=scale==null?null:scale.Element(g+"Y");
            if(size==null||x==null||y==null||Math.Abs((double)y-1)>FontCacheUnitScaleTolerance)continue;
            var outlines=font.Element(e+"Entities");
            double localWidth,localHeight,worldWidth,worldHeight;
            FontOutlineSpan(outlines,g,out localWidth,out localHeight);
            FontOutlineSpan(font.Element(e+"_bounds"),g,out worldWidth,out worldHeight);
            double ratio=Math.Sqrt((localWidth*localWidth+localHeight*localHeight)/(worldWidth*worldWidth+worldHeight*worldHeight));
            // The saved world bounds are in inches in both versions. The
            // absolute primitives can still contain caches from before a move.
            if(!(ratio>=FontPointsPerInch/FontCacheSpanRatioTolerance&&ratio<=FontPointsPerInch*FontCacheSpanRatioTolerance))continue;
            double oldY=(double)y,aspect=(double)x/oldY;
            double legacyY=(double)size*oldY/(LegacyFontStoragePoints*FontPointsPerInch);
            if(!(legacyY>0)||Double.IsInfinity(legacyY)||!(aspect>0)||Double.IsInfinity(aspect))continue;
            size.SetValue(LegacyFontStoragePoints);x.SetValue(aspect*legacyY);y.SetValue(legacyY);
            foreach(var coordinate in outlines.Descendants().Where(value=>value.Name==g+"X"||value.Name==g+"Y"))
                coordinate.SetValue((double)coordinate/FontPointsPerInch);
            var height=font.Element(e+"Height");
            if(height!=null&&!((double)height>0)&&localHeight>0)height.SetValue(localHeight/FontPointsPerInch);
            converted++;
        }
        return converted;
    }
    static double[] MergeBounds(IEnumerable<Pattern> patterns)
    {
        var boxes=patterns.SelectMany(pattern=>WorkspaceEntities(pattern).Select(entity=>new {Box=entity.GetBounds(),Origin=pattern.Location})).ToArray();
        if(boxes.Length==0)throw new InvalidDataException("Cannot merge a project without pattern geometry.");
        var bounds=new[]{boxes.Min(item=>item.Box.Min.X+item.Origin.X),boxes.Min(item=>item.Box.Min.Y+item.Origin.Y),
            boxes.Max(item=>item.Box.Max.X+item.Origin.X),boxes.Max(item=>item.Box.Max.Y+item.Origin.Y)};
        if(bounds.Any(value=>Double.IsNaN(value)||Double.IsInfinity(value)))throw new InvalidDataException("The project has invalid workspace bounds.");
        return bounds;
    }
    static void CheckMergeReferences(XElement root)
    {
        XNamespace z="http://schemas.microsoft.com/2003/10/Serialization/",a="http://autometrix.com/xml",n="http://autometrix.com/xml/nesting";
        var ids=root.DescendantsAndSelf().Attributes(z+"Id").Select(attribute=>attribute.Value).ToArray();
        var unique=new HashSet<string>(ids,StringComparer.Ordinal);
        if(unique.Count!=ids.Length||root.DescendantsAndSelf().Attributes(z+"Ref").Any(attribute=>!unique.Contains(attribute.Value)))
            throw new InvalidDataException("The merged project has invalid object references.");
        var materialIds=root.Element(a+"Materials").Element(n+"Templates").Elements().Select(item=>(string)item.Element(n+"MaterialID")).ToArray();
        if(materialIds.Any(String.IsNullOrWhiteSpace)||materialIds.Distinct(StringComparer.Ordinal).Count()!=materialIds.Length)
            throw new InvalidDataException("The merged project has conflicting material identifiers.");
    }
    static void AppendMergeCollection(XElement target,XElement incoming,string name)
    {
        XNamespace a="http://autometrix.com/xml",z="http://schemas.microsoft.com/2003/10/Serialization/",i="http://www.w3.org/2001/XMLSchema-instance";
        var source=incoming.Element(a+name);if(source==null||!source.Elements().Any())return;
        var destination=target.Element(a+name);
        if(destination==null){destination=new XElement(a+name);target.Add(destination);}
        destination.SetAttributeValue(i+"nil",null);
        foreach(var item in source.Elements()) {
            var copy=new XElement(item);
            foreach(var attribute in incoming.Attributes().Where(attribute=>attribute.IsNamespaceDeclaration))
                if(copy.Attribute(attribute.Name)==null)copy.Add(new XAttribute(attribute));
            destination.Add(copy);
        }
        if(destination.Attribute(z+"Size")!=null)destination.SetAttributeValue(z+"Size",destination.Elements().Count());
    }
    static bool SameMaterialMeasure(double left,double right)
    {
        return Math.Abs(left-right)<=MaterialMatchToleranceInches+MinimumGeometryDistance;
    }
    // Compare resolved recipes, not project-local IDs or XML namespace prefixes.
    static XElement MergeMaterialValue(XElement element,IDictionary<string,XElement> definitions,HashSet<string> visiting)
    {
        XNamespace z="http://schemas.microsoft.com/2003/10/Serialization/",i="http://www.w3.org/2001/XMLSchema-instance";
        string reference=(string)element.Attribute(z+"Ref");var source=reference==null?element:definitions[reference];
        string id=(string)source.Attribute(z+"Id");
        if(id!=null&&!visiting.Add(id))throw new InvalidDataException("A material contains circular object references.");
        var value=new XElement(element.Name);
        foreach(var attribute in source.Attributes().Where(attribute=>!attribute.IsNamespaceDeclaration&&attribute.Name.Namespace!=z).OrderBy(attribute=>attribute.Name.ToString(),StringComparer.Ordinal)) {
            string text=attribute.Value;
            if(attribute.Name==i+"type") {
                int colon=text.IndexOf(':');var ns=colon<0?source.GetDefaultNamespace():source.GetNamespaceOfPrefix(text.Substring(0,colon));
                text=XName.Get(colon<0?text:text.Substring(colon+1),ns==null?"":ns.NamespaceName).ToString();
            }
            value.SetAttributeValue(attribute.Name,text);
        }
        foreach(var child in source.Elements().Where(child=>child.Name.LocalName!="MaterialID"))value.Add(MergeMaterialValue(child,definitions,visiting));
        if(!source.HasElements) {
            double number;string text=source.Value;
            if(new[]{"Value","Alpha","Hue","Lightness","Saturation","Cost","MaximumPower","MinimumPower"}.Contains(source.Name.LocalName)&&
                Double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out number))text=number.ToString("R",CultureInfo.InvariantCulture);
            value.Value=text;
        }
        if(id!=null)visiting.Remove(id);return value;
    }
    static bool TryReuseMergeMaterial(XElement existing,XElement incoming,IDictionary<string,XElement> oldDefinitions,
        IDictionary<string,XElement> newDefinitions,Func<double,double,bool> fits,out Dictionary<string,string> redirects,out double? reusedWidth)
    {
        XNamespace z="http://schemas.microsoft.com/2003/10/Serialization/",n="http://autometrix.com/xml/nesting",a="http://autometrix.com/xml",i="http://www.w3.org/2001/XMLSchema-instance";
        redirects=new Dictionary<string,string>(StringComparer.Ordinal);
        reusedWidth=null;
        var original=MergeMaterialValue(existing,oldDefinitions,new HashSet<string>(StringComparer.Ordinal));
        var addition=MergeMaterialValue(incoming,newDefinitions,new HashSet<string>(StringComparer.Ordinal));
        var oldGap=original.Elements(n+"CopySpacing").Elements(a+"Value").FirstOrDefault();
        var newGap=addition.Elements(n+"CopySpacing").Elements(a+"Value").FirstOrDefault();
        if(oldGap!=null&&newGap!=null&&SameMaterialMeasure((double)oldGap,(double)newGap))
            newGap.Value=oldGap.Value;
        if(!XNode.DeepEquals(original,addition)) {
            var oldPattern=original.Element(n+"MaterialPattern");var newPattern=addition.Element(n+"MaterialPattern");
            if(oldPattern==null||newPattern==null||
                (string)oldPattern.Attribute(i+"type")!=(n+"SolidMaterialPattern").ToString()||
                (string)newPattern.Attribute(i+"type")!=(n+"SolidMaterialPattern").ToString())return false;
            var oldWidth=oldPattern.Element(n+"Width");var newWidth=newPattern.Element(n+"Width");
            var edgeSpacing=original.Element(n+"EdgeSpacing");
            if(oldWidth==null||newWidth==null||edgeSpacing==null)return false;
            var oldValue=oldWidth.Element(a+"Value");var newValue=newWidth.Element(a+"Value");
            var edgeValue=edgeSpacing.Element(a+"Value");
            if(oldValue==null||newValue==null||edgeValue==null)return false;
            double width=(double)oldValue,edge=(double)edgeValue;
            if(!(width>0)||!(edge>=0)||Double.IsInfinity(width)||Double.IsInfinity(edge))return false;
            // Only these comparison copies are normalized. Never shrink a real roll past its placed parts.
            oldValue.Value=newValue.Value;
            if(!XNode.DeepEquals(original,addition))return false;
            double incomingWidth=(double)newValue;
            if(!SameMaterialMeasure(width,incomingWidth)||width+MergeMaterialFitToleranceInches<incomingWidth) {
                if(fits==null||!fits(width,edge))return false;
                reusedWidth=width;
            }
        }
        var pending=new Stack<KeyValuePair<XElement,XElement>>();pending.Push(new KeyValuePair<XElement,XElement>(existing,incoming));
        while(pending.Count>0) {
            var pair=pending.Pop();var oldValue=pair.Key;var newValue=pair.Value;
            if(oldValue.Attribute(z+"Ref")!=null)oldValue=oldDefinitions[(string)oldValue.Attribute(z+"Ref")];
            if(newValue.Attribute(z+"Ref")!=null)newValue=newDefinitions[(string)newValue.Attribute(z+"Ref")];
            string oldId=(string)oldValue.Attribute(z+"Id"),newId=(string)newValue.Attribute(z+"Id");
            if(newId!=null) {
                if(oldId==null)return false;
                if(!redirects.ContainsKey(newId))redirects.Add(newId,oldId);
            }
            var oldChildren=oldValue.Elements().Where(child=>child.Name.LocalName!="MaterialID").ToArray();
            var newChildren=newValue.Elements().Where(child=>child.Name.LocalName!="MaterialID").ToArray();
            for(int index=0;index<oldChildren.Length;index++)pending.Push(new KeyValuePair<XElement,XElement>(oldChildren[index],newChildren[index]));
        }
        return true;
    }
    static bool MergeCopiesFit(XElement project,XElement template,IDictionary<string,XElement> definitions,
        IDictionary<string,Pattern> patterns,double width,double edge)
    {
        XNamespace a="http://autometrix.com/xml",n="http://autometrix.com/xml/nesting",z="http://schemas.microsoft.com/2003/10/Serialization/";
        Func<XElement,XElement> resolve=node=>node==null||node.Attribute(z+"Ref")==null?node:definitions[(string)node.Attribute(z+"Ref")];
        double lower=edge-MergeMaterialFitToleranceInches,upper=width-edge+MergeMaterialFitToleranceInches;
        Func<RectangularBounds,bool> inside=box=>box.Min.Y>=lower&&box.Max.Y<=upper;
        try {
            foreach(var nest in project.Element(a+"Nests").Elements()) {
                var material=resolve(nest.Element(n+"Material"));
                if(material==null||!Object.ReferenceEquals(resolve(material.Element(n+"MaterialTemplate")),template))continue;
                foreach(var node in nest.Element(n+"Copies").Elements()) {
                    var copy=resolve(node);var source=resolve(copy.Element(n+"Source"));Pattern pattern;
                    if(source==null||source.Attribute(z+"Id")==null||!patterns.TryGetValue((string)source.Attribute(z+"Id"),out pattern))return false;
                    var placed=ReadMergedCopy(copy,pattern);
                    if(!inside(placed.GetBounds()))return false;
                    if(pattern.Entities.OfType<ContinuousEntity>().Any(entity=>entity.HasSeam||entity.DynamicEntities.OfType<NativeNotch>().Any())) {
                        foreach(var entity in ExpandNativeEffects(pattern.Entities)) {
                            var transformed=entity.Clone();
                            if(!transformed.Transform(placed.CopyTransform)||!inside(transformed.GetBounds()))return false;
                        }
                    }
                }
            }
        }
        catch(Exception error) {
            Console.WriteLine("Could not verify merged material width: "+error.Message);
            return false;
        }
        return true;
    }
    static Dictionary<Guid,bool> ReadTablePlotAttribute(XElement root,string name)
    {
        var values=new Dictionary<Guid,bool>();
        string attribute=(string)root.Attribute(name);
        if(String.IsNullOrWhiteSpace(attribute))return values;
        foreach(string entry in attribute.Split((char[])null,StringSplitOptions.RemoveEmptyEntries)) {
            int separator=entry.IndexOf('=');Guid id;
            if(separator!=36||!Guid.TryParseExact(entry.Substring(0,separator),"D",out id)||id==Guid.Empty||values.ContainsKey(id))
                throw new InvalidDataException("Invalid table ID in PatternSmith plot option '"+name+"'.");
            values.Add(id,XmlConvert.ToBoolean(entry.Substring(separator+1)));
        }
        return values;
    }
    static void WriteTablePlotAttribute(XElement root,string name,Dictionary<Guid,bool> values)
    {
        root.SetAttributeValue(name,values.Count==0?null:String.Join(" ",values.OrderBy(pair=>pair.Key)
            .Select(pair=>pair.Key.ToString("D")+"="+XmlConvert.ToString(pair.Value))));
    }
    static void MergeTablePlotOptions(XElement destination,XElement incoming,Dictionary<Guid,Guid> remapped)
    {
        foreach(string key in PlotContract.Keys) {
            string name=PlotContract.TableAttribute(key);
            var added=ReadTablePlotAttribute(incoming,name);
            if(added.Count==0)continue;
            var values=ReadTablePlotAttribute(destination,name);
            foreach(var pair in added) {
                Guid mapped;values[remapped.TryGetValue(pair.Key,out mapped)?mapped:pair.Key]=pair.Value;
            }
            WriteTablePlotAttribute(destination,name,values);
        }
    }
    static int MergeProjects(XElement request,string output)
    {
        string existing=Path.GetFullPath(S(request,"existing","")),incomingPath=Path.GetFullPath(S(request,"incoming",""));
        double gap=D(request,"gap",DefaultMergeWorkspaceGap);if(gap<0)throw new ArgumentException("Merge spacing must be nonnegative inches.");
        XNamespace a="http://autometrix.com/xml",n="http://autometrix.com/xml/nesting",g="http://autometrix.com/xml/geometry",z="http://schemas.microsoft.com/2003/10/Serialization/",p="http://autometrix.com/xml/plotting";
        using(var oldFile=File.Open(existing,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))using(var oldZip=new ZipArchive(oldFile,ZipArchiveMode.Read))
        using(var newFile=File.OpenRead(incomingPath))using(var newZip=new ZipArchive(newFile,ZipArchiveMode.Read)) {
            ProgressClock.Restart();progressIntervalMilliseconds=DefaultProgressIntervalMilliseconds;
            Progress(5,"Reading existing and new project layouts");
            var merged=ReadMergeProject(oldZip);var added=ReadMergeProject(newZip);
            CheckMergeReferences(merged.Root);CheckMergeReferences(added.Root);
            var usageSettings=request.Element("WorkspaceMaterialUsage");
            if(usageSettings!=null&&B(usageSettings,"legacyTableFontSizing",DefaultLegacyTableFontSizing)) {
                int legacyFonts=StorePatternSmith10FontSizes(merged)+StorePatternSmith10FontSizes(added);
                if(legacyFonts>0)Console.WriteLine("PS10 FONT CACHES CONVERTED|"+legacyFonts.ToString(CultureInfo.InvariantCulture));
            }
            var existingPatterns=MergePatterns(merged.Root);var incomingPatterns=MergePatterns(added.Root);
            var headers=new List<Pattern>();
            var headerSources=new List<Guid?>();
            int existingHeaderCount=0;
            if(usageSettings!=null) {
                Dictionary<Guid,Guid?> existingHeaders,incomingHeaders;
                var existingInfo=RemoveWorkspaceInformation(merged.Root,out existingHeaders);
                var incomingInfo=RemoveWorkspaceInformation(added.Root,out incomingHeaders);
                foreach(var pattern in existingPatterns.Where(pattern=>existingHeaders.ContainsKey(pattern.PersistentId))) {
                    headers.Add(pattern);headerSources.Add(existingHeaders[pattern.PersistentId]);
                }
                existingHeaderCount=headers.Count;
                foreach(var pattern in incomingPatterns.Where(pattern=>incomingHeaders.ContainsKey(pattern.PersistentId))) {
                    headers.Add(pattern);headerSources.Add(incomingHeaders[pattern.PersistentId]);
                }
                existingPatterns=existingPatterns.Where(pattern=>!existingInfo.Contains(pattern.PersistentId)).ToArray();
                incomingPatterns=incomingPatterns.Where(pattern=>!incomingInfo.Contains(pattern.PersistentId)).ToArray();
            }
            var oldBounds=existingPatterns.Length==0?null:MergeBounds(existingPatterns);
            var newBounds=incomingPatterns.Length==0?null:MergeBounds(incomingPatterns);
            double dx=oldBounds==null||newBounds==null?0:oldBounds[2]+gap-newBounds[0],dy=oldBounds==null||newBounds==null?0:oldBounds[3]-newBounds[3];
            foreach(var pattern in added.Root.Element(a+"Patterns").Elements()) {
                var location=pattern.Element(a+"Location");if(location==null)throw new InvalidDataException("An incoming pattern has no workspace location.");
                location.Element(g+"X").Value=(Double.Parse(location.Element(g+"X").Value,CultureInfo.InvariantCulture)+dx).ToString("R",CultureInfo.InvariantCulture);
                location.Element(g+"Y").Value=(Double.Parse(location.Element(g+"Y").Value,CultureInfo.InvariantCulture)+dy).ToString("R",CultureInfo.InvariantCulture);
            }
            Progress(25,"Resolving project object and material identities");
            string prefix="merge_"+Guid.NewGuid().ToString("N")+"_";
            var objectIds=added.Root.DescendantsAndSelf().Attributes(z+"Id").ToDictionary(attribute=>attribute.Value,attribute=>prefix+attribute.Value,StringComparer.Ordinal);
            foreach(var attribute in added.Root.DescendantsAndSelf().Attributes().Where(attribute=>attribute.Name==z+"Id"||attribute.Name==z+"Ref"))attribute.Value=objectIds[attribute.Value];
            Func<XElement,bool> identityField=element=>!element.HasElements&&element.Name.LocalName!="MaterialID"&&element.Name.LocalName!="MaterialId"&&
                (element.Name.LocalName.EndsWith("id",StringComparison.OrdinalIgnoreCase)||element.Name.LocalName=="Group");
            var oldGuids=new HashSet<Guid>(merged.Root.Descendants().Where(identityField).Select(element=>{Guid value;return Guid.TryParse(element.Value,out value)?value:Guid.Empty;}));
            var guidMap=new Dictionary<Guid,Guid>();
            foreach(var element in added.Root.Descendants().Where(identityField)) {
                Guid value;if(!Guid.TryParse(element.Value,out value)||value==Guid.Empty||!oldGuids.Contains(value))continue;
                Guid next;if(!guidMap.TryGetValue(value,out next)){next=Guid.NewGuid();guidMap.Add(value,next);}element.Value=next.ToString();
            }
            MergeTablePlotOptions(merged.Root,added.Root,guidMap);
            var oldTemplates=merged.Root.Element(a+"Materials").Element(n+"Templates");
            var newTemplates=added.Root.Element(a+"Materials").Element(n+"Templates");
            var oldDefinitions=merged.Root.DescendantsAndSelf().Where(element=>element.Attribute(z+"Id")!=null).ToDictionary(element=>(string)element.Attribute(z+"Id"),StringComparer.Ordinal);
            var newDefinitions=added.Root.DescendantsAndSelf().Where(element=>element.Attribute(z+"Id")!=null).ToDictionary(element=>(string)element.Attribute(z+"Id"),StringComparer.Ordinal);
            var materialReferences=new Dictionary<string,string>(StringComparer.Ordinal);
            var patternsById=added.Root.Element(a+"Patterns").Elements().Zip(incomingPatterns,(node,pattern)=>new {Id=(string)node.Attribute(z+"Id"),Pattern=pattern})
                .Where(item=>item.Id!=null).ToDictionary(item=>item.Id,item=>item.Pattern,StringComparer.Ordinal);
            var used=new HashSet<string>(oldTemplates.Elements().Select(item=>(string)item.Element(n+"MaterialID")),StringComparer.Ordinal);
            var reserved=new HashSet<string>(used.Concat(newTemplates.Elements().Select(item=>(string)item.Element(n+"MaterialID"))),StringComparer.Ordinal);
            var materialIds=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var template in newTemplates.Elements().ToArray()) {
                string id=(string)template.Element(n+"MaterialID"),next=id;
                XElement reused=null;
                foreach(bool allowWidthChange in new[]{false,true}) {
                    Func<double,double,bool> fits=allowWidthChange?(width,edge)=>MergeCopiesFit(added.Root,template,newDefinitions,patternsById,width,edge):(Func<double,double,bool>)null;
                    foreach(var candidate in oldTemplates.Elements()) {
                        Dictionary<string,string> redirects;double? reusedWidth;
                        if(!TryReuseMergeMaterial(candidate,template,oldDefinitions,newDefinitions,fits,out redirects,out reusedWidth))continue;
                        reused=candidate;foreach(var pair in redirects)materialReferences[pair.Key]=pair.Value;
                        if(reusedWidth.HasValue)Console.WriteLine("REUSED MATERIAL|"+(string)reused.Element(n+"Name")+"|"+reusedWidth.Value.ToString("G",CultureInfo.InvariantCulture));
                        break;
                    }
                    if(reused!=null)break;
                }
                if(reused!=null) {
                    materialIds.Add(id,(string)reused.Element(n+"MaterialID"));template.Remove();continue;
                }
                if(used.Contains(next)) {
                    bool custom=System.Text.RegularExpressions.Regex.IsMatch(id,@"^c[1-9][0-9]*$");int index=custom?1:2;
                    do{next=custom?"c"+index:id+"-"+index;index++;}while(reserved.Contains(next)||used.Contains(next));
                }
                used.Add(next);materialIds.Add(id,next);
            }
            foreach(var element in added.Root.Descendants().Where(element=>!element.HasElements&&(element.Name.LocalName=="MaterialID"||element.Name.LocalName=="MaterialId"))) {
                string value;if(materialIds.TryGetValue(element.Value,out value))element.Value=value;
            }
            foreach(var reference in added.Root.DescendantsAndSelf().Attributes(z+"Ref")) {
                string value;if(materialReferences.TryGetValue(reference.Value,out value))reference.Value=value;
            }
            foreach(string name in new[]{"Patterns","PatternGroups","ToolReferences","Nests"})AppendMergeCollection(merged.Root,added.Root,name);
            foreach(string name in new[]{"Templates","Instances"}) {
                var target=merged.Root.Element(a+"Materials").Element(n+name);var source=added.Root.Element(a+"Materials").Element(n+name);
                foreach(var item in source.Elements()) {
                    var copy=new XElement(item);foreach(var attribute in added.Root.Attributes().Where(attribute=>attribute.IsNamespaceDeclaration))if(copy.Attribute(attribute.Name)==null)copy.Add(new XAttribute(attribute));target.Add(copy);
                }
                if(target.Attribute(z+"Size")!=null)target.SetAttributeValue(z+"Size",target.Elements().Count());
            }
            foreach(string name in new[]{"CurrentMaterialTemplate","CurrentNest"}) {
                var current=merged.Root.Element(a+name);
                if((current==null||(string)current.Attribute(XName.Get("nil","http://www.w3.org/2001/XMLSchema-instance"))=="true")&&added.Root.Element(a+name)!=null) {
                    var copy=new XElement(added.Root.Element(a+name));if(current==null)merged.Root.Add(copy);else current.ReplaceWith(copy);
                }
            }
            CheckMergeReferences(merged.Root);
            Progress(55,"Rendering the complete combined workspace preview");
            var patterns=MergePatterns(merged.Root);ToolMap.Clear();ReadPreviewTools(request);
            var definitions=merged.Root.DescendantsAndSelf().Where(element=>element.Attribute(z+"Id")!=null).ToDictionary(element=>(string)element.Attribute(z+"Id"),StringComparer.Ordinal);
            Func<XElement,XElement> resolve=element=>element==null||element.Attribute(z+"Ref")==null?element:definitions[(string)element.Attribute(z+"Ref")];
            if(usageSettings!=null) {
                var tables=ReadMergedWorkspaceNests(merged.Root,resolve,patterns).ToArray();
                var summary=BuildWorkspaceMaterialUsage(usageSettings,tables.Select(table=>
                    MaterialUsageForTable(table.Material,table.Copies,D(usageSettings,"tableAllowance",0))),new Layer(MaterialUsagePatternName));
                var mappedSources=headerSources.Select((id,index)=>{
                    Guid mapped;
                    return id.HasValue&&index>=existingHeaderCount&&guidMap.TryGetValue(id.Value,out mapped)?mapped:id;
                }).ToArray();
                var normalized=NormalizeWorkspaceHeaders(headers.ToArray(),new Layer(TableInformationLayer),B(usageSettings,"sharedStrokeText",DefaultSharedStrokeText),
                    WorkspaceSectionCounts(usageSettings,mappedSources,tables),CompactTableFractionFont(usageSettings));
                var headerNests=new Dictionary<Guid,Guid>();
                for(int index=0;index<normalized.Length;index++)if(mappedSources[index].HasValue)
                    headerNests.Add(normalized[index].PersistentId,mappedSources[index].Value);
                var information=ArrangeWorkspaceInformation(patterns,WorkspaceTablePreviews(usageSettings,normalized,headerNests,tables,
                    ReadWorkspacePartLabels(merged.Root)),summary,
                    D(usageSettings,"gap",DefaultWorkspaceGap),D(usageSettings,"headerGap",DefaultWorkspaceHeaderGap));
                if(information.Length>0) {
                    AppendWorkspaceInformation(merged.Root,usageSettings,information,summary,headerNests);
                    foreach(var attribute in merged.Root.Descendants().Attributes(z+"Id").Where(id=>!definitions.ContainsKey(id.Value)))
                        definitions.Add(attribute.Value,attribute.Parent);
                    patterns=patterns.Concat(information).ToArray();
                    CheckMergeReferences(merged.Root);
                }
            }
            var tools=new Dictionary<Guid,ToolReference>();
            foreach(var item in merged.Root.Element(a+"ToolReferences").Elements()) {
                var key=resolve(item.Element(p+"Key"));var value=resolve(item.Element(p+"Value"));
                tools[Guid.Parse((string)key.Element(a+"Id"))]=new ToolReference((ProcessType)Enum.Parse(typeof(ProcessType),(string)value.Element(p+"ProcessType")),Int32.Parse((string)value.Element(p+"Index"),CultureInfo.InvariantCulture));
            }
            foreach(var layer in patterns.SelectMany(pattern=>pattern.Entities).Select(entity=>entity.Layer).Distinct()) {
                ToolReference tool;if(!tools.TryGetValue(layer.Id,out tool))throw new InvalidDataException("The existing project has a pattern layer without a tool mapping.");ToolMap[layer]=tool;
            }
            var effects=patterns.SelectMany(pattern=>pattern.Entities).OfType<ContinuousEntity>();
            foreach(var layer in effects.SelectMany(entity=>entity.DynamicEntities.OfType<NativeNotch>().Select(effect=>effect.Layer)
                .Concat(entity.HasSeam?new[]{entity.Seam.Layer}:new Layer[0])).Distinct()) {
                ToolReference tool;if(tools.TryGetValue(layer.Id,out tool))ToolMap[layer]=tool;
            }
            var preview=MakePreview(patterns,ReadMergedPreviewAppearance(merged.Root,resolve));
            Progress(80,"Writing merged patterns, nests and preview");
            using(var stream=new FileStream(output,FileMode.CreateNew))using(var archive=new ZipArchive(stream,ZipArchiveMode.Create)) {
                foreach(var entry in oldZip.Entries.Where(entry=>entry.FullName!=PlotContract.ProjectEntry&&entry.FullName!="preview.png"&&entry.FullName!=PlotContract.ObsoleteEntry))
                    using(var source=entry.Open())using(var target=archive.CreateEntry(entry.FullName,CompressionLevel.Optimal).Open())source.CopyTo(target);
                using(var target=archive.CreateEntry("project.xml",CompressionLevel.Optimal).Open())merged.Save(target);
                using(var target=archive.CreateEntry("preview.png",CompressionLevel.Optimal).Open()) {
                    var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(preview));
                    using(var bitmap=new MemoryStream()){encoder.Save(bitmap);bitmap.Position=0;bitmap.CopyTo(target);}
                }
            }
            Console.WriteLine("MERGED patterns="+patterns.Length+" nests="+merged.Root.Element(a+"Nests").Elements().Count()+" workspaceDx="+dx.ToString("R",CultureInfo.InvariantCulture)+" workspaceDy="+dy.ToString("R",CultureInfo.InvariantCulture));
            Progress(100,"Merged export ready");return 0;
        }
    }
    static T ReadEffectChoice<T>(XElement node,string field) where T:struct
    {
        T choice;
        if(!Enum.TryParse(S(node,field,""),out choice)||!Enum.IsDefined(typeof(T),choice))
            throw new InvalidDataException("Invalid PatternSmith "+node.Name.LocalName+" "+field+".");
        return choice;
    }
    static Entity ReadEffectSource(XElement source,Seam seam)
    {
        var layer=new Layer("Source");
        switch(source.Name.LocalName) {
            case "Line":
                return new LineEntity(layer,NoLayers,P(source.Element("A")),P(source.Element("B")),seam,NoDynamic);
            case "Polyline":
                var points=Points(source.Element("Points"));
                if(B(source,"Closed",false)&&points[0]!=points[points.Count-1])points.Add(points[0]);
                return new PolyEntity(layer,NoLayers,points,seam,NoDynamic);
            case "Circle":
                return new Circle2d(P(source.Element("Center")),D(source,"Radius",0),ReadEffectChoice<CircularDirection>(source,"Direction"))
                    .GetEntity(layer,NoLayers,seam,NoDynamic);
            case "Arc":
                return new Arc2d(P(source.Element("Center")),D(source,"Radius",0),D(source,"StartAngle",0),D(source,"SweepAngle",0))
                    .GetEntity(layer,NoLayers,seam,NoDynamic);
            case "Bezier":
            case "BezierGroup":
                return new BezierGroup2d(Points(source.Element("Points"))).GetEntity(layer,NoLayers,seam,NoDynamic);
            case "Spline":
                return new Spline2d(Points(source.Element("Points")),B(source,"Closed",false)).GetEntity(layer,NoLayers,seam,NoDynamic);
            case "Ellipse":
                return new Ellipse2d(P(source.Element("Center")),D(source,"A",0),D(source,"B",0),D(source,"Rotation",0),
                    ReadEffectChoice<CircularDirection>(source,"Direction")).GetEntity(layer,NoLayers,seam,NoDynamic);
            case "Rectangle":
                return new RectangleEntity(layer,NoLayers,seam,NoDynamic,P(source.Element("A")),new PositiveDouble(D(source,"Width",0)),
                    new PositiveDouble(D(source,"Height",0)),D(source,"Rotation",0),ReadEffectChoice<CircularDirection>(source,"Direction"));
            default:throw new InvalidDataException("Unsupported PatternSmith effect source "+source.Name.LocalName+".");
        }
    }
    static XElement EffectPoint(string name,Point2d point)
    {
        return new XElement(name,new XElement("X",point.X),new XElement("Y",point.Y));
    }
    static XElement WriteEffectPrimitive(Entity entity,string layer)
    {
        XElement primitive;
        var line=entity as LineEntity;var point=entity as PointEntity;var poly=entity as PolyEntity;
        var arc=entity as ArcEntity;var circle=entity as CircleEntity;var bezier=entity as BezierGroupEntity;
        var rect=entity as RectangleEntity;var single=entity as BezierEntity;var spline=entity as SplineEntity;
        if(rect!=null)poly=rect.AsPoly;
        if(line!=null)primitive=new XElement("Line",EffectPoint("A",line.A),EffectPoint("B",line.B));
        else if(point!=null)primitive=new XElement("Point",EffectPoint("Center",point.Center));
        else if(poly!=null)primitive=new XElement("Polyline",new XElement("IsClosed",poly.IsClosed),
            new XElement("Points",poly.Points.Select(p=>EffectPoint("P",p))));
        else if(circle!=null)primitive=new XElement("Circle",EffectPoint("Center",circle.Center),
            new XElement("Radius",circle.Radius),new XElement("Direction",circle.Direction));
        else if(arc!=null)primitive=new XElement("Arc",EffectPoint("Center",arc.Center),
            new XElement("Radius",arc.Radius),new XElement("StartAngle",arc.StartAngle),new XElement("SweepAngle",arc.SweepAngle));
        else if(bezier!=null)primitive=new XElement("BezierGroup",new XElement("ControlPoints",bezier.ControlPoints.Select(p=>EffectPoint("P",p))));
        else if(single!=null)primitive=new XElement("Bezier",new XElement("ControlPoints",single.ControlPoints.Select(p=>EffectPoint("P",p))));
        else if(spline!=null)primitive=new XElement("BezierGroup",new XElement("ControlPoints",spline.Geometry.BezierControlPoints.Select(p=>EffectPoint("P",p))));
        else throw new InvalidDataException("Unsupported native effect primitive "+entity.GetType().Name+".");
        primitive.SetAttributeValue("layer",layer);
        return primitive;
    }
    static NativeNotch ReadImportNotch(XElement effect,ContinuousEntity source,NativeNotchExecution execution,Layer layer=null)
    {
        var position=new Autometrix.Core.Entities.Notches.Position(D(effect,"Distance",0),
            ReadEffectChoice<Autometrix.Core.Entities.Notches.Placement>(effect,"Placement"),
            ReadEffectChoice<Autometrix.Core.Entities.Notches.DistanceUnits>(effect,"DistanceUnits"),
            ReadEffectChoice<Autometrix.Core.Entities.Notches.Side>(effect,"Side"),source.GetArcLength());
        return new NativeNotch(layer??new Layer(S(effect,"layer","")),ReadEffectChoice<NativeNotchStyle>(effect,"Style"),
            new PositiveDouble(D(effect,"Depth",0)),new NonnegativeDouble(D(effect,"Width",0)),position,execution);
    }
    static NativeNotchExecution ImportNotchExecution(XElement effect)
    {
        return effect.Attribute("ExecutionStyle")==null
            ? DefaultNotchExecutionStyle
            : ReadEffectChoice<NativeNotchExecution>(effect,"ExecutionStyle");
    }
    static ContinuousEntity ReadImportEffectSource(XElement recipe,out ContinuousEntity original,out Dictionary<XElement,NativeNotch> inline)
    {
        var allowance=recipe.Element("Seam");
        var seam=allowance==null?null:new Seam(new Layer(S(allowance,"layer","")),D(allowance,"Width",0),
            ReadEffectChoice<SeamStyle>(allowance,"StartStyle"),ReadEffectChoice<SeamStyle>(allowance,"EndStyle"));
        var source=ReadEffectSource(recipe.Elements().First(),seam) as ContinuousEntity;
        if(source==null||!source.IsValid())throw new InvalidDataException("Invalid PatternSmith curve for a seam, notch, or anchor.");
        original=source;
        inline=new Dictionary<XElement,NativeNotch>();
        foreach(var effect in recipe.Elements("Notch")) {
            if(ImportNotchExecution(effect)!=NativeNotchExecution.Inline)continue;
            var notch=ReadImportNotch(effect,source,NativeNotchExecution.Inline);
            if(notch.Style!=NativeNotchStyle.V&&notch.Style!=NativeNotchStyle.Castle)
                throw new InvalidDataException("An inline notch requires a V or Castle profile.");
            inline.Add(effect,notch);
        }
        return inline.Count==0?source:source.With(dynamicEntities:new ReadOnlyCollection<DynamicEntity>(inline.Values.Cast<DynamicEntity>().ToList()));
    }
    static XElement[] WriteImportNotchPrimitives(Entity[] pieces,string layer,
        Autometrix.Core.Entities.Notches.Style style)
    {
        if((style==Autometrix.Core.Entities.Notches.Style.V||style==Autometrix.Core.Entities.Notches.Style.Castle)&&pieces.Length>1) {
            var lines=pieces.OfType<LineEntity>().ToList();
            if(lines.Count==pieces.Length) {
                var points=new LinkedList<Point2d>(new[]{lines[0].A,lines[0].B});
                lines.RemoveAt(0);
                while(lines.Count>0) {
                    int index=lines.FindIndex(candidate=>candidate.A.DistanceTo(points.First.Value)<=MinimumGeometryDistance||
                        candidate.B.DistanceTo(points.First.Value)<=MinimumGeometryDistance||
                        candidate.A.DistanceTo(points.Last.Value)<=MinimumGeometryDistance||
                        candidate.B.DistanceTo(points.Last.Value)<=MinimumGeometryDistance);
                    if(index<0)break;
                    var line=lines[index];lines.RemoveAt(index);
                    if(line.A.DistanceTo(points.First.Value)<=MinimumGeometryDistance)points.AddFirst(line.B);
                    else if(line.B.DistanceTo(points.First.Value)<=MinimumGeometryDistance)points.AddFirst(line.A);
                    else if(line.A.DistanceTo(points.Last.Value)<=MinimumGeometryDistance)points.AddLast(line.B);
                    else points.AddLast(line.A);
                }
                if(lines.Count==0)return new[]{new XElement("Polyline",new XAttribute("layer",layer),
                    new XElement("IsClosed",false),new XElement("Points",points.Select(point=>EffectPoint("P",point))))};
            }
        }
        return pieces.Select(primitive=>WriteEffectPrimitive(primitive,layer)).ToArray();
    }
    static ContinuousEntity[] ReadImportAllowance(ContinuousEntity source,Autometrix.Core.Entities.Cycles.EntityGroupResult chain,bool splice)
    {
        var options=new PerimeterPathOptions();
        if(!source.IsClosed)return chain!=null?chain.SeamAsEntities(source).ContinuousEntities.ToArray():
            Autometrix.Core.Entities.Extensions.CollectionExtensions.GetSeamEntities(source,null,null,options).ToArray();
        var offset=source.GetSeamEntity();
        return !splice||offset==null?new[]{offset}:
            offset.GetSplicedDynamics(ContinuousEntity.GetInlineDynamicPrimitiveConstructors(source,offset,options)).ToArray();
    }

    static IEnumerable<XElement> ResolveImportEffects(XElement recipe,ContinuousEntity source,
        Autometrix.Core.Entities.Cycles.EntityGroupResult chain,Dictionary<XElement,NativeNotch> inline,
        ContinuousEntity original,Autometrix.Core.Entities.Cycles.EntityGroupResult originalChain)
    {
        var allowance=recipe.Element("Seam");
        ContinuousEntity sewCurve=null;
        var inlinePieces=new Dictionary<Guid,List<Entity>>();
        if(inline.Count>0) {
            // The SDK keeps the stroke's layer ID even when it clones the inline notch.
            foreach(var notch in inline.Values)inlinePieces.Add(notch.Layer.Id,new List<Entity>());
            var spliced=allowance!=null?ReadImportAllowance(source,chain,true):
                original.GetSplicedDynamics(ContinuousEntity.GetInlineDynamicPrimitiveConstructors(
                    source,original,new PerimeterPathOptions())).ToArray();
            foreach(var stroke in spliced.OfType<NotchPrimitive>()) {
                List<Entity> pieces;
                if(!inlinePieces.TryGetValue(stroke.Layer.Id,out pieces))
                    throw new InvalidDataException("PatternSmith returned an unrecognized inline notch.");
                pieces.Add(stroke);
            }
        }
        if(allowance!=null) {
            // Use the original cut edge with its caps, and extract exact profiles from a separate spliced copy.
            var allowanceCurves=ReadImportAllowance(original,originalChain,false);
            if(allowanceCurves.Length==0||allowanceCurves.Any(curve=>curve==null||!curve.IsValid()))
                throw new InvalidDataException("PatternSmith could not generate a valid seam allowance.");
            foreach(var curve in allowanceCurves) {
                var primitive=WriteEffectPrimitive(curve,S(allowance,"layer",""));
                primitive.SetAttributeValue("seam",true);
                yield return primitive;
            }
        }
        foreach(var effect in recipe.Elements().Skip(1).Where(node=>node.Name!="Seam")) {
            string key=S(effect,"layer","");
            var layer=new Layer(key);
            DynamicEntity attachment;
            if(effect.Name=="Anchor") {
                attachment=new Autometrix.Core.Entities.Anchors.Anchor(layer,
                    ReadEffectChoice<Autometrix.Core.Entities.Anchors.AnchorEntityType>(effect,"EntityType"),
                    Int32.Parse(S(effect,"Count","0"),CultureInfo.InvariantCulture),
                    new PositiveDouble(D(effect,"Radius",0)),new PositiveDouble(D(effect,"Length",0)),
                    new NonnegativeDouble(D(effect,"DistanceFromStart",0)),new NonnegativeDouble(D(effect,"DistanceFromEnd",0)));
            } else if(effect.Name=="Notch") {
                NativeNotch notch;
                bool spliced=inline.TryGetValue(effect,out notch);
                if(!spliced)notch=ReadImportNotch(effect,source,NativeNotchExecution.Discrete);
                var strokes=spliced?inlinePieces[notch.Layer.Id].ToArray():source.GetDynamicEntityPrimitives(notch).ToArray();
                var fragments=WriteImportNotchPrimitives(strokes,key,notch.Style);
                if(spliced&&(fragments.Length!=1||fragments[0].Name!="Polyline"))
                    throw new InvalidDataException("PatternSmith could not build a complete inline notch on the cut edge.");
                if(fragments.Length==0)continue;
                var position=notch.Position;
                var anchor=source.GetPosition(notch);
                if(sewCurve==null)sewCurve=allowance==null?source:source.With(seam:Seam.EmptySeam);
                var sewAnchor=sewCurve.GetPosition(notch).Location;
                yield return new XElement("Notch",new XAttribute("style",notch.Style),new XAttribute("depth",D(effect,"Depth",0)),
                    new XAttribute("width",D(effect,"Width",0)),new XAttribute("angle",anchor.Rotation),
                    new XAttribute("inline",spliced),
                    new XAttribute("percent",position.DistanceUnits!=Autometrix.Core.Entities.Notches.DistanceUnits.Native),
                    new XAttribute("external",position.Side==Autometrix.Core.Entities.Notches.Side.External),
                    EffectPoint("Anchor",anchor.Location),EffectPoint("SewAnchor",sewAnchor),fragments);
                continue;
            } else throw new InvalidDataException("Unknown PatternSmith effect "+effect.Name.LocalName+".");
            foreach(var primitive in source.GetDynamicEntityPrimitives(attachment))
                yield return WriteEffectPrimitive(primitive,key);
        }
    }
    // Kept separate so AssemblyResolve is installed before JIT touches vendor types.
    static int ReadImportSplines(XElement request,string output)
    {
        var result=new XElement("PatternSmithSplineCurves");
        foreach(var item in request.Elements("Spline")) {
            string ordinal=S(item,"id","");
            try {
                var spline=new Spline2d(item.Elements("P").Select(P),B(item,"closed",false));
                result.Add(new XElement("Curve",new XAttribute("id",ordinal),spline.BezierControlPoints.Select(
                    point=>new XElement("P",new XAttribute("x",point.X),new XAttribute("y",point.Y)))));
            } catch(Exception error) { Console.Error.WriteLine("Spline "+ordinal+": "+error.Message); }
        }
        foreach(var recipes in request.Elements("Effects").GroupBy(item=>S(item,"group","single:"+S(item,"id","")))) {
            var sources=new Dictionary<XElement,ContinuousEntity>();
            var originals=new Dictionary<XElement,ContinuousEntity>();
            var inlineNotches=new Dictionary<XElement,Dictionary<XElement,NativeNotch>>();
            var responses=new Dictionary<XElement,XElement>();
            foreach(var item in recipes) {
                var response=new XElement("Effects",new XAttribute("id",S(item,"id","")));
                result.Add(response);responses.Add(item,response);
                try {
                    Dictionary<XElement,NativeNotch> inline;
                    ContinuousEntity original;
                    sources.Add(item,ReadImportEffectSource(item,out original,out inline));
                    originals.Add(item,original);inlineNotches.Add(item,inline);
                }
                catch(Exception error) { response.SetAttributeValue("error",error.Message); }
            }
            var seamed=originals.Values.Where(source=>source.HasSeam&&!source.IsClosed).ToArray();
            var originalChain=seamed.Length<2?null:new EntityCollection(seamed).GetGroupedEntities(PerimeterOptions.OnlyContinuous);
            var chain=originalChain==null||!inlineNotches.Values.Any(notches=>notches.Count>0)?null:
                new EntityCollection(sources.Values.Where(source=>source.HasSeam&&!source.IsClosed))
                    .GetGroupedEntities(PerimeterOptions.OnlyContinuous);
            foreach(var source in sources) {
                var response=responses[source.Key];
                try { response.Add(ResolveImportEffects(source.Key,source.Value,chain,inlineNotches[source.Key],
                    originals[source.Key],originalChain).ToArray()); }
                catch(Exception error) { response.SetAttributeValue("error",error.Message); }
            }
        }
        using(var file=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None))result.Save(file);
        return 0;
    }
    static int Build(string input, string output)
    {
        if (File.Exists(output)) throw new IOException("Output already exists: " + output);
        XDocument request;
        using (var reader=XmlReader.Create(input,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit })) request=XDocument.Load(reader);
        if(request.Root!=null&&request.Root.Name=="PatternSmithMerge")return MergeProjects(request.Root,output);
        if(request.Root!=null&&request.Root.Name=="PatternSmithReadSplines")return ReadImportSplines(request.Root,output);
        if (request.Root == null || request.Root.Name != "PatternSmithRequest" || S(request.Root,"units",DefaultUnits) != "inches") throw new ArgumentException("Expected PatternSmithRequest units=inches.");
        bool sharedStrokeText=B(request.Root,"sharedStrokeText",DefaultSharedStrokeText);
        if(sharedStrokeText)request.Root.Elements("Table").Elements("Pattern").Elements("Text")
            .Where(text=>!B(text,"mirrorY",false)).Attributes("fontFamily").Remove();
        Layers.Clear();ToolMap.Clear();ValidatedPerimeters.Clear();ConvertedSplines.Clear();RequestedSplines.Clear();completedEntities=0;
        totalEntities=request.Root.Elements("Table").Elements("Pattern").Elements().Count(node=>node.Name!="EffectSet");
        ReadPreviewTools(request.Root);
        distanceIndexLeafSegments=Math.Max(1,int.Parse(S(request.Root,"distanceIndexLeafSegments",DefaultDistanceIndexLeafSegments.ToString(CultureInfo.InvariantCulture)),CultureInfo.InvariantCulture));
        progressIntervalMilliseconds=Math.Max(0,int.Parse(S(request.Root,"progressIntervalMilliseconds",DefaultProgressIntervalMilliseconds.ToString(CultureInfo.InvariantCulture)),CultureInfo.InvariantCulture));
        progressKind=null;ProgressClock.Restart();lastProgressMilliseconds=0;
        ShapeSplines.Clear();diskCacheHits=recoveryCacheHits=shapeCacheHits=cacheWarning=0;splineCacheDirectory=null;
        reuseEquivalentSplines=B(request.Root,"reuseEquivalentSplines",false);
        splineCacheMegabytes=Math.Max(1,int.Parse(S(request.Root,"splineCacheMegabytes",DefaultSplineCacheMegabytes.ToString(CultureInfo.InvariantCulture)),CultureInfo.InvariantCulture));
        string cacheRoot=S(request.Root,"splineCacheDirectory","");
        if(!String.IsNullOrWhiteSpace(cacheRoot))try {
            splineCacheDirectory=Path.Combine(Path.GetFullPath(cacheRoot),"v"+SplineCacheRevision+"-"+typeof(Spline2d).Assembly.GetName().Version);
            Directory.CreateDirectory(splineCacheDirectory);
        } catch(Exception error) {splineCacheDirectory=null;CacheNote(error);}
        Progress(1,"Preparing native materials and patterns");
        bool prepareOnly=B(request.Root,"prepareSplinesOnly",false);
        Phase("spline conversion");
        if(!PrepareSplines(request.Root,prepareOnly))
            throw new IOException("Preconversion results could not be retained; conversion will be completed during export.");
        if(prepareOnly) {
            Phase("curves ready");Progress(100,"Curves ready");PhaseClock.Stop();return 0;
        }
        Phase("entity assembly");
        var patterns=new List<Pattern>();var templates=new List<MaterialTemplate>();var instances=new List<MaterialInstance>();var nests=new List<Nest>();
        var tablePlotOptions=new Dictionary<int,XElement>();
        var partStates=new Dictionary<Guid,string>();
        var workspaceSources=new Dictionary<Guid,string>();
        var tableWorkspacePoses=new Dictionary<Guid,Pattern>();
        var workspaceHeaders=new Dictionary<Guid,int>();
        var previewLabels=new Dictionary<Guid,string>();
        var recipesById=new Dictionary<string,string>(StringComparer.Ordinal);
        var variantsById=new Dictionary<string,List<Tuple<double,double,MaterialTemplate>>>(StringComparer.Ordinal);
        bool clipboard=B(request.Root,"clipboardPatterns",false);
        var fills=clipboard?null:request.Root.Element("Fills");
        bool boxFallback=!clipboard&&B(request.Root,"boxPerimeterFallback",DefaultBoxPerimeterFallback);
        double workspaceY=0,workspaceGap=D(request.Root,"workspaceGap",DefaultWorkspaceGap);
        if(workspaceGap<0)throw new ArgumentException("Workspace gap must be nonnegative inches.");
        var materialTables=request.Root.Elements("Table").Where(table=>B(table,"materialAssigned",DefaultMaterialAssigned)).ToArray();
        var customIds=vTools.Commands.PatternSmithMaterialIdentity.Allocate(materialTables.Select(table=>S(table,"material",S(table,"name","Material"))),
            materialTables.Select(table=>S(table,"materialId","")).Where(value=>value.Length>0),new Dictionary<string,string>());
        var reservedMaterialIds=new HashSet<string>(materialTables.Select(table=>S(table,"materialId",customIds[S(table,"material",S(table,"name","Material"))])),StringComparer.Ordinal);
        var usedMaterialIds=new HashSet<string>(StringComparer.Ordinal);
        foreach(var table in request.Root.Elements("Table")) {
            string id=S(table,"id",Guid.NewGuid().ToString()), name=S(table,"name",id), materialName=S(table,"material",name);
            double width=D(table,"width",0), length=D(table,"length",0);
            if(width<=0 || length<=0)throw new ArgumentException("Table width and length must be positive inches.");
            double hue=D(table,"materialHue",0),saturation=D(table,"materialSaturation",0),lightness=D(table,"materialLightness",DefaultMaterialLightness),alpha=D(table,"materialAlpha",1),cost=D(table,"materialCost",DefaultMaterialCost);
            string materialId="";RollInstance instance=null;
            if(clipboard) {
                if(B(table,"populated",DefaultPopulated))throw new ArgumentException("Copy workspace patterns, not an entire nest.");
                // Project-only IDs may identify different rolls in the destination project.
                materialId=S(table,"clipboardCatalogId","");
            } else if(B(table,"materialAssigned",DefaultMaterialAssigned)) {
                double copySpacing=D(table,"copySpacing",DefaultCopySpacing),edgeSpacing=D(table,"edgeSpacing",DefaultEdgeSpacing),cutSpeed=D(table,"maxCutSpeed",DefaultMaximumCutSpeed),plotSpeed=D(table,"maxPlotSpeed",DefaultMaximumPlotSpeed);
                int minimumPower=int.Parse(S(table,"minimumPower",DefaultMinimumPower.ToString(CultureInfo.InvariantCulture)),CultureInfo.InvariantCulture),maximumPower=int.Parse(S(table,"maximumPower",DefaultMaximumPower.ToString(CultureInfo.InvariantCulture)),CultureInfo.InvariantCulture);
                bool enablePower=B(table,"enablePower",DefaultEnablePowerSettings);
                MaterialUnit unit;
                if(!Enum.TryParse<MaterialUnit>(S(table,"materialUnit",MaterialUnit.LinearYards.ToString()),true,out unit)||!Enum.IsDefined(typeof(MaterialUnit),unit))throw new ArgumentException("Unknown material cost unit.");
                double projectSpacing=D(table,"copySpacingOverride",copySpacing);
                if(projectSpacing<0)throw new ArgumentException("Copy spacing override must be nonnegative inches.");
                string baseRecipe=String.Join("\n",new[]{materialName,String.Join("\n",new[]{copySpacing,edgeSpacing,cutSpeed,plotSpeed,hue,saturation,lightness,alpha,cost}.Select(value=>value.ToString("R",CultureInfo.InvariantCulture))),enablePower.ToString(),minimumPower.ToString(CultureInfo.InvariantCulture),maximumPower.ToString(CultureInfo.InvariantCulture),unit.ToString()});
                materialId=S(table,"materialId",customIds[materialName]);
                string previous;
                if(recipesById.TryGetValue(materialId,out previous)&&previous!=baseRecipe)throw new ArgumentException("Material identifier is reused for incompatible catalog properties: "+materialId);
                recipesById[materialId]=baseRecipe;
                // Compare to each actual template, not to the last matched table: small differences must not accumulate.
                List<Tuple<double,double,MaterialTemplate>> variants;
                if(!variantsById.TryGetValue(materialId,out variants))
                    variantsById[materialId]=variants=new List<Tuple<double,double,MaterialTemplate>>();
                var match=variants.FirstOrDefault(item=>SameMaterialMeasure(item.Item1,width)&&SameMaterialMeasure(item.Item2,projectSpacing));
                MaterialTemplate template;
                if(match!=null)template=match.Item3;
                else {
                    // PatternSmith requires unique template IDs, including project-local width/spacing variants.
                    string templateId=materialId;
                    if(usedMaterialIds.Contains(templateId)) {
                        bool custom=System.Text.RegularExpressions.Regex.IsMatch(materialId,@"^c[1-9][0-9]*$");
                        int index=custom?1:2;
                        do {templateId=custom?"c"+index:materialId+"-"+index;index++;}
                        while(reservedMaterialIds.Contains(templateId)||usedMaterialIds.Contains(templateId));
                    }
                    usedMaterialIds.Add(templateId);
                    template=new RollTemplate(templateId,new NonnegativeDouble(projectSpacing),new NonnegativeDouble(edgeSpacing),new PositiveDouble(cutSpeed),new PositiveDouble(plotSpeed),new SolidMaterialPattern(width),materialName,new HSLColor(hue,saturation,lightness,alpha),cost,unit,new PowerLevelSettings(enablePower,minimumPower,maximumPower),false);
                    variants.Add(Tuple.Create(width,projectSpacing,template));templates.Add(template);
                }
                materialId=template.MaterialId;
                instance=new RollInstance(template,new PositiveDouble(length),new Flaw[0]);
                instances.Add(instance);
            }
            var tablePatterns=new Dictionary<string,Pattern>();
            var copyLocations=new Dictionary<string,Point2d>();
            var copyRotations=new Dictionary<string,double>();
            var flipped=new HashSet<string>();
            var annotations=new HashSet<string>();
            var overcut=new HashSet<Guid>();
            var originalPlacements=new Dictionary<string,XElement>();
            foreach(var item in table.Elements("Pattern")) {
                string key=S(item,"id",Guid.NewGuid().ToString());
                Point2d copyLocation;
                var pattern=PatternFromRequest(item,out copyLocation,clipboard,boxFallback);
                if(B(item,"faceDown",false))pattern=pattern.With(name:pattern.Name+FaceDownSuffix);
                bool assigned=PatternHasMaterial(item,table)&&(!clipboard||materialId.Length>0);
                if(assigned&&instance==null&&!clipboard)throw new ArgumentException("A pattern material requires an assigned material group.");
                if(assigned)pattern=pattern.With(constraints:pattern.Constraints.With(materialId:new MaterialIdConstraint(materialId,
                    B(item,"enforceMaterial",B(table,"populated",DefaultPopulated))?MaterialConstraintType.Strict:MaterialConstraintType.Loose)));
                var materialColor=assigned?new HSLColor(hue,saturation,lightness,alpha):null;
                if(fills!=null)pattern=ApplyFills(pattern,fills,materialColor);
                else pattern=pattern.With(patternFillColorStyle:assigned?LegacyPatternFillStyle:PatternFillColorStyle.None,
                    patternFillColor:materialColor,patternFillStriped:assigned&&LegacyPatternFillStriped);
                tablePatterns.Add(key,pattern);copyLocations.Add(key,copyLocation);copyRotations.Add(key,pattern.Rotation);
                if(B(item,"sourceFlipped",false))flipped.Add(key);
                if(item.Attribute("originalX")!=null)originalPlacements.Add(key,item);
                if(S(item,"workspaceSource","").Length>0)
                    workspaceSources.Add(pattern.PersistentId,S(item,"workspaceSource","")+"|"+B(item,"faceDown",false));
                if(item.Attribute("partState")!=null)partStates.Add(pattern.PersistentId,S(item,"partState",""));
                if(B(item,"annotation",false))annotations.Add(key);
                if(B(item,"overcut",false))overcut.Add(pattern.PersistentId);
                if(B(item,"fitAnnotation",false))workspaceHeaders.Add(pattern.PersistentId,nests.Count);
                if(!clipboard&&item.Attribute("previewLabel")!=null)previewLabels.Add(pattern.PersistentId,S(item,"previewLabel",""));
            }
            if(tablePatterns.Count>0) {
              if(table.Attribute("workspaceX")!=null) {
                double angle=D(table,"workspaceRotation",0),x=D(table,"workspaceX",0),y=D(table,"workspaceY",0);
                foreach(string key in tablePatterns.Keys.ToArray()) {
                    var local=tablePatterns[key].Location;var pattern=tablePatterns[key].With(
                        location:new Point2d(x+local.X*Math.Cos(angle)-local.Y*Math.Sin(angle),y+local.X*Math.Sin(angle)+local.Y*Math.Cos(angle)),
                        rotation:copyRotations[key]+angle);
                    XElement original;
                    if(originalPlacements.TryGetValue(key,out original)) {
                        tableWorkspacePoses.Add(pattern.PersistentId,pattern);
                        double originalAngle=D(original,"originalAngle",0);
                        var position=copyLocations[key];
                        if(flipped.Contains(key))position=new Point2d(position.X,-position.Y);
                        position=RotateWorkspacePoint(position,originalAngle);
                        pattern=pattern.With(location:new Point2d(D(original,"originalX",0)+position.X,D(original,"originalY",0)+position.Y),
                            rotation:copyRotations[key]+originalAngle);
                    }
                    tablePatterns[key]=pattern;patterns.Add(pattern);
                }
              } else {
                var bounds=tablePatterns.Values.SelectMany(pattern=>WorkspaceEntities(pattern).Select(entity=>new {Box=entity.GetBounds(),Origin=pattern.Location})).ToArray();
                double minX=bounds.Min(item=>item.Box.Min.X+item.Origin.X),minY=bounds.Min(item=>item.Box.Min.Y+item.Origin.Y),maxY=bounds.Max(item=>item.Box.Max.Y+item.Origin.Y);
                workspaceY-=maxY-minY;
                foreach(string key in tablePatterns.Keys.ToArray()) {
                    var local=tablePatterns[key].Location;
                    var pattern=tablePatterns[key].With(location:new Point2d(local.X-minX,local.Y-minY+workspaceY));
                    tablePatterns[key]=pattern;patterns.Add(pattern);
                }
                workspaceY-=workspaceGap;
              }
            }
            var copies=new List<Copy>();
            if(B(table,"populated",DefaultPopulated))foreach(var pair in tablePatterns) {
                if(annotations.Contains(pair.Key))continue;
                var placements=table.Elements("Copy").Where(c=>S(c,"pattern","")==pair.Key).ToList();
                if(placements.Count==0)copies.Add(new Copy(pair.Value,copyLocations[pair.Key],copyRotations[pair.Key],flipped.Contains(pair.Key)?Axis.Y:Axis.None));
                else foreach(var place in placements) {
                    Axis flip; if(!Enum.TryParse<Axis>(S(place,"flip","None"),true,out flip) || (flip!=Axis.None && flip!=Axis.X && flip!=Axis.Y))throw new ArgumentException("Copy flip must be None, X or Y.");
                    copies.Add(new Copy(pair.Value,P(place),D(place,"rotation",copyRotations[pair.Key]),flip));
                }
            }
            foreach(var place in table.Elements("Copy"))if(!tablePatterns.ContainsKey(S(place,"pattern","")))throw new ArgumentException("Copy references unknown table pattern.");
            if(instance!=null) {
                ZeroCutThroughNest(copies,overcut);
                if(PlotContract.Keys.Any(key=>table.Attribute(key)!=null))tablePlotOptions.Add(nests.Count,table);
                nests.Add(new Nest(instance,copies,name));
            }
            else if(copies.Count>0)throw new ArgumentException("Material-free patterns cannot have nested copies.");
            Console.WriteLine("TABLE " + name + " length=" + length + " width=" + width + " patterns=" + tablePatterns.Count + " copies=" + copies.Count);
        }
        if(patterns.Count==0)throw new ArgumentException("Request must contain at least one pattern.");
        if(clipboard) {
            Progress(90,"Writing clipboard patterns");
            WriteWorkspaceClipboard(output,patterns,partStates);
            Progress(100,"Clipboard patterns ready");return 0;
        }
        if(workspaceSources.Count>0)
            ShareWorkspacePatterns(patterns,nests,workspaceSources,tableWorkspacePoses,partStates,D(request.Root,"workspaceMatchTolerance",DefaultSplineTolerance));
        if(nests.Count==0) {
            // The native project contract requires a current roll even when no pattern has a material.
            var table=request.Root.Element("Table");
            var template=new RollTemplate(EmptyProjectMaterialId,new NonnegativeDouble(DefaultCopySpacing),new NonnegativeDouble(DefaultEdgeSpacing),
                new PositiveDouble(DefaultMaximumCutSpeed),new PositiveDouble(DefaultMaximumPlotSpeed),new SolidMaterialPattern(D(table,"width",0)),
                EmptyProjectMaterialName,new HSLColor(0,0,DefaultMaterialLightness,1),DefaultMaterialCost,MaterialUnit.LinearYards,
                new PowerLevelSettings(DefaultEnablePowerSettings,DefaultMinimumPower,DefaultMaximumPower),false);
            var instance=new RollInstance(template,new PositiveDouble(D(table,"length",0)),new Flaw[0]);
            templates.Add(template);instances.Add(instance);nests.Add(new Nest(instance,new Copy[0],S(table,"name",EmptyProjectMaterialName)));
        }
        var usageSettings=request.Root.Element("WorkspaceMaterialUsage");
        var summary=usageSettings==null?null:BuildWorkspaceMaterialUsage(usageSettings,nests.Select(nest=>
            MaterialUsageForTable(nest.Material.Template.FriendlyName,nest.Copies,D(usageSettings,"tableAllowance",0))),new Layer(MaterialUsagePatternName));
        var headerPatterns=patterns.Where(pattern=>workspaceHeaders.ContainsKey(pattern.PersistentId)).ToArray();
        var tables=nests.Select(nest=>new WorkspaceNest(nest.PersistentId,nest.Material.Template.FriendlyName,nest.Width,nest.Length,nest.Copies)).ToArray();
        var sources=headerPatterns.Select(header=>workspaceHeaders[header.PersistentId]).Select(index=>index<tables.Length?(Guid?)tables[index].Id:null).ToArray();
        var normalizedHeaders=NormalizeWorkspaceHeaders(headerPatterns,new Layer(TableInformationLayer),sharedStrokeText,
            WorkspaceSectionCounts(usageSettings,sources,tables),CompactTableFractionFont(usageSettings));
        var headerNests=normalizedHeaders.Zip(sources,(header,source)=>new {Header=header.PersistentId,Source=source})
            .Where(item=>item.Source.HasValue).ToDictionary(item=>item.Header,item=>item.Source.Value);
        patterns.RemoveAll(pattern=>workspaceHeaders.ContainsKey(pattern.PersistentId));
        var tablePreviews=WorkspaceTablePreviews(usageSettings,normalizedHeaders,headerNests,tables,previewLabels);
        var information=ArrangeWorkspaceInformation(patterns.ToArray(),tablePreviews,summary,
            usageSettings==null?workspaceGap:D(usageSettings,"gap",workspaceGap),usageSettings==null?D(request.Root,"workspaceHeaderGap",DefaultWorkspaceHeaderGap):D(usageSettings,"headerGap",DefaultWorkspaceHeaderGap));
        foreach(var layer in information.SelectMany(pattern=>pattern.Entities).Select(entity=>entity.Layer).Distinct())ToolMap.Add(layer,new ToolReference(ProcessType.Reference,0));
        patterns.AddRange(information);
        Guid? usagePattern=summary==null?(Guid?)null:summary.PersistentId;
        var informationHeaders=new HashSet<Guid>(normalizedHeaders.Select(pattern=>pattern.PersistentId));
        var materials=new MaterialCollection(templates,instances);
        if(templates.Select(template=>template.MaterialId).Distinct(StringComparer.Ordinal).Count()!=templates.Count)
            throw new InvalidDataException("Native material template identifiers must be unique.");
        Progress(75,"Validating native project");
        Phase("project validation");
        var project=new PresentationProject(patterns,materials,nests,new ReadOnlyDictionary<Layer,ToolReference>(ToolMap),Project.SavedState.NotPersisted,nests[0]);
        typeof(Project).GetMethod("Validate",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(project,null);
        string stage=output+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            Progress(80,"Rendering transparent preview");
            Phase("transparent preview");
            var preview=MakePreview(project);
            Progress(85,"Writing PatternSmith project");
            Phase("project serialization");
            using(var stream=new FileStream(stage,FileMode.CreateNew))using(var zip=new ZipArchive(stream,ZipArchiveMode.Create))ProjectFileUtility.SaveAsProject(zip,project,preview);
            // Native SaveAsProject identifies the entry EXE in version.xml. Record
            // the actual PatternSmith model version for downstream compatibility.
            using(var stream=new FileStream(stage,FileMode.Open,FileAccess.ReadWrite))using(var zip=new ZipArchive(stream,ZipArchiveMode.Update)) {
                var old=zip.GetEntry("version.xml");if(old!=null)old.Delete();
                using(var version=zip.CreateEntry("version.xml").Open())new XDocument(new XElement("Versions",new XElement("PatternSmith",typeof(Project).Assembly.GetName().Version.ToString()))).Save(version);
                var document=ReadMergeProject(zip);XNamespace a="http://autometrix.com/xml",z="http://schemas.microsoft.com/2003/10/Serialization/";
                if(document.Root.Element(a+"Patterns").Elements().Count()!=patterns.Count || document.Root.Element(a+"Nests").Elements().Count()!=nests.Count)throw new InvalidDataException("Serialized object count mismatch.");
                var ids=document.Descendants().Attributes(z+"Id").Select(x=>x.Value).ToList();
                var uniqueIds=new HashSet<string>(ids);
                if(uniqueIds.Count!=ids.Count || document.Descendants().Attributes(z+"Ref").Any(x=>!uniqueIds.Contains(x.Value)))throw new InvalidDataException("Serialized object references are invalid.");
                bool resizedFonts=!sharedStrokeText&&!B(request.Root,"legacyTableFontSizing",DefaultLegacyTableFontSizing)&&StorePatternSmith11FontSizes(document);
                if(partStates.Count>0)AddPartStates(document,partStates);
                if(previewLabels.Count>0)MarkWorkspacePartLabels(document.Root,previewLabels);
                if(information.Length>0)MarkWorkspaceInformation(document.Root,usagePattern,informationHeaders,headerNests);
                if(tablePlotOptions.Count>0)foreach(string key in PlotContract.Keys) {
                    var values=tablePlotOptions.Where(pair=>pair.Value.Attribute(key)!=null)
                        .ToDictionary(pair=>nests[pair.Key].PersistentId,pair=>(bool)pair.Value.Attribute(key));
                    WriteTablePlotAttribute(document.Root,PlotContract.TableAttribute(key),values);
                }
                if(resizedFonts||partStates.Count>0||previewLabels.Count>0||information.Length>0||tablePlotOptions.Count>0) {
                    zip.GetEntry("project.xml").Delete();
                    using(var data=zip.CreateEntry("project.xml",CompressionLevel.Optimal).Open())document.Save(data,SaveOptions.DisableFormatting);
                }
            }
            // Validate constructed objects and plain XML. MaterialCollection's
            // OnDeserialized callback imports materials into the workstation's
            // global library; an exporter must never invoke that callback.
            int verified=0;
            Phase("export verification");
            foreach(var pattern in project.Patterns) {
                Progress(90+verified++*8/project.Patterns.Count,"Checking "+pattern.Name);
                if(pattern.Entities.Any(entity=>!entity.IsValid()))throw new InvalidDataException("Native model has invalid geometry.");
                ValidateDerivedPerimeter(pattern);
            }
            foreach(var copy in project.Nests.SelectMany(n=>n.Copies)) {
                if(!project.Patterns.Any(p=>Object.ReferenceEquals(p,copy.Source)))throw new InvalidDataException("Copy source is outside the project pattern collection.");
                var bounds=copy.GetBounds();
                foreach(double coordinate in new[]{bounds.Min.X,bounds.Min.Y,bounds.Max.X,bounds.Max.Y})if(Double.IsNaN(coordinate)||Double.IsInfinity(coordinate))throw new InvalidDataException("Copy has invalid bounds.");
            }
            File.Move(stage,output);
        } finally { if(File.Exists(stage))File.Delete(stage); }
        Console.WriteLine("SUCCESS " + output + " patterns=" + patterns.Count + " nests=" + nests.Count);
        Phase("complete");PhaseClock.Stop();
        Progress(100,"Native project ready");
        return 0;
    }
}

#else
namespace vTools.Commands
{
  using System;
  using System.Collections.Generic;
  using System.Diagnostics;
  using System.Drawing;
  using System.Globalization;
  using System.IO;
  using System.Linq;
  using System.Reflection;
  using System.Runtime.InteropServices;
  using System.Security.Cryptography;
  using System.Security.Principal;
  using System.Text;
  using System.Threading;
  using System.Threading.Tasks;
  using System.Xml.Linq;
  using System.Text.Json.Nodes;
  using System.Buffers.Binary;
  using System.Collections.ObjectModel;
  using System.IO.Pipes;
  using System.Xml;
  using static vTools.PatternSmithCatalog;
  using Environment=System.Environment;
  using Rhino;
  using Rhino.Commands;
  using Rhino.DocObjects;
  using Rhino.Geometry;
  using Rhino.UI;

  /// <summary>Exports prepared vTools parts and placed vNest tables to a native PatternSmith project.</summary>
  [CommandStyle(Style.ScriptRunner)]
  public sealed partial class vExportPatternSmith : vToolsCommand
  {
    // Defaults and output conventions
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.StandaloneMaterialWidthInches","Positive material width in inches for standalone parts without a vNest table.")]
    private const double StandaloneMaterialWidthInches=60.0; // Positive material width in inches when no placed vNest table owns a part.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.StandaloneMaterialLengthInches","Positive unpopulated-nest length in inches for standalone parts.")]
    private const double StandaloneMaterialLengthInches=140.0; // Positive material length in inches for the unpopulated standalone-pattern nest.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.StandaloneTableName","Display name for the unpopulated nest containing standalone parts.")]
    private const string StandaloneTableName="Patterns"; // Display name for the unpopulated standalone-pattern nest.
    private const string DefaultFileStem="untitled"; // Filename stem used for an unsaved Rhino document.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.RecentOutputLimit","Maximum successful export filenames available in the editable filename dropdown; one or greater. The current drawing supplies the default filename.")]
    private const int RecentOutputLimit=20; // Positive maximum recent filenames in the dropdown; newest first, never selected automatically.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultAfterExport","Ask: show the completion prompt.\nOpen File: open the saved project automatically.\nOpen Folder: open its folder automatically.\nClose: finish without opening anything.",OptionKeys=AfterExportKey,ApplyOnNextUse=true)]
    [CommandChoices("vExportPatternSmith",AfterExportKey,false,"Ask","OpenFile","OpenFolder","Close")]
    private const ExportCompletionAction DefaultAfterExport=ExportCompletionAction.Ask; // Completion behavior for successful interactive project exports.
    private const bool RememberExportChoiceByDefault=false; // True preselects Remember; false requires the user to opt in.
    private const int ExportOpenPromptWidth=420; // Logical pixels for the wrapped destination path in the completion prompt.
    private const string AfterExportKey="AfterExport"; // Saved completion action, shown as After Export in vSettings.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MergeGapInches","Nonnegative inches between existing workspace objects and the new layout when merging. Existing objects and all nest-local placements stay unchanged.",OptionKeys="mergeGapInches")]
    private const double MergeGapInches=36; // Nonnegative native inches of workspace separation; the incoming layout is top-aligned to the existing layout.
    private const int MergeGapDecimalPlaces=3; // Decimal places displayed for native-inch merge spacing.
    private const string MergeTemporaryPrefix="vTools-merged-"; // Disposable candidate filename prefix; the destination is changed only after successful verification.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.CurveConversionWorkers","Independent native spline conversion workers: 0 selects automatically; 1 through 32 sets an explicit count. Geometry tolerances are unchanged.")]
    private const int CurveConversionWorkers=0; // Zero selects automatic parallelism; one is serial, two through 32 permit independent geometry workers.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.AutomaticCurveWorkerLimit","Maximum automatic native spline conversion workers, from 1 through 32; automatic selection also leaves one logical CPU available.")]
    private const int AutomaticCurveWorkerLimit=4; // Positive automatic worker ceiling, one through 32; explicit CurveConversionWorkers bypasses this preference.
    private const string TableAnnotationPerimeter="Element"; // Native element-derived frame for non-cutting table-information patterns.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.TableLabelFontFamily","Installed Windows font family for editable PatternSmith table information, and fallback for workspace titles.")]
    private const string TableLabelFontFamily="Arial"; // Installed Windows font family; exported in the Regular style.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MinimumTableLabelTextHeightInches","Minimum text height in inches before the export layout's small size increase. Zero bases the size on the source text.")]
    private const double MinimumTableLabelTextHeightInches=7.5; // Nonnegative inches before the export size increase; zero uses the source height as the base.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultTargetVersion","PatternSmith10And11: editable stroke text for projects opened in both versions.\nPatternSmith11: editable regular fonts sized for PS11 only.\nPatternSmith10Only: editable regular fonts sized for PS10 only.",OptionKeys=TargetVersionKey)]
    private const PatternSmithTargetVersion DefaultTargetVersion=PatternSmithTargetVersion.PatternSmith11; // Default target when no compatible choice has been saved.
    private const bool LegacyTableLabelFontSizing=false; // Migration fallback: true selects the shared PS10 and PS11 target; false uses the factory target.
    private const string TargetVersionKey="target_version"; // Saved enum name for the selected PatternSmith export target.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.CatalogReconnectIntervalMilliseconds","Milliseconds between nonblocking material-library retries while the export window is open; zero disables automatic retries. Manual Reconnect remains available.")]
    private const int CatalogReconnectIntervalMilliseconds=10000; // Zero disables automatic reconnect; positive milliseconds bound the retry frequency after server/file failures.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.PublishTouchDelayMilliseconds","Nonnegative milliseconds between safely replacing a saved project and updating its write time so PatternSmith can prompt to reload it.")]
    private const int PublishTouchDelayMilliseconds=250; // Nonnegative milliseconds for a destination watcher to finish handling the replacement rename; applies only to final exports.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.UnsupportedHighlightMarkerPixels","Minimum screen-pixel cue for ignored objects; one or greater. Highlights exist only while the export window is open.")]
    private const int UnsupportedHighlightMarkerPixels=12; // Positive fixed-pixel minimum cue/point diameter for temporary unsupported-object feedback.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.UnsupportedHighlightBounds","True adds outlined screen-space locators around skipped objects at every zoom; false shows only their ordinary object overlay and distant markers.")]
    private const bool UnsupportedHighlightBounds=true; // true shows a bounding rectangle and center cue for each visible skipped object; false omits those locators.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultHighlightFindings","True shows cleanup finding markers; false keeps findings and deletion review available without drawing their markers.",OptionKeys="highlight_findings")]
    private const bool DefaultHighlightFindings=true; // true draws current overlap/short findings; false hides only their temporary feedback.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPreviewDelete","True initially shows the hypothetical deletion result when findings are ready; false initially shows original drawing geometry. Preview never changes the export decision or originals.")]
    private const bool DefaultPreviewDelete=false; // true enables deletion preview on first review; false starts in the unmodified drawing view.
    [global::vTools.CommandHighlightDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.UnsupportedHighlightStyle","Unsupported object","#FFFF8000","#FF000000","#FF000000",0,StrokeEmphasis=6,OutlineEmphasis=8)]
    private static readonly PreviewDisplay.ObjectHighlightStyle UnsupportedHighlightStyle=global::vTools.CommandDefaults.Highlight("vExportPatternSmith","vTools.Commands.vExportPatternSmith.UnsupportedHighlightStyle",
      new(System.Drawing.Color.FromArgb(255,128,0),System.Drawing.Color.Black,System.Drawing.Color.Black,1){StrokeEmphasis=6,OutlineEmphasis=8,UseObjectCurveColor=false}); // Orange/black screen-space feedback; zero fill opacity leaves original shaded objects unobscured.
    private const string NestedRotationKey="vNest.rotation"; // Finite invariant-culture degrees saved on placed part objects; original parts without this key use zero.
    private const string NestedFlipKey="vNest.flipped"; // true marks an actual mirrored placement; false or absent leaves the copy unmirrored.
    private const double RotationMetadataTolerance=1e-9; // Fixed degree consistency tolerance between members of one placed part; does not change output coordinates.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MaximumBlockDepth","Positive recursion limit for prepared blocks; rejects deeper definitions without exporting an incomplete file.")]
    private const int MaximumBlockDepth=32; // Positive maximum number of recursively nested block definitions.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ApproximationAngleRadians","Positive kink angle in radians; cubic fitting preserves corners sharper than this angle.")]
    private const double ApproximationAngleRadians=Math.PI/180.0; // Positive kink angle in radians for cubic fitting of rational or higher-degree curves.
    private const double CubicFitToleranceDivisor=4.0; // Use one quarter of the permitted error for cubic fitting, leaving room for endpoint alignment and native refitting.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.PointMarkerRadiusInches","Positive native point marker radius in inches; does not resize curves or text.")]
    private const double PointMarkerRadiusInches=0.125; // Positive reference-point marker radius in native PatternSmith inches.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.TextTransformRelativeTolerance","Positive relative tolerance when checking text for uniform scale and perpendicular axes; invalid transforms are rejected.")]
    private const double TextTransformRelativeTolerance=1e-10; // Positive relative tolerance for native text's required uniform, orthogonal plane transform.
    private const int PrimaryToolIndex=0; // Zero-based default slot for each named processing tool; CUT2 uses slot one.
    private const string DiamondLabelToolName="Reference"; // Name of the purple marking preset that remaps to the non-plotting Reference tool.
    private const string DiamondLabelRequestAttribute="diamondLabel"; // Request marker for text created by vDiamonds.
    internal const string NativeBuilderResourceName="vTools.PatternSmith.Builder.exe"; // Manifest resource identifier of the isolated .NET Framework serializer helper.
    private const string SupportedPatternSmithVersion="10.2.17.873"; // Exact installed native schema/API version validated by the isolated helper.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.BuilderTimeoutMilliseconds","Positive maximum milliseconds for the isolated native writer; timeout preserves the existing destination.")]
    private const int BuilderTimeoutMilliseconds=120000; // Positive maximum milliseconds allowed for native serialization.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.BuilderPollMilliseconds","Positive milliseconds between native writer status checks while keeping Rhino responsive.")]
    private const int BuilderPollMilliseconds=50; // Positive milliseconds per wait slice while pumping Rhino UI events.
    private const string RuntimeFolderName="vTools"; // Single temporary-directory component below the user's temp root.
    private const string BuilderFolderName="PatternSmith"; // Single temporary-directory component below RuntimeFolderName.
    private const string NativeOutputFileName="output.project"; // Short native-writer filename in its isolated runtime directory; avoids classic .NET path limits.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultCurveMode","NativeSpline writes verified editable splines, using sections if needed. Bezier keeps cubic control points for exchange; PatternSmith may refit them before cutting.",OptionKeys="curve_mode")]
    [global::vTools.CommandChoices("vExportPatternSmith","curve_mode",false,"NativeSpline","Bezier")]
    private const string DefaultCurveMode="NativeSpline"; // NativeSpline or Bezier; analytic lines, arcs, circles and polylines retain their native types.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultCurveErrorInches","Maximum native spline thinning error in inches, zero or greater; zero disables Thin. Bezier output is not thinned.",OptionKeys="curve_error")]
    private const double DefaultCurveErrorInches=0.010; // Nonnegative inches, independent of Rhino document units; zero leaves converted fit points unthinned.
    private const int CurveErrorDecimalPlaces=3; // Displayed fractional inches in the thinning-error field, matching the 0.010-inch factory value.
    private const double CurveErrorIncrementInches=0.001; // Positive numeric-step size in inches for spline thinning error.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.CacheSplineConversions","True retains validated conversions between exports; false limits conversion reuse to the current export window.")]
    private const bool CacheSplineConversions=true; // true enables persistent reuse; false keeps only a disposable per-window cache.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ReuseEquivalentSplines","True validates and reuses moved/rotated curve copies; false converts differently positioned curves independently.")]
    private const bool ReuseEquivalentSplines=true; // true checks equivalent local shapes for reuse; false uses exact-coordinate cache entries only.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.SplineCacheMegabytes","Positive disk conversion cache budget in MiB; oldest entries are evicted first.")]
    private const int SplineCacheMegabytes=256; // Positive MiB budget, clamped to 1-4096 for each SDK/cache revision.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DistanceIndexLeafSegments","Positive maximum number of native line-distance tests per spatial-index leaf.")]
    private const int DistanceIndexLeafSegments=16; // Positive leaf size, clamped to 1-256; geometry error tolerances remain unchanged.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.NativeProgressIntervalMilliseconds","Minimum milliseconds between same-stage native progress updates; zero disables throttling.")]
    private const int NativeProgressIntervalMilliseconds=100; // Nonnegative progress interval; phase changes and completion are always reported.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ConversionRestartDelayMilliseconds","Nonnegative debounce delay before geometry-setting edits restart background conversion.")]
    private const int ConversionRestartDelayMilliseconds=250; // Nonnegative milliseconds after the most recent geometry-setting change.
    private const int MaterialAssignmentVersion=1; // Supported document-local part-settings schema; newer schemas are rejected rather than guessed.
    private const int MaximumMaterialAssignmentCharacters=16384; // Positive JSON character limit when reading an assigned material/recipe.
    private const string MixedFacesSuffix=" [Mixed faces]"; // Stable cutting instruction for approved tables containing both face-up and face-down parts.
    private const string SplineCacheFolderName="SplineCache"; // Single per-user cache-directory component, independent of any drawing filename.
    private const int SessionFilenameLimit=128; // Positive maximum number of drawing-session filenames retained in memory; never persisted as defaults.
    private const string PatternSmithProcessName="PatternSmith"; // Vendor process name and filename stem of the Fixer project launcher.
    private const string FixerExecutableName="PatternSmith fixer.exe"; // Resident executable name in the installed Fixer package.
    private const string FixerBootstrapName="ExperimentalBootstrap.dll"; // Companion file that distinguishes the Fixer host from the vendor executable.
    private const string FixerStartupTaskPrefix="PatternSmith fixer logon "; // Current Fixer startup task prefix, followed by 16 uppercase hex digits of the user's SID hash.
    private const string FixerStartupTaskSource="PatternSmith fixer startup v1"; // Source tag identifying the registered Fixer startup task.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.WorkspaceGapInches","Nonnegative inches separating each table's patterns in the definition workspace; does not move any nested copy.")]
    private const double WorkspaceGapInches=12.0; // Nonnegative workspace-only gap in inches.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MappingDialogWidth","Positive mapping-dialog width in logical screen pixels.")]
    private const int MappingDialogWidth=740; // Positive logical pixels for the material/tool mapping dialog.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MappingDialogHeight","Positive mapping-dialog height in logical screen pixels; long mapping lists scroll.")]
    private const int MappingDialogHeight=520; // Positive logical pixels; the material/tool lists scroll rather than expanding the window.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MappingOverviewHeight","Positive logical-pixel height of the Rhino-to-PatternSmith material mapping overview.")]
    private const int MappingOverviewHeight=128; // Positive logical pixels; longer mapping lists scroll independently of the folder browser.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MappingNameColumnWidth","Positive logical-pixel width for individual material/tool names; the material mapping column combines two names and its folder allowance.")]
    private const int MappingNameColumnWidth=210; // Positive initial name-column width in logical screen pixels.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MappingGroupColumnWidth","Positive logical-pixel width reserved for folder paths in the combined material mapping column.")]
    private const int MappingGroupColumnWidth=180; // Positive folder-path contribution to the consolidated mapping-column width, in logical pixels.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MappingIdColumnWidth","Positive initial logical-pixel width for PatternSmith material IDs.")]
    private const int MappingIdColumnWidth=80; // Positive initial native-ID column width in logical screen pixels.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MappingWidthColumnWidth","Positive initial logical-pixel width for catalog material widths in inches.")]
    private const int MappingWidthColumnWidth=90; // Positive catalog-width column width in logical screen pixels.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.CustomMaterialSaturation","Saturation of randomly colored project-only materials, from zero through one.")]
    private const double CustomMaterialSaturation=0.65; // HSL saturation from zero through one; existing saved colors remain unchanged.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.CustomMaterialLightness","Lightness of randomly colored project-only materials, from zero through one.")]
    private const double CustomMaterialLightness=0.60; // HSL lightness from zero through one; existing saved colors remain unchanged.
    private const int MappingSpacing=8; // Logical screen pixels separating native mapping controls.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ProgressStatusHeight","Minimum status-bar message height in logical pixels; positive, grows for wrapped stage, findings and error messages.")]
    private const int ProgressStatusHeight=36; // Positive minimum logical-pixel height; longer messages can wrap without clipping.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ProgressTickMilliseconds","Positive milliseconds between elapsed-time display updates during native export.")]
    private const int ProgressTickMilliseconds=100; // Positive milliseconds; affects UI feedback, not geometry or native writer work.
    private const string NotchTreatmentDescription="Controls the edge segment between the ends of a V or Castle notch, including Open V and external variants. Only export copies change.\nKeep edge: Leave the segment in place.\nMove edge to split layer: Move that segment to the selected layer and export notches as curves.\nTrim edge: Remove the segment so the cut follows the notch."; // Shared export and vSettings tooltip; saved choices remain No, Split, and Trim.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepNotchTrim",NotchTreatmentDescription,OptionKeys="notch_trim")]
    private const NotchTrimMode DefaultPrepNotchTrim=NotchTrimMode.Trim; // No preserves contacts; Split relocates between-leg pieces; Trim omits them from copies.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepSplitLayer","PS-only Rhino layer path for between-leg pieces in Split mode.",OptionKeys="notch_split_layer")]
    private const string DefaultPrepSplitLayer="Reference"; // Full Rhino layer path; only temporary export copies use it.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepExplode","PS-only curve decomposition: No, SplitAtCorners or Full.",OptionKeys="explode")]
    private const vExportDXF.ExportExplodeMode DefaultPrepExplode=vExportDXF.ExportExplodeMode.Full; // No keeps curves; SplitAtCorners separates kinks; Full separates components.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepNotchJoin","True joins V/U notch geometry in PS export copies; false leaves notch components separate.",OptionKeys="notch_join")]
    private const bool DefaultPrepNotchJoin=true; // true joins eligible notch contacts; false preserves separate components.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultNativeEffects","On: keep verified seam allowances and notches editable in PatternSmith.\nOff: export their prepared curves.",OptionKeys="native_effects")]
    private const bool DefaultNativeEffects=false; // true tries native editable effects; false retains prepared curve export.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultForceSplineThinning","On: prioritize the spline error setting over editable seams.\nOff: try to keep matching allowances editable first.",OptionKeys="force_spline_thinning",ApplyOnNextUse=true)]
    private const bool DefaultForceSplineThinning=false; // True skips native allowance recipes with thinning enabled; false prioritizes verified native effects.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultBoxPerimeterFallback","On: use a Box nesting perimeter for a part if its Element perimeter fails. Prepared cut and plot paths are unchanged.\nOff: report the failed check and stop the export.",OptionKeys="box_perimeter_fallback")]
    private const bool DefaultBoxPerimeterFallback=false; // True enables project-only Box fallback; false reports the failed Element check.
    private const string EdgeNotchMoveDescription="On: move verified straight cut notches inward together only if the part fails the Element check. This leaves a gap at the edge.\nOff: keep the original notch positions. Only exported projects change."; // Shared checkbox and vSettings tooltip.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultMoveEdgeNotches",EdgeNotchMoveDescription,OptionKeys="move_edge_notches")]
    private const bool DefaultMoveEdgeNotches=false; // True allows a bounded move in project export; false preserves the prepared cut.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultEdgeNotchMoveLimitInches","Maximum inward movement of a straight cut notch, from 0 to 0.100 inches. Zero disables movement.",OptionKeys="edge_notch_move_limit")]
    private const double DefaultEdgeNotchMoveLimitInches=.020; // Inch limit for the opt-in adjustment, from zero through PatternSmithEdgeNotchMove.MaximumInches.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultOriginalWorkspaceLayout","On: use linked parts' original positions and orientation in the workspace and share matching copies.\nOff: arrange workspace patterns as they appear on the tables.",OptionKeys="original_workspace_layout",ApplyOnNextUse=true)]
    private const bool DefaultOriginalWorkspaceLayout=false; // True restores linked original workspace poses; false retains the table arrangement.
    private const int WorkspaceFitAnchorLimit=4; // Maximum number of longest placed curves tried as alignment anchors for a linked original.
    private const int WorkspaceFitCandidateLimit=16; // Maximum matching frames checked against the whole part for an ambiguous anchor.
    private const double WorkspaceFitChordFraction=.35; // Second normalized arc-length sample, strictly between zero and one for closed curves.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.OriginalWorkspaceHeaderGapInches","Gap between exported table-information labels, in inches.",ApplyOnNextUse=true)]
    private const double OriginalWorkspaceHeaderGapInches=2; // Nonnegative inches between table labels in the exported workspace.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.WorkspaceTablePreviews","On: show a reference-only nest preview beside the table information, sized from vNest's display dimensions and as tall as the label.\nOff: export only the information label.",OptionKeys=WorkspaceTablePreviewsKey,ApplyOnNextUse=true)]
    private const bool WorkspaceTablePreviews=PatternSmithTableInformationContract.DefaultPreviews; // true adds scaled previews to table labels; false exports labels only.
    private const string WorkspaceTablePreviewsKey="workspace_table_previews"; // Saved checkbox for reference-only workspace miniatures.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MaterialUsageYardsDecimals","Decimal places for yards in the exported material summary, from 0 to 3. Usage is rounded up at that precision.",ApplyOnNextUse=true)]
    private const int MaterialUsageYardsDecimals=PatternSmithUsagePrecision.DefaultYards; // Zero through three decimals, defaulting to tenths of a yard.
    private const double WorkspaceTitleReachFactor=1; // Maximum title gap above the linked parts, as a multiple of their larger XY span.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.NativeSeamEdgeTolerance","Maximum deviation in inches for the cut edge of a native seam. Zero uses the document tolerance. Notches and sew lines keep their usual checks.",OptionKeys="native_seam_edge_tolerance")]
    private const double NativeSeamEdgeTolerance=0; // Nonnegative inches; zero leaves the standard tolerance unchanged.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepTextBreak","True exports multiline text as separate rows; false preserves multiline entities.",OptionKeys="text_break")]
    private const bool DefaultPrepTextBreak=true; // true splits rows; false preserves multiline text.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepOptimize","True cleans temporary PS export copies; false skips optimization.",OptionKeys="optimize")]
    private const bool DefaultPrepOptimize=true; // true runs PS-owned cleanup settings; false skips cleanup.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepCleanupAction","PS-only cleanup findings action: Ask, Delete or Ignore.",OptionKeys="cleanup_action")]
    private const vCleanup.ExportCleanupAction DefaultPrepCleanupAction=vCleanup.ExportCleanupAction.Ask; // Ask reviews findings; Delete removes only copies; Ignore preserves findings.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepRemoveGrain","True omits grain guides from PS output; false includes them.",OptionKeys="remove_grain")]
    private const bool DefaultPrepRemoveGrain=true; // true removes export-copy guides; false retains them.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepMoveOrigin","True moves temporary PS export copies to the origin; false retains drawing coordinates.",OptionKeys="move_origin")]
    private const bool DefaultPrepMoveOrigin=true; // true applies export-only translation; false preserves source coordinates.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepEndTrim","PS-only touching non-cut endpoint shortening in model units; zero disables.",OptionKeys="end_trim")]
    private const double DefaultPrepEndTrim=0.02; // Nonnegative model-unit length; source curves are unchanged.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepShortThreshold","PS-only short-geometry threshold in model units; zero disables short detection.",OptionKeys="cleanup_threshold")]
    private const double DefaultPrepShortThreshold=0.02; // Nonnegative model-unit length.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepSimplify","True simplifies PS export copies before analysis; false keeps curve structure.",OptionKeys="cleanup_simplify")]
    private const bool DefaultPrepSimplify=true; // true simplifies copies; false preserves structure.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepOverlaps","True finds overlaps in PS export copies; false skips overlap detection.",OptionKeys="cleanup_overlaps")]
    private const bool DefaultPrepOverlaps=true; // true detects overlaps; false skips them.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepOverlapTolerance","PS-only overlap tolerance in model units; greater than zero.",OptionKeys="cleanup_tolerance")]
    private const double DefaultPrepOverlapTolerance=0.001; // Positive model-unit distance.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPrepOverlapSegments","True removes overlapping curve portions only; false removes chosen whole overlapping curves.",OptionKeys="cleanup_segments")]
    private const bool DefaultPrepOverlapSegments=true; // true splits overlapping portions on copies; false uses whole-curve cleanup.
    private const int MaximumToolIndex=31; // Zero-based native preset-index ceiling accepted in saved/exported mappings; never presented as a mount number.
    private static readonly string[] ToolProcesses=["Cut","Mark","Reference","Punch","Drill","Crease","Print","Inkjet","Notch"]; // Native processing roles; Inkjet is displayed as Dot Mark, never as a separate tool category.
    private static readonly string[] ToolCategories=["Marking","Cutting","Drilling","Creasing"]; // PatternSmith category display order; configured preset order is retained within each category.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ToolPickerMaximumHeight","Positive logical-pixel maximum height of the expanded PatternSmith tool tree; longer lists scroll.")]
    private const int ToolPickerMaximumHeight=360; // Positive logical pixels for a tool-picker popup; not the mapping window height.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ToolPickerRowHeight","Positive tool-row height in logical pixels; expands if needed to fit the text and swatch.")]
    private const int ToolPickerRowHeight=20; // Positive logical pixels per tool row, before any required content-fit expansion.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ToolPickerRowGap","Nonnegative vertical gap in logical pixels between tool rows, outside their hover and selection backgrounds.")]
    private const int ToolPickerRowGap=3; // Nonnegative logical pixels after each tool row; zero joins adjacent row backgrounds.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ToolPickerSwatchSize","Positive square tool-swatch size in logical pixels; rows retain a visible gap above and below it.")]
    private const int ToolPickerSwatchSize=14; // Positive logical pixels; row height expands to leave at least one pixel above and below.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ToolPickerSwatchBorder","Nonnegative logical-pixel border thickness around tool swatches; zero hides the border.")]
    private const double ToolPickerSwatchBorder=1; // Nonnegative logical pixels, limited to half the swatch size.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ToolPickerSwatchGap","Nonnegative logical-pixel spacing between a tool swatch and its name.")]
    private const int ToolPickerSwatchGap=6; // Nonnegative logical pixels between each color square and its label.
    private const double DisabledDropdownOpacity=.60; // Disabled dropdown opacity, from 0 (hidden) to 1 (unchanged), including custom text and swatches.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ToolPickerHoverColor","Full-row background color when hovering over an unselected tool; selected rows retain system selection colors.","#FFE8F2FC")]
    private static readonly Color ToolPickerHoverColor=Color.FromArgb(232,242,252); // ARGB hover color; alpha zero disables visible hover fill, without changing selection.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.ConfiguredToolsPath","Optional PatternSmith tools.xml path; empty reads the shared Autometrix Plotting configuration.")]
    private const string ConfiguredToolsPath=""; // Empty uses CommonApplicationData/Autometrix/Plotting/tools.xml; otherwise a full XML path.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.MaximumToolSettingsCharacters","Positive XML character limit for reading PatternSmith tool and plotter settings; range 1024 through 67108864.")]
    private const long MaximumToolSettingsCharacters=4194304; // Positive XML character limit for read-only tool and plotter settings.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.PreparationChoiceWidth","Positive preparation-dropdown width in logical screen pixels.")]
    private const int PreparationChoiceWidth=190; // Logical-pixel width of compact preparation dropdowns.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.PreparationNumberWidth","Positive preparation numeric-field width in logical screen pixels.")]
    private const int PreparationNumberWidth=110; // Logical-pixel width of preparation numeric inputs.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultFillSource","Off disables the fill; Material uses the mapped material color; Custom uses an explicit color.",OptionKeys=PatternFillKey+"|"+QuotaFillKey+"|"+CopyFillKey,ApplyOnNextUse=true)]
    private const PatternSmithFillSource DefaultFillSource=PatternSmithFillSource.Material; // Off, Material, or Custom for each fill.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultFillColor","ARGB color used when a fill is set to Custom.","#FFFFFFFF",OptionKeys=PatternFillKey+"_color|"+QuotaFillKey+"_color|"+CopyFillKey+"_color",ApplyOnNextUse=true)]
    private static readonly Color DefaultFillColor=Color.White; // Default opaque white; supports #AARRGGBB, including transparency.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultPatternAndCopyStripes","On: use slanted stripes.\nOff: use a solid fill.",OptionKeys=PatternFillKey+"_striped|"+CopyFillKey+"_striped",ApplyOnNextUse=true)]
    private const bool DefaultPatternAndCopyStripes=false; // True uses stripes; false uses solid Pattern and Copy fills.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultQuotaStripes","On: use slanted stripes.\nOff: use a solid fill.",OptionKeys=QuotaFillKey+"_striped",ApplyOnNextUse=true)]
    private const bool DefaultQuotaStripes=true; // True uses stripes; false uses a solid Quota fill.
    [CommandChoices("vExportPatternSmith",PatternFillKey+"|"+QuotaFillKey+"|"+CopyFillKey,false,"Off","Material","Custom")]
    private static readonly string[] FillSourceNames=CommandChoices.Values(typeof(vExportPatternSmith),nameof(FillSourceNames)); // Saved sources shared by the export and settings pickers.
    [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.DefaultProjectPlotOption","UseGlobal: inherit PatternSmith's global Plot Options.\nOn: enable the option for this project.\nOff: disable it for this project.",OptionKeys=ProjectPlotOptionKeys,ApplyOnNextUse=true)]
    [CommandChoices("vExportPatternSmith",ProjectPlotOptionKeys,false,"UseGlobal","On","Off")]
    private const ProjectPlotOption DefaultProjectPlotOption=ProjectPlotOption.UseGlobal; // UseGlobal omits the override; On and Off write explicit project settings.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.EtaMinimumProgressSamples","Positive distinct stage-progress samples required before extrapolating its measured rate.")]
    private const int EtaMinimumProgressSamples=3; // Distinct progress samples needed before estimating a stage from its measured rate.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.EtaMinimumElapsedSeconds","Positive elapsed stage seconds required before extrapolating its measured rate.")]
    private const double EtaMinimumElapsedSeconds=1; // Minimum measured stage seconds before extrapolating progress.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.EtaMinimumProgressFraction","Stage progress fraction required before extrapolation, greater than zero and less than one.")]
    private const double EtaMinimumProgressFraction=.05; // Minimum zero-to-one stage fraction before extrapolating its measured rate.
    [global::vTools.CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.EtaMaximumWorkloadScale","Maximum workload multiplier or divisor trusted from previous stage timings; one or greater.")]
    private const double EtaMaximumWorkloadScale=4; // Largest trusted workload multiplier or divisor for a previous successful stage timing.

    private const string PatternFillKey="pattern_fill",QuotaFillKey="quota_fill",CopyFillKey="copy_fill";
    private const string NestSourceObjectsKey="vNest.sourceObjects"; // vNest's saved JSON GUID inventory for the original of a placed part.
    private const string PlotReorderKey="plot_enable_reordering",PlotCommonLinesKey="plot_remove_common_lines",
      PlotMaterialEdgeKey="plot_omit_material_edge",PlotPerimetersLastKey="plot_cut_perimeters_last",
      PlotNotchesKey="plot_cut_notches_with_internals",PlotReversalKey="plot_allow_element_reversal";
    private const string ProjectPlotOptionKeys=PlotReorderKey+"|"+PlotCommonLinesKey+"|"+PlotMaterialEdgeKey+"|"+PlotPerimetersLastKey+"|"+PlotNotchesKey+"|"+PlotReversalKey;
    private static readonly Dictionary<uint,(string Drawing,string Output)> SessionFilenames=[];
    private enum PatternSmithTargetVersion {PatternSmith10And11,PatternSmith11,PatternSmith10Only}
    private enum ProjectPlotOption {UseGlobal,On,Off}
    internal enum ExistingFileAction {Cancel,Overwrite,Merge,Create}
    internal sealed record ExportDestination(string Path,ExistingFileAction Action);
    internal static ExportDestination? ResolveDestination(string path,Func<string,ExistingFileAction> decide)
    {
      var action=File.Exists(path)?decide(path):ExistingFileAction.Create;
      return action==ExistingFileAction.Cancel?null:new ExportDestination(path,action);
    }
    private static string ProjectFileHash(string path)
    {
      using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
      return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }
    private static string SessionOutputPath(RhinoDoc doc,string fallback)=>SessionFilenames.TryGetValue(doc.RuntimeSerialNumber,out var entry)&&
      entry.Drawing.Equals(doc.Path??"",StringComparison.OrdinalIgnoreCase)?entry.Output:fallback;
    private static void RememberSessionOutput(RhinoDoc doc,string output)
    {
      SessionFilenames[doc.RuntimeSerialNumber]=(doc.Path??"",output);
      while(SessionFilenames.Count>SessionFilenameLimit)SessionFilenames.Remove(SessionFilenames.Keys.First());
    }
    private sealed record ExportTable(int Group,Plane Plane,double Width,double Length,string Material,string Name,HashSet<Guid> Members,double Gap)
    {
      internal bool FaceDown {get;init;}=NestWorkflow.DefaultFaceDown;
      internal Guid SourceGroup {get;init;}
      internal Guid BorderId {get;init;}
      internal TablePlotOptions PlotOptions {get;init;}
    }
    private sealed record Tool(string Process,int Index,string? SourceLayer=null);
    private sealed record CurveConversionSettings(string Mode,double ThinError);
    private sealed record PartMaterial(string Name,double Width,double Gap);
    private sealed class PartMaterials
    {
      private readonly RhinoDoc _doc;
      private readonly Dictionary<string,PartMaterial?> _records=new(StringComparer.Ordinal);
      private readonly Dictionary<Guid,PartMaterial?> _objects=[];
      private readonly Dictionary<string,MaterialLibrary.MaterialPreset> _presets;
      internal PartMaterials(RhinoDoc doc)
      {
        _doc=doc;
        _presets=MaterialLibrary.LoadMaterialPresets().Concat(MaterialLibrary.LoadMaterialDrafts())
          .GroupBy(material=>material.Name,StringComparer.OrdinalIgnoreCase).ToDictionary(group=>group.Key,group=>group.Last(),StringComparer.OrdinalIgnoreCase);
      }
      internal PartMaterial? ForObjects(IEnumerable<Guid> ids)
      {
        var found=ids.Select(ForObject).Where(material=>material!=null)
          .DistinctBy(material=>(material!.Name.ToUpperInvariant(),material.Width,material.Gap)).ToArray();
        if(found.Length>1)throw new InvalidOperationException("A standalone export part contains conflicting saved material assignments; export its material parts separately.");
        return found.SingleOrDefault();
      }
      private PartMaterial? ForObject(Guid id)
      {
        if(_objects.TryGetValue(id,out var saved))return saved;
        if(_doc.Objects.FindId(id) is not {IsDeleted:false} obj)return null;
        string? key=(obj.Attributes.GetGroupList()??[]).Where(index=>_doc.Groups[index] is {IsDeleted:false})
          .OrderBy(index=>_doc.Groups.GroupObjectCount(index)).Select(index=>PartGroupData.GroupKey(_doc.Groups[index].Id))
          .FirstOrDefault(candidate=>!string.IsNullOrEmpty(_doc.Strings.GetValue(PartGroupData.NestSection,candidate)));
        string boundaryKey="boundary-"+id.ToString("N");
        if(key==null&&!string.IsNullOrEmpty(_doc.Strings.GetValue(PartGroupData.NestSection,boundaryKey)))key=boundaryKey;
        if(key==null&&obj.Attributes.GetUserString(PartGroupData.SourceSettingsKey) is {Length:>0} sourceKey)key=sourceKey;
        key??=boundaryKey;
        if(!_records.TryGetValue(key,out saved))
        {
          string? json=_doc.Strings.GetValue(PartGroupData.NestSection,key);
          if(!string.IsNullOrEmpty(json))
          {
            if(json.Length>MaximumMaterialAssignmentCharacters)throw new InvalidOperationException("Saved part material data is too large.");
            using var data=System.Text.Json.JsonDocument.Parse(json);var root=data.RootElement;
            if(root.TryGetProperty("Version",out var version)&&version.GetInt32()!=MaterialAssignmentVersion)
              throw new InvalidOperationException("The saved part material uses an unsupported settings version.");
            if(root.TryGetProperty("Material",out var name)&&name.ValueKind==System.Text.Json.JsonValueKind.String&&
              !string.IsNullOrWhiteSpace(name.GetString()))
            {
              string materialName=MaterialLibrary.MaterialPresetName(name.GetString()!);
              if(!_presets.TryGetValue(materialName,out var recipe)&&root.TryGetProperty("Recipe",out var stored)&&stored.ValueKind==System.Text.Json.JsonValueKind.Object)
                recipe=System.Text.Json.JsonSerializer.Deserialize<MaterialLibrary.MaterialPreset>(stored.GetRawText());
              double scale=RhinoMath.UnitScale(_doc.ModelUnitSystem,UnitSystem.Inches);
              bool valid=recipe!=null&&recipe.Name.Equals(materialName,StringComparison.OrdinalIgnoreCase)&&double.IsFinite(recipe.Width)&&recipe.Width>0&&double.IsFinite(recipe.Gap)&&recipe.Gap>=0;
              saved=new(materialName,valid?recipe!.Width*scale:Config(nameof(StandaloneMaterialWidthInches),StandaloneMaterialWidthInches),valid?recipe!.Gap*scale:0);
            }
          }
          _records[key]=saved;
        }
        return _objects[id]=saved;
      }
    }
    private static CurveConversionSettings ReadCurveConversionSettings()=>ToolsOptionStore.Read("vExportPatternSmith",section=>new CurveConversionSettings(
      ToolsOptionStore.TryGetString(section,"curve_mode",out var mode)?mode:Config(nameof(DefaultCurveMode),DefaultCurveMode),
      ToolsOptionStore.TryGetDouble(section,"curve_error",out double error)&&double.IsFinite(error)&&error>=0?error:Math.Max(0,Config(nameof(DefaultCurveErrorInches),DefaultCurveErrorInches))));
    private static string ToolProcessName(string process)=>process=="Inkjet"?"Dot Mark":process;
    private static void StyleDisabledDropdown(Eto.Forms.ListControl picker)
    {
      System.Windows.Controls.ComboBox? installed=null;
      void Install()
      {
        if(picker.ControlObject is not System.Windows.Controls.ComboBox combo||ReferenceEquals(combo,installed))return;
        var basis=combo.Style??combo.TryFindResource(typeof(System.Windows.Controls.ComboBox)) as System.Windows.Style;
        var style=new System.Windows.Style(combo.GetType(),basis);
        var disabled=new System.Windows.Trigger {Property=System.Windows.UIElement.IsEnabledProperty,Value=false};
        disabled.Setters.Add(new System.Windows.Setter(System.Windows.UIElement.OpacityProperty,DisabledDropdownOpacity));
        style.Triggers.Add(disabled);
        combo.Style=style;
        installed=combo;
      }
      picker.Load+=(_,_)=>Install();
      Install();
    }
    private sealed record ConfiguredTool(string Id,string Name,string Process,int Index,Eto.Drawing.Color? Color=null,string Mount="")
    {
      internal string Key=>Id.Length>0?Id:Process+":"+Index.ToString(CultureInfo.InvariantCulture);
      internal string Category=>Process switch {"Mark" or "Inkjet" or "Print"=>"Marking","Cut" or "Notch"=>"Cutting","Drill" or "Punch"=>"Drilling","Crease"=>"Creasing",_=>""};
      internal string MountName=>Process is "Cut" or "Notch" or "Punch" or "Crease"
        ?Mount switch {"Steered1"=>"Steer1","Steered2"=>"Steer2","Any"=>"Any",_=>Mount}:"";
      internal string Description=>ToolProcessName(Process)+(MountName.Length>0?" ["+MountName+"]":"");
      public override string ToString()=>Name;
    }
    private sealed record ConfiguredCutter(string Id,string Name,IReadOnlyList<ConfiguredTool> Tools);
    private sealed record ToolConfiguration(string Source,string Plotter,IReadOnlyList<ConfiguredTool> Tools,string Warning)
    {
      internal IReadOnlyList<ConfiguredCutter> Cutters {get;init;}=[];
      internal string? SelectedCutterId {get;init;}
      internal ConfiguredTool? DiamondLabelTool {get;init;}
    }
    private sealed class ToolPicker
    {
      internal readonly Eto.Forms.DropDown Choice;
      internal readonly Eto.Forms.Label Details=new(){Wrap=Eto.Forms.WrapMode.Word,VerticalAlignment=Eto.Forms.VerticalAlignment.Center};
      internal readonly System.Windows.Controls.TreeView Tree=new(){BorderThickness=new(0)};
      private IReadOnlyList<ConfiguredTool> _tools=[];
      private readonly Dictionary<string,System.Windows.Controls.TreeViewItem> _nodes=new(StringComparer.OrdinalIgnoreCase);
      private readonly Dictionary<System.Windows.Controls.TreeViewItem,(System.Windows.Controls.Border Row,System.Windows.Controls.ContentPresenter Header,double HeaderOffset)> _rowFrames=[];
      private readonly double _rowHeight,_rowGap,_swatchSize,_swatchBorder,_swatchGap;
      private readonly System.Windows.Media.Brush _hoverBrush;
      private System.Windows.Controls.ComboBox? _native;
      private bool _syncing,_updatingRows;
      internal ConfiguredTool? Selected=>_tools.FirstOrDefault(tool=>tool.Key.Equals(Choice.SelectedKey,StringComparison.OrdinalIgnoreCase));
      internal ToolPicker(IReadOnlyList<ConfiguredTool> tools,ConfiguredTool? selected,Func<Eto.Drawing.Color,Eto.Drawing.Bitmap> swatch)
      {
        _swatchSize=Math.Max(1,Config(nameof(ToolPickerSwatchSize),ToolPickerSwatchSize));
        _rowHeight=Math.Max(Math.Max(Tree.FontSize+2,_swatchSize+2),Config(nameof(ToolPickerRowHeight),ToolPickerRowHeight));
        _rowGap=Math.Max(0,Config(nameof(ToolPickerRowGap),ToolPickerRowGap));
        _swatchBorder=Math.Clamp(Config(nameof(ToolPickerSwatchBorder),ToolPickerSwatchBorder),0,_swatchSize/2);
        _swatchGap=Math.Max(0,Config(nameof(ToolPickerSwatchGap),ToolPickerSwatchGap));
        var hover=global::vTools.CommandDefaults.GetColor("vExportPatternSmith","vTools.Commands.vExportPatternSmith."+nameof(ToolPickerHoverColor),ToolPickerHoverColor);
        var hoverBrush=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(hover.A,hover.R,hover.G,hover.B));hoverBrush.Freeze();_hoverBrush=hoverBrush;
        Tree.HorizontalContentAlignment=System.Windows.HorizontalAlignment.Stretch;
        Choice=new(){Width=Config(nameof(MappingNameColumnWidth),MappingNameColumnWidth),ToolTip="Choose a configured PatternSmith tool. Categories are expanded; process and mount are shown beside the picker."};
        StyleDisabledDropdown(Choice);
        Choice.ItemImageBinding=Eto.Forms.Binding.Property<Eto.Forms.ImageListItem,Eto.Drawing.Image>(item=>item.Image!);
        Tree.PreviewMouseDown+=(_,e)=>
        {
          if(e.ChangedButton!=System.Windows.Input.MouseButton.Left)return;
          System.Windows.DependencyObject? source=e.OriginalSource as System.Windows.DependencyObject;
          while(source!=null&&source is not System.Windows.Controls.TreeViewItem)
            source=source is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
              ?System.Windows.Media.VisualTreeHelper.GetParent(source):System.Windows.LogicalTreeHelper.GetParent(source);
          if(source is System.Windows.Controls.TreeViewItem {Tag:ConfiguredTool tool}){Commit(tool);e.Handled=true;}
        };
        Tree.PreviewKeyDown+=(_,e)=>
        {
          if(e.Key==System.Windows.Input.Key.Enter&&Tree.SelectedItem is System.Windows.Controls.TreeViewItem {Tag:ConfiguredTool tool}){Commit(tool);e.Handled=true;}
          else if(e.Key==System.Windows.Input.Key.Escape&&_native!=null){_native.IsDropDownOpen=false;_native.Focus();e.Handled=true;}
        };
        Choice.Load+=(_,_)=>Install();Choice.SelectedIndexChanged+=(_,_)=>Refresh();
        SetTools(tools,selected,swatch);Install();
      }
      internal void SetTools(IReadOnlyList<ConfiguredTool> tools,ConfiguredTool? selected,Func<Eto.Drawing.Color,Eto.Drawing.Bitmap> swatch)
      {
        if(_native!=null)_native.IsDropDownOpen=false;
        _tools=tools;Choice.Items.Clear();Tree.Items.Clear();_nodes.Clear();_rowFrames.Clear();
        foreach(var tool in tools)Choice.Items.Add(new Eto.Forms.ImageListItem {Key=tool.Key,Text=tool.Name,Image=swatch(tool.Color??Eto.Drawing.Colors.Transparent)});
        foreach(string category in ToolCategories)
        {
          var entries=tools.Where(tool=>tool.Category==category).ToArray();if(entries.Length==0)continue;
          var branch=new System.Windows.Controls.TreeViewItem {Header=category,IsExpanded=true,FontWeight=System.Windows.FontWeights.SemiBold,HorizontalContentAlignment=System.Windows.HorizontalAlignment.Stretch};
          foreach(var tool in entries)branch.Items.Add(Node(tool));Tree.Items.Add(branch);
        }
        foreach(var tool in tools.Where(tool=>tool.Category.Length==0))Tree.Items.Add(Node(tool));
        Choice.SelectedIndex=-1;if(selected!=null)Choice.SelectedKey=selected.Key;Refresh();
      }
      private System.Windows.Controls.TreeViewItem Node(ConfiguredTool tool)
      {
        var header=new System.Windows.Controls.StackPanel {Orientation=System.Windows.Controls.Orientation.Horizontal,VerticalAlignment=System.Windows.VerticalAlignment.Center};
        var color=tool.Color??Eto.Drawing.Colors.Transparent;
        double verticalGap=(_rowHeight-_swatchSize)/2;
        header.Children.Add(new System.Windows.Controls.Border {Width=_swatchSize,Height=_swatchSize,Margin=new(0,verticalGap,_swatchGap,verticalGap),
          BorderThickness=new(_swatchBorder),BorderBrush=System.Windows.SystemColors.ControlDarkDarkBrush,
          Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)color.Ab,(byte)color.Rb,(byte)color.Gb,(byte)color.Bb))});
        header.Children.Add(new System.Windows.Controls.TextBlock {Text=tool.Name,VerticalAlignment=System.Windows.VerticalAlignment.Center});
        var node=new System.Windows.Controls.TreeViewItem {Header=header,Tag=tool,FontWeight=System.Windows.FontWeights.Normal,HorizontalContentAlignment=System.Windows.HorizontalAlignment.Stretch,Margin=new(0,0,0,_rowGap)};_nodes.Add(tool.Key,node);return node;
      }
      private void UpdateRows(object? sender,EventArgs e)
      {
        if(_updatingRows||Tree.ActualWidth<=0)return;_updatingRows=true;
        try
        {
          foreach(var node in _nodes.Values)
          {
            if(node.ActualHeight<=0||node.Header is not System.Windows.FrameworkElement header||header.ActualWidth<=0)continue;
            double indent=node.TranslatePoint(new System.Windows.Point(),Tree).X;
            if(!_rowFrames.TryGetValue(node,out var frame))
            {
              double headerOffset=header.TranslatePoint(new System.Windows.Point(),node).X;
              var row=new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.Border),"FullRow");
              row.SetBinding(System.Windows.Controls.Border.BackgroundProperty,new System.Windows.Data.Binding("Background"){RelativeSource=System.Windows.Data.RelativeSource.TemplatedParent});
              var content=new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.ContentPresenter),"RowHeader");
              content.SetValue(System.Windows.Controls.ContentPresenter.ContentSourceProperty,"Header");content.SetValue(System.Windows.FrameworkElement.HeightProperty,_rowHeight);row.AppendChild(content);
              var style=new System.Windows.Style(typeof(System.Windows.Controls.TreeViewItem));
              style.Setters.Add(new System.Windows.Setter(System.Windows.Controls.Control.TemplateProperty,new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.TreeViewItem)){VisualTree=row}));
              style.Setters.Add(new System.Windows.Setter(System.Windows.Controls.Control.BackgroundProperty,System.Windows.Media.Brushes.Transparent));
              var hover=new System.Windows.Trigger {Property=System.Windows.UIElement.IsMouseOverProperty,Value=true};
              hover.Setters.Add(new System.Windows.Setter(System.Windows.Controls.Control.BackgroundProperty,_hoverBrush));style.Triggers.Add(hover);
              var selected=new System.Windows.Trigger {Property=System.Windows.Controls.TreeViewItem.IsSelectedProperty,Value=true};
              selected.Setters.Add(new System.Windows.Setter(System.Windows.Controls.Control.BackgroundProperty,System.Windows.SystemColors.HighlightBrush));
              selected.Setters.Add(new System.Windows.Setter(System.Windows.Controls.Control.ForegroundProperty,System.Windows.SystemColors.HighlightTextBrush));style.Triggers.Add(selected);
              node.Style=style;node.ApplyTemplate();
              frame=((System.Windows.Controls.Border)node.Template.FindName("FullRow",node),(System.Windows.Controls.ContentPresenter)node.Template.FindName("RowHeader",node),headerOffset);
              _rowFrames.Add(node,frame);
            }
            // Preserve the theme's indentation while the feedback fills the full popup viewport.
            var backgroundMargin=new System.Windows.Thickness(-indent,0,0,0);
            var contentMargin=new System.Windows.Thickness(indent+frame.HeaderOffset,0,_swatchGap,0);
            if(frame.Row.Margin!=backgroundMargin)frame.Row.Margin=backgroundMargin;
            if(frame.Header.Margin!=contentMargin)frame.Header.Margin=contentMargin;
          }
        }
        finally{_updatingRows=false;}
      }
      private void Refresh()
      {
        Details.Text=Selected?.Description??(_tools.Count==0?"No compatible tools":"Choose a tool");
        if(_syncing)return;_syncing=true;
        try{foreach(var pair in _nodes)pair.Value.IsSelected=Selected?.Key==pair.Key;}finally{_syncing=false;}
      }
      private void Commit(ConfiguredTool tool)
      {Choice.SelectedKey=tool.Key;if(_native!=null){_native.IsDropDownOpen=false;_native.Focus();}}
      internal void Release()
      {
        if(_native!=null)_native.IsDropDownOpen=false;
        Tree.LayoutUpdated-=UpdateRows;Choice.ItemImageBinding=null;Choice.Items.Clear();Tree.Items.Clear();_nodes.Clear();_rowFrames.Clear();
      }
      private void Install()
      {
        if(Choice.ControlObject is not System.Windows.Controls.ComboBox combo||ReferenceEquals(_native,combo))return;
        _native=combo;combo.DropDownOpened+=(_,_)=>OpenTree();combo.DropDownClosed+=(_,_)=>Tree.LayoutUpdated-=UpdateRows;
      }
      private void OpenTree()
      {
        if(_native==null)return;_native.ApplyTemplate();
        if(_native.Template.FindName("PART_Popup",_native) is not System.Windows.Controls.Primitives.Popup popup)return;
        if(Tree.Parent is System.Windows.Controls.Border parent)parent.Child=null;
        var border=new System.Windows.Controls.Border {Child=Tree,Padding=new(MappingSpacing/2),BorderThickness=new(1),
          BorderBrush=System.Windows.SystemColors.ActiveBorderBrush,Background=System.Windows.SystemColors.WindowBrush,
          MinWidth=Math.Max(_native.ActualWidth,Config(nameof(MappingNameColumnWidth),MappingNameColumnWidth)),
          MaxHeight=Math.Max(MappingSpacing,Config(nameof(ToolPickerMaximumHeight),ToolPickerMaximumHeight))};
        popup.Child=border;
        Tree.LayoutUpdated-=UpdateRows;Tree.LayoutUpdated+=UpdateRows;
        foreach(var branch in Tree.Items.OfType<System.Windows.Controls.TreeViewItem>().Where(item=>item.Tag==null))branch.IsExpanded=true;
        Refresh();if(Selected is {} selected&&_nodes.TryGetValue(selected.Key,out var node)){node.BringIntoView();node.Focus();}else Tree.Focus();
      }
    }
    private sealed class ExportTimeEstimate
    {
      private static readonly object HistoryLock=new();
      private static readonly Dictionary<int,(double Seconds,double Units)> History=[];
      private readonly Dictionary<int,(double Seconds,double Units)> _baseline=[];
      private readonly Dictionary<int,(double Seconds,double Units)> _measured=[];
      private readonly double[] _units=new double[12];
      private int _stage=-1,_percent,_samples;
      private double _started;
      private bool _cleanup,_complete,_nativeWorkload;
      internal void Reset(double sources,bool cleanup)
      {
        _stage=-1;_samples=0;_complete=false;_nativeWorkload=false;_cleanup=cleanup;_measured.Clear();
        Array.Fill(_units,Math.Max(1,sources));_units[5]=1;
        lock(HistoryLock){_baseline.Clear();foreach(var pair in History)_baseline.Add(pair.Key,pair.Value);}
      }
      internal void SetNativeWorkload(XElement request)
      {
        double patterns=Math.Max(1,request.Elements("Table").Elements("Pattern").Count());
        double geometry=Math.Max(1,request.Descendants().Count()+request.Descendants("Text").Sum(text=>text.Value.Length));
        _units[4]=patterns;_units[6]=_units[8]=_units[9]=_units[11]=geometry;_units[7]=_units[10]=patterns;_nativeWorkload=true;
      }
      private static int Stage(string text)=>text switch
      {
        "Preparing export" or "Preparing notch and curve copies"=>0,
        "Checking export geometry"=>1,"Preparing curves and labels"=>2,"Building temporary export parts"=>3,
        _ when text.StartsWith("Preparing pattern ",StringComparison.Ordinal)=>4,
        "Preparing native materials and patterns"=>5,
        _ when text.StartsWith("Converting ",StringComparison.Ordinal)=>6,
        "Validating native project"=>7,"Rendering transparent preview"=>8,"Writing PatternSmith project"=>9,
        _ when text.StartsWith("Checking ",StringComparison.Ordinal)=>10,
        "Native project ready"=>11,_=>-1
      };
      internal void Observe(int percent,string text,double seconds)
      {
        int stage=Stage(text);
        if(percent>=100&&text=="Export complete")
        {
          if(_complete)return;FinishStage(seconds);_complete=true;
          lock(HistoryLock)foreach(var pair in _measured)History[pair.Key]=pair.Value;
          return;
        }
        if(stage<0)return;
        if(stage!=_stage){FinishStage(seconds);_stage=stage;_started=seconds;_samples=0;_percent=percent;}
        if(percent!=_percent){_samples++;_percent=percent;}
      }
      private void FinishStage(double seconds)
      {if(_stage>=0)_measured[_stage]=(Math.Max(0,seconds-_started),_units[_stage]);}
      private double? Expected(int stage)
      {
        if(stage>=5&&!_nativeWorkload)return null;
        if(!_baseline.TryGetValue(stage,out var previous))return null;
        double ratio=_units[stage]/Math.Max(1,previous.Units);
        double maximum=Math.Max(1,Config(nameof(EtaMaximumWorkloadScale),EtaMaximumWorkloadScale));
        return ratio<1/maximum||ratio>maximum?null:previous.Seconds*ratio;
      }
      internal string Remaining(double seconds)
      {
        if(_complete)return "0:00";
        if(_stage<0)return "Estimating";
        double elapsed=Math.Max(0,seconds-_started);
        // Conversion occupies only its own progress band; validation and I/O are timed independently.
        double fraction=_stage switch {4=>_percent/25d,6=>(_percent-28)/47d,10=>(_percent-89)/6d,_=>0};
        double? current=null;
        if(_samples>=Math.Max(1,Config(nameof(EtaMinimumProgressSamples),EtaMinimumProgressSamples))&&
          elapsed>=Math.Max(.001,Config(nameof(EtaMinimumElapsedSeconds),EtaMinimumElapsedSeconds))&&
          fraction>=Math.Clamp(Config(nameof(EtaMinimumProgressFraction),EtaMinimumProgressFraction),.001,.99))
          current=elapsed*(1-Math.Clamp(fraction,0,.99))/Math.Clamp(fraction,.01,.99);
        else if(Expected(_stage) is double expected&&elapsed<=expected)current=expected-elapsed;
        if(current==null)return "Estimating";
        double total=current.Value;
        for(int stage=_stage+1;stage<_units.Length;stage++)
        {
          if(stage==1&&!_cleanup)continue;
          if(Expected(stage) is not double future)return "Stage ~"+Duration(current.Value)+"; total estimating";
          total+=future;
        }
        return "~"+Duration(total);
      }
      private static string Duration(double seconds)
      {var duration=TimeSpan.FromSeconds(Math.Max(1,seconds));return (int)duration.TotalMinutes+":"+duration.Seconds.ToString("00",CultureInfo.InvariantCulture);}
    }
    private static ToolConfiguration ReadConfiguredTools(string? commonApplicationData=null)
    {
      string vendor=Path.Combine(commonApplicationData??Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Autometrix");
      string configured=Config(nameof(ConfiguredToolsPath),ConfiguredToolsPath);
      string path=Path.Combine(vendor,"Plotting","tools.xml");
      XDocument Read(string file)
      {
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        using var reader=XmlReader.Create(stream,new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=Math.Clamp(Config(nameof(MaximumToolSettingsCharacters),MaximumToolSettingsCharacters),1024,67108864)});
        return XDocument.Load(reader);
      }
      try
      {
        if(!string.IsNullOrWhiteSpace(configured))path=Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured));
        var document=Read(path);
        XNamespace ns="http://autometrix.com/xml/plotting",common="http://autometrix.com/xml",serialization="http://schemas.microsoft.com/2003/10/Serialization/";
        if(document.Root?.Name!=ns+"ToolCollection")throw new InvalidDataException("Expected PatternSmith ToolCollection XML.");
        var counts=new Dictionary<string,int>(StringComparer.Ordinal);var tools=new List<ConfiguredTool>();var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ConfiguredTool? diamondLabelTool=null;
        foreach(var element in document.Root.Elements(ns+"Tool"))
        {
          string process=(string?)element.Element(ns+"ProcessType")??"";
          int index=counts.GetValueOrDefault(process);counts[process]=index+1;
          if(!ToolProcesses.Contains(process,StringComparer.Ordinal)||index>MaximumToolIndex)continue;
          string id=(string?)element.Element(ns+"ID")??"",name=((string?)element.Element(ns+"Name"))?.Trim()??"";
          if(!Guid.TryParse(id,out _)||!ids.Add(id))throw new InvalidDataException("PatternSmith tool IDs are missing or duplicated.");
          var colorElement=element.Element(ns+"Color");
          if(colorElement?.Attribute(serialization+"Ref") is {} reference)colorElement=document.Descendants(ns+"Color").FirstOrDefault(color=>(string?)color.Attribute(serialization+"Id")==reference.Value);
          float Component(string name,float fallback)=>float.TryParse((string?)colorElement?.Element(common+name),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)&&float.IsFinite(value)?Math.Clamp(value,0,1):fallback;
          Eto.Drawing.Color? color=colorElement==null?null:new Eto.Drawing.ColorHSL(Component("Hue",0)*360,Component("Saturation",0),Component("Lightness",.5f),Component("Alpha",1)).ToColor();
          var tool=new ConfiguredTool(id,name.Length>0?name:ToolProcessName(process),process,index,color,((string?)element.Element(ns+"ToolMountConstraint"))?.Trim()??"");
          tools.Add(tool);
          if(diamondLabelTool==null&&process=="Mark"&&name.Equals(DiamondLabelToolName,StringComparison.OrdinalIgnoreCase))
          {
            var remap=element.Element(ns+"Remap");
            if(remap?.Attribute(serialization+"Ref") is {} target)
              remap=document.Descendants().FirstOrDefault(candidate=>(string?)candidate.Attribute(serialization+"Id")==target.Value);
            if((string?)remap?.Element(ns+"ProcessType")=="Reference")diamondLabelTool=tool;
          }
        }
        if(tools.Count==0)throw new InvalidDataException("No supported PatternSmith tools were found.");
        string? selected=null;
        var cutters=new List<ConfiguredCutter>();
        try
        {
          string settings=new[]{"PatternSmith11","PatternSmith10"}.Select(version=>Path.Combine(vendor,version,"user.settings")).FirstOrDefault(File.Exists)??"";
          if(settings.Length>0)selected=Read(settings).Descendants().FirstOrDefault(item=>item.Name.LocalName=="SelectedPlotter")?.Value.Trim();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or XmlException)
        {Log.Write(nameof(vExportPatternSmith),"selected cutter could not be read: {0}",ex.Message);}
        try
        {
          var cutterIds=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
          foreach(var device in Read(Path.Combine(vendor,"Plotting","Devices.xml")).Descendants(ns+"Plotter"))
          {
            string id=((string?)device.Element(ns+"Id"))?.Trim()??"";
            if(id.Length==0||!cutterIds.Add(id))continue;
            var connection=device.Element(ns+"Connection");var machine=device.Element(ns+"MachineInfo");
            string name=new[]{(string?)connection?.Element(ns+"Name"),(string?)machine?.Element(ns+"ProductName"),(string?)connection?.Element(ns+"OriginalName"),id}
              .First(value=>!string.IsNullOrWhiteSpace(value))!.Trim();
            cutters.Add(new(id,name,tools.Where(tool=>CutterSupportsTool(device,ns,tool)).ToArray()));
          }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or XmlException)
        {Log.Write(nameof(vExportPatternSmith),"configured cutters could not be read: {0}",ex.Message);}
        var active=cutters.FirstOrDefault(cutter=>string.Equals(cutter.Id,selected,StringComparison.OrdinalIgnoreCase))??cutters.FirstOrDefault();
        return new(path,active?.Name??"",tools,""){Cutters=cutters,SelectedCutterId=active?.Id,DiamondLabelTool=diamondLabelTool};
      }
      catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException or ArgumentException or NotSupportedException)
      {Log.Write(nameof(vExportPatternSmith),"configured tools unavailable: {0}",ex.Message);return new(path,"",[],"Configured PS tools unavailable; showing saved/default tools.");}
    }
    private static bool CutterSupportsTool(XElement device,XNamespace ns,ConfiguredTool tool)
    {
      var machine=device.Element(ns+"MachineInfo");
      var mounts=device.Element(ns+"MountPoints")?.Elements(ns+"MountPoint").ToArray();
      bool IsMount(XElement mount,string type)=>string.Equals((string?)mount.Element(ns+"MountPointType"),type,StringComparison.OrdinalIgnoreCase);
      int Heads(string type,string count)=>mounts?.Count(mount=>IsMount(mount,type))??
        (int.TryParse((string?)machine?.Element(ns+count),NumberStyles.Integer,CultureInfo.InvariantCulture,out var heads)?heads:int.MaxValue);
      bool Steered(int head)
      {
        var names=mounts?.Where(mount=>IsMount(mount,"Steering")).Select(mount=>((string?)mount.Element(ns+"Name"))?.Trim()).ToArray();
        if(names?.Any(name=>string.Equals(name,"Steered1",StringComparison.OrdinalIgnoreCase)||string.Equals(name,"Steered2",StringComparison.OrdinalIgnoreCase))==true)
          return names.Contains("Steered"+head.ToString(CultureInfo.InvariantCulture),StringComparer.OrdinalIgnoreCase);
        return Heads("Steering","SteeredHeadCount")>=head;
      }
      return tool.Process switch
      {
        "Mark"=>Heads("Marking","MarkingHeadCount")>0,
        "Inkjet"=>Heads("Marking","MarkingHeadCount")>0&&(!bool.TryParse((string?)machine?.Element(ns+"DotMarkUnlocked"),out bool dotMark)||dotMark),
        "Print"=>machine?.Element(ns+"TijIpAddress") is not {} printer||!string.IsNullOrWhiteSpace(printer.Value),
        "Drill"=>Heads("Drilling","DrillingHeadCount")>0,
        "Cut" or "Notch" or "Punch" or "Crease"=>tool.Mount.ToUpperInvariant() switch
        {"STEERED1"=>Steered(1),"STEERED2"=>Steered(2),_=>Heads("Steering","SteeredHeadCount")>0},
        _=>true
      };
    }
    private static string NormalizeProjectPath(string value)
    {
      if(string.IsNullOrWhiteSpace(value))throw new InvalidOperationException("Enter an export filename.");
      string full=Path.GetFullPath(Environment.ExpandEnvironmentVariables(value.Trim()));
      if(Path.GetExtension(full).Length==0)full+=".project";
      if(!Path.GetExtension(full).Equals(".project",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("The export filename must end in .project.");
      if(!Directory.Exists(Path.GetDirectoryName(full)))throw new InvalidOperationException("The export folder does not exist.");
      return full;
    }
    private static string[] RecentOutputPaths(JsonObject section)=>
      (section["recent_paths"] as JsonArray??[]).OfType<JsonValue>().Select(value=>value.TryGetValue<string>(out var path)?path:"")
        .Where(path=>!string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).Take(Math.Max(1,Config(nameof(RecentOutputLimit),RecentOutputLimit))).ToArray();
    private static void RememberOutputPath(JsonObject section,string destination)
    {
      int limit=Math.Max(1,Config(nameof(RecentOutputLimit),RecentOutputLimit));
      var paths=new[]{destination}.Concat(RecentOutputPaths(section)).Distinct(StringComparer.OrdinalIgnoreCase).Take(limit).ToArray();
      section["recent_paths"]=new JsonArray(paths.Select(path=>(JsonNode?)JsonValue.Create(path)).ToArray());
      section.Remove("last_output_by_document");
    }
    private static T Config<T>(string key,T factory)=>global::vTools.CommandDefaults.Get("vExportPatternSmith","vTools.Commands.vExportPatternSmith."+key,factory);
    private sealed record PreparationConfiguration(vExportDXF.ExportSettings Export,vCleanup.ExportGeometrySettings Geometry,bool NativeEffects,double SeamEdgeTolerance,
      bool OriginalWorkspaceLayout,bool ForceSplineThinning);
    private static PreparationConfiguration ReadPreparation()=>ToolsOptionStore.Read<PreparationConfiguration>("vExportPatternSmith",section=>
    {
      bool Flag(string key,string field,bool factory)=>ToolsOptionStore.TryGetBool(section,key,out var value)?value:Config(field,factory);
      double NumberOption(string key,string field,double factory,bool positive=false)
      {double value=ToolsOptionStore.TryGetDouble(section,key,out var saved)?saved:Config(field,factory);return double.IsFinite(value)&&(positive?value>0:value>=0)?value:factory;}
      T Choice<T>(string key,string field,T factory) where T:struct,Enum=>ToolsOptionStore.TryGetString(section,key,out var text)&&Enum.TryParse<T>(text,true,out var value)&&Enum.IsDefined(value)?value:Config(field,factory);
      string layer=ToolsOptionStore.TryGetString(section,"notch_split_layer",out var savedLayer)&&!string.IsNullOrWhiteSpace(savedLayer)?savedLayer:Config(nameof(DefaultPrepSplitLayer),DefaultPrepSplitLayer);
      return new(new(Choice("notch_trim",nameof(DefaultPrepNotchTrim),DefaultPrepNotchTrim),layer,
        Flag("notch_join",nameof(DefaultPrepNotchJoin),DefaultPrepNotchJoin),Flag("text_break",nameof(DefaultPrepTextBreak),DefaultPrepTextBreak),
        Flag("optimize",nameof(DefaultPrepOptimize),DefaultPrepOptimize),Choice("explode",nameof(DefaultPrepExplode),DefaultPrepExplode),
        Choice("cleanup_action",nameof(DefaultPrepCleanupAction),DefaultPrepCleanupAction),Flag("remove_grain",nameof(DefaultPrepRemoveGrain),DefaultPrepRemoveGrain),
        Flag("move_origin",nameof(DefaultPrepMoveOrigin),DefaultPrepMoveOrigin),NumberOption("end_trim",nameof(DefaultPrepEndTrim),DefaultPrepEndTrim)),
        new(NumberOption("cleanup_threshold",nameof(DefaultPrepShortThreshold),DefaultPrepShortThreshold),Flag("cleanup_simplify",nameof(DefaultPrepSimplify),DefaultPrepSimplify),
          Flag("cleanup_overlaps",nameof(DefaultPrepOverlaps),DefaultPrepOverlaps),NumberOption("cleanup_tolerance",nameof(DefaultPrepOverlapTolerance),DefaultPrepOverlapTolerance,true),
          Flag("cleanup_segments",nameof(DefaultPrepOverlapSegments),DefaultPrepOverlapSegments)),
        Flag("native_effects",nameof(DefaultNativeEffects),DefaultNativeEffects),NumberOption("native_seam_edge_tolerance",nameof(NativeSeamEdgeTolerance),NativeSeamEdgeTolerance),
        Flag("original_workspace_layout",nameof(DefaultOriginalWorkspaceLayout),DefaultOriginalWorkspaceLayout),
        Flag("force_spline_thinning",nameof(DefaultForceSplineThinning),DefaultForceSplineThinning));
    });
    private sealed class PreparationControls:Eto.Forms.Panel
    {
      private readonly Eto.Forms.CheckBox _optimize=new(){Text="Clean export copies"},_grain=new(){Text="Remove grain"},_origin=new(){Text="Move origin"},
        _join=new(){Text="Join notches"},_text=new(){Text="Split multiline text"},_simplify=new(){Text="Simplify curves"},_overlaps=new(){Text="Find overlaps"},_segments=new(){Text="Remove overlapping portions only"};
      private readonly Eto.Forms.CheckBox _nativeEffects=new(){Text="Native seams and notches",
        ToolTip="Keep matching seam allowances and notches editable in PatternSmith. Other effects keep their prepared curves."};
      private readonly Eto.Forms.CheckBox _forceSplineThinning=new(){Text="Prioritize thinning over editable seams",
        ToolTip="When Max error is above zero, export affected spline allowances and their notches as prepared curves. Independent native notches can still be editable."};
      private readonly Eto.Forms.CheckBox _boxPerimeterFallback=new(){Text="Use Box if Element perimeter fails",
        ToolTip="Use a rectangular nesting footprint only for a part that fails the Element check. Does not add a rectangular cut or move placed copies."};
      private readonly Eto.Forms.CheckBox _moveEdgeNotches=new(){Text="Move edge notches inward",ToolTip=EdgeNotchMoveDescription};
      private readonly Eto.Forms.NumericStepper _edgeNotchMoveLimit=new(){MinValue=0,MaxValue=PatternSmithEdgeNotchMove.MaximumInches,
        DecimalPlaces=CurveErrorDecimalPlaces,Increment=PatternSmithEdgeNotchMove.StepInches,
        ToolTip="Try smaller moves first, up to this distance in inches. Zero keeps the original cuts."};
      private readonly Eto.Forms.CheckBox _originalWorkspace=new(){Text="Original workspace layout",
        ToolTip="Use the original position and orientation of linked parts and share matching workspace patterns. Placed nests stay as drawn."};
      private readonly Eto.Forms.CheckBox _workspaceTablePreviews=new(){Text="Include table previews",
        ToolTip="On: add a reference-only miniature beside each table label.\nOff: keep only the label. The project thumbnail and native nests are unchanged."};
      private readonly Eto.Forms.DropDown _notches=new(){DataStore=new[]{"Keep edge","Move edge to split layer","Trim edge"}},_explode=new(){DataStore=Enum.GetNames<vExportDXF.ExportExplodeMode>()},
        _action=new(){DataStore=Enum.GetNames<vCleanup.ExportCleanupAction>()};
      private readonly Eto.Forms.DropDown _layer;
      private readonly string _layerFallback;
      private readonly bool _documentLayerPicker;
      private readonly Eto.Forms.NumericStepper _trim=new(){MinValue=0,MaxValue=double.MaxValue,DecimalPlaces=6},
        _short=new(){MinValue=0,MaxValue=double.MaxValue,DecimalPlaces=6},_tolerance=new(){MinValue=RhinoMath.ZeroTolerance,MaxValue=double.MaxValue,DecimalPlaces=6};
      private readonly Eto.Forms.NumericStepper _seamEdgeTolerance=new(){MinValue=0,MaxValue=double.MaxValue,DecimalPlaces=CurveErrorDecimalPlaces,Increment=CurveErrorIncrementInches};
      internal PreparationConfiguration Values=>new(new((NotchTrimMode)_notches.SelectedIndex,_documentLayerPicker?LayerSelector.GetDropDownValue(_layer,_layerFallback):_layer.SelectedKey??_layerFallback,_join.Checked==true,_text.Checked==true,
        _optimize.Checked==true,(vExportDXF.ExportExplodeMode)_explode.SelectedIndex,(vCleanup.ExportCleanupAction)_action.SelectedIndex,_grain.Checked==true,_origin.Checked==true,_trim.Value),
        new(_short.Value,_simplify.Checked==true,_overlaps.Checked==true,_tolerance.Value,_segments.Checked==true),_nativeEffects.Checked==true,_seamEdgeTolerance.Value,
        _originalWorkspace.Visible&&_originalWorkspace.Checked==true,_forceSplineThinning.Checked==true);
      internal event EventHandler? RemoveGrainChanged;
      internal bool BoxPerimeterFallback=>_boxPerimeterFallback.Visible&&_boxPerimeterFallback.Checked==true;
      internal double EdgeNotchMoveInches=>_moveEdgeNotches.Visible&&_moveEdgeNotches.Checked==true?_edgeNotchMoveLimit.Value:0;
      internal bool IncludeWorkspaceTablePreviews=>_workspaceTablePreviews.Checked==true;
      internal PreparationControls(RhinoDoc? doc=null,Eto.Forms.Control? curveType=null,Eto.Forms.Control? curveError=null,bool clipboard=false)
      {
        var settings=ReadPreparation();var own=settings.Export;var geometry=settings.Geometry;
        _boxPerimeterFallback.Visible=!clipboard;
        _originalWorkspace.Visible=!clipboard;_originalWorkspace.Checked=settings.OriginalWorkspaceLayout;
        _workspaceTablePreviews.Visible=!clipboard;
        _workspaceTablePreviews.Checked=ToolsOptionStore.Read("vExportPatternSmith",section=>
          ToolsOptionStore.TryGetBool(section,WorkspaceTablePreviewsKey,out var saved)?saved:Config(nameof(WorkspaceTablePreviews),WorkspaceTablePreviews));
        _boxPerimeterFallback.Checked=ToolsOptionStore.Read("vExportPatternSmith",section=>ToolsOptionStore.TryGetBool(section,"box_perimeter_fallback",out var saved)
          ?saved:Config(nameof(DefaultBoxPerimeterFallback),DefaultBoxPerimeterFallback));
        _moveEdgeNotches.Visible=!clipboard;
        _moveEdgeNotches.Checked=ToolsOptionStore.Read("vExportPatternSmith",section=>ToolsOptionStore.TryGetBool(section,"move_edge_notches",out var saved)
          ?saved:Config(nameof(DefaultMoveEdgeNotches),DefaultMoveEdgeNotches));
        _edgeNotchMoveLimit.Value=ToolsOptionStore.Read("vExportPatternSmith",section=>
        {
          double value=ToolsOptionStore.TryGetDouble(section,"edge_notch_move_limit",out var saved)?saved:
            Config(nameof(DefaultEdgeNotchMoveLimitInches),DefaultEdgeNotchMoveLimitInches);
          return double.IsFinite(value)?Math.Clamp(value,0,PatternSmithEdgeNotchMove.MaximumInches):DefaultEdgeNotchMoveLimitInches;
        });
        _nativeEffects.Checked=settings.NativeEffects;
        _forceSplineThinning.Checked=settings.ForceSplineThinning;
        _seamEdgeTolerance.Value=settings.SeamEdgeTolerance;
        _seamEdgeTolerance.ToolTip="Maximum cut-edge deviation in inches for an editable seam. Zero uses the document tolerance. It does not loosen the sew-line or notch checks.";
        _layerFallback=own.NotchSplitLayer;doc??=RhinoDoc.ActiveDoc;_documentLayerPicker=doc!=null;
        int choiceWidth=Math.Max(1,Config(nameof(PreparationChoiceWidth),PreparationChoiceWidth)),numberWidth=Math.Max(1,Config(nameof(PreparationNumberWidth),PreparationNumberWidth));
        if(doc!=null)_layer=LayerSelector.CreateDropDown(doc,own.NotchSplitLayer,width:choiceWidth);
        else
        {
          _layer=new Eto.Forms.DropDown {Width=choiceWidth};
          _layer.ItemImageBinding=Eto.Forms.Binding.Property<Eto.Forms.ImageListItem,Eto.Drawing.Image>(item=>item.Image!);
          _layer.Items.Add(new Eto.Forms.ImageListItem {Key=own.NotchSplitLayer,Text=own.NotchSplitLayer,Image=LayerSelector.CreateColorSwatch(Eto.Drawing.Colors.White)});_layer.SelectedIndex=0;
        }
        _optimize.Checked=own.Optimize;_grain.Checked=own.RemoveGrain;_origin.Checked=own.MoveOrigin;_join.Checked=own.NotchJoin;_text.Checked=own.TextBreak;
        _notches.SelectedIndex=(int)own.NotchTrim;_explode.SelectedIndex=(int)own.Explode;_action.SelectedIndex=(int)own.CleanupAction;_trim.Value=own.EndTrim;
        _short.Value=geometry.Threshold;_simplify.Checked=geometry.SimplifyCurves;_overlaps.Checked=geometry.FindOverlaps;_tolerance.Value=geometry.OverlapTolerance;_segments.Checked=geometry.OverlapSegments;
        _optimize.ToolTip="Clean temporary PS copies only; drawing geometry and DXF settings stay unchanged.";
        _grain.ToolTip="Omit open GRAIN-named or GRAIN-layer curves from this PS export.";
        _origin.ToolTip="Translate temporary copies to World origin; placed table coordinates are retained in PS nests.";
        _join.ToolTip="Join eligible V and Castle notch curves to the export edge they touch.";_text.ToolTip="Create a separate centered entity for each multiline text row.";
        _notches.ToolTip=NotchTreatmentDescription;
        _layer.ToolTip="Destination layer for the edge segment between the notch ends. Used only with Move edge to split layer.";_explode.ToolTip="No: preserve curves.\nSplitAtCorners: separate kinks.\nFull: separate components.";
        _action.ToolTip="Ask: review highlights on the originals.\nDelete: remove findings from export copies only.\nIgnore: retain findings in the export.";
        _trim.ToolTip="Model-unit distance removed from touching non-cut endpoints. Zero disables trimming.";
        _short.ToolTip="Maximum short-geometry length in model units. Zero disables short detection.";
        _tolerance.ToolTip="Positive overlap-comparison distance in model units.";_simplify.ToolTip="Simplify temporary curves before checking them.";
        _overlaps.ToolTip="Find overlapping curves, excluding table decorations and valid notch contacts.";_segments.ToolTip="Delete only overlapping portions rather than selected whole curves.";
        _grain.CheckedChanged+=(_,_)=>RemoveGrainChanged?.Invoke(this,EventArgs.Empty);
        foreach(var choice in new[]{_notches,_explode,_action})choice.Width=choiceWidth;
        foreach(var choice in new[]{_notches,_explode,_action,_layer})StyleDisabledDropdown(choice);
        if(curveType is Eto.Forms.ListControl dropdown)StyleDisabledDropdown(dropdown);
        foreach(var number in new[]{_trim,_short,_tolerance,_seamEdgeTolerance,_edgeNotchMoveLimit})number.Width=numberWidth;
        Eto.Forms.Control Row(string title,Eto.Forms.Control field,string? labelTip=null)=>new Eto.Forms.TableLayout {Spacing=new Eto.Drawing.Size(MappingSpacing,0),Rows={new Eto.Forms.TableRow(new Eto.Forms.Label {Text=title,Width=MappingNameColumnWidth,ToolTip=labelTip},field,new Eto.Forms.TableCell(null,true))}};
        Eto.Forms.GroupBox Section(string title,params Eto.Forms.Control[] controls)
        {
          var content=new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Vertical,HorizontalContentAlignment=Eto.Forms.HorizontalAlignment.Stretch,Spacing=MappingSpacing,Padding=MappingSpacing};
          foreach(var control in controls)content.Items.Add(control);
          return new Eto.Forms.GroupBox {Text=title,Content=content};
        }
        var geometryRows=new List<Eto.Forms.Control>();
        if(curveType!=null){curveType.Width=choiceWidth;geometryRows.Add(Row("Curve type",curveType));}
        if(curveError!=null){curveError.Width=numberWidth;geometryRows.Add(Row("Max error (in)",curveError));}
        if(!clipboard)geometryRows.Add(_boxPerimeterFallback);
        geometryRows.AddRange([_grain,_origin,_text,Row("Explode curves",_explode),Row("End trim (model units)",_trim)]);
        var notchRows=new List<Eto.Forms.Control> {_nativeEffects,_forceSplineThinning,Row("Seam edge tolerance (in)",_seamEdgeTolerance),
          Row("V / Castle notch treatment",_notches,NotchTreatmentDescription),Row("Split layer",_layer),_join};
        if(!clipboard)notchRows.AddRange([_moveEdgeNotches,Row("Max inward move (in)",_edgeNotchMoveLimit)]);
        var column=new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Vertical,HorizontalContentAlignment=Eto.Forms.HorizontalAlignment.Stretch,Spacing=MappingSpacing,Padding=MappingSpacing,
          Items={Section("Geometry",geometryRows.ToArray()),
            Section("Seams and notches",notchRows.ToArray()),
            Section("Cleanup",_optimize,_simplify,_overlaps,_segments,Row("Findings",_action),Row("Short threshold (model units)",_short),Row("Overlap tolerance (model units)",_tolerance))}};
        if(!clipboard)column.Items.Insert(0,new Eto.Forms.StackLayoutItem(Section("Workspace",_originalWorkspace,_workspaceTablePreviews)));
        void UpdateNotchControls()
        {
          var mode=(NotchTrimMode)_notches.SelectedIndex;
          _layer.Enabled=mode==NotchTrimMode.Split;
          _join.Enabled=mode!=NotchTrimMode.Trim || _nativeEffects.Checked!=true;
          _seamEdgeTolerance.Enabled=_nativeEffects.Checked==true;
          _forceSplineThinning.Enabled=_nativeEffects.Checked==true;
          _edgeNotchMoveLimit.Enabled=_moveEdgeNotches.Checked==true;
        }
        _notches.SelectedIndexChanged+=(_,_)=>UpdateNotchControls();
        _nativeEffects.CheckedChanged+=(_,_)=>UpdateNotchControls();
        _moveEdgeNotches.CheckedChanged+=(_,_)=>UpdateNotchControls();
        UpdateNotchControls();
        Content=new Eto.Forms.Scrollable {Content=column};
      }
      internal void Save(JsonObject section)
      {
        var current=Values;var own=current.Export;var geometry=current.Geometry;
        if(string.IsNullOrWhiteSpace(own.NotchSplitLayer))throw new InvalidOperationException("Choose a split layer.");
        section["notch_trim"]=own.NotchTrim.ToString();section["notch_split_layer"]=own.NotchSplitLayer;section["notch_join"]=own.NotchJoin;
        section["native_effects"]=current.NativeEffects;
        section["force_spline_thinning"]=current.ForceSplineThinning;
        if(_boxPerimeterFallback.Visible)section["box_perimeter_fallback"]=BoxPerimeterFallback;
        if(_moveEdgeNotches.Visible)
        {
          section["move_edge_notches"]=_moveEdgeNotches.Checked==true;
          section["edge_notch_move_limit"]=_edgeNotchMoveLimit.Value;
        }
        if(_originalWorkspace.Visible)section["original_workspace_layout"]=current.OriginalWorkspaceLayout;
        if(_workspaceTablePreviews.Visible)section[WorkspaceTablePreviewsKey]=IncludeWorkspaceTablePreviews;
        section["native_seam_edge_tolerance"]=current.SeamEdgeTolerance;
        section["text_break"]=own.TextBreak;section["optimize"]=own.Optimize;section["explode"]=own.Explode.ToString();section["cleanup_action"]=own.CleanupAction.ToString();
        section["remove_grain"]=own.RemoveGrain;section["move_origin"]=own.MoveOrigin;section["end_trim"]=own.EndTrim;
        section["cleanup_threshold"]=geometry.Threshold;section["cleanup_simplify"]=geometry.SimplifyCurves;section["cleanup_overlaps"]=geometry.FindOverlaps;
        section["cleanup_tolerance"]=geometry.OverlapTolerance;section["cleanup_segments"]=geometry.OverlapSegments;
      }
    }
    private sealed class FillControl
    {
      private readonly string _name,_key;
      private readonly Eto.Forms.DropDown _source=new(){ToolTip="Off: no fill.\nMaterial: use the mapped material color.\nCustom: use the chosen color."};
      private readonly Eto.Forms.ColorPicker _color=new(){AllowAlpha=true,ToolTip="Color and opacity for Custom color."};
      private readonly Eto.Forms.CheckBox _stripes=new(){Text="Stripes",ToolTip="Use slanted stripes instead of a solid fill."};
      private PatternSmithFillSource Source=>(PatternSmithFillSource)_source.SelectedIndex;
      private string ColorHex=>"#"+unchecked((uint)_color.Value.ToArgb()).ToString("X8",CultureInfo.InvariantCulture);

      internal FillControl(string name,string key,JsonObject saved,bool quota=false)
      {
        _name=name;_key=key;
        _source.DataStore=FillSourceNames.Select(value=>value=="Off"?value:value+" color").ToArray();
        StyleDisabledDropdown(_source);
        _source.Width=Math.Max(1,Config(nameof(PreparationNumberWidth),PreparationNumberWidth));
        var fallback=Config(nameof(DefaultFillSource),DefaultFillSource);
        _source.SelectedIndex=(int)(ToolsOptionStore.TryGetString(saved,key,out var source)&&Enum.TryParse<PatternSmithFillSource>(source,true,out var parsed)&&Enum.IsDefined(parsed)?parsed:fallback);
        var color=CommandDefaults.GetColor(nameof(vExportPatternSmith),"vTools.Commands.vExportPatternSmith."+nameof(DefaultFillColor),DefaultFillColor);
        if(ToolsOptionStore.TryGetString(saved,key+"_color",out var hex)&&hex.Length==9&&hex[0]=='#'&&
          uint.TryParse(hex.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var argb))
          color=Color.FromArgb(unchecked((int)argb));
        _color.Value=Eto.Drawing.Color.FromArgb(color.ToArgb());
        _stripes.Checked=ToolsOptionStore.TryGetBool(saved,key+"_striped",out var striped)?striped:
          quota?Config(nameof(DefaultQuotaStripes),DefaultQuotaStripes):Config(nameof(DefaultPatternAndCopyStripes),DefaultPatternAndCopyStripes);
        _source.SelectedIndexChanged+=(_,_)=>Update();
        Update();
      }
      private void Update()
      {
        _color.Enabled=Source==PatternSmithFillSource.Custom;
        _stripes.Enabled=Source!=PatternSmithFillSource.Off;
      }
      internal Eto.Forms.TableRow Row()=>new(new Eto.Forms.Label {Text=_name+" fill",VerticalAlignment=Eto.Forms.VerticalAlignment.Center},_source,
        _color,_stripes,new Eto.Forms.TableCell(null,true));
      internal XElement Request()=>new(_name,new XAttribute("source",Source),
        Source==PatternSmithFillSource.Off?null:new XAttribute("striped",_stripes.Checked==true),
        Source==PatternSmithFillSource.Custom?new XAttribute("color",ColorHex):null);
      internal void Save(JsonObject section)
      {
        section[_key]=Source.ToString();
        section[_key+"_color"]=ColorHex;
        section[_key+"_striped"]=_stripes.Checked==true;
      }
    }
    private sealed class PlotTableChoice(XElement request,Lazy<System.Windows.Media.ImageSource?> preview)
    {
      internal XElement Request {get;}=request;
      internal Guid SourceId {get;}=Guid.TryParse((string?)request.Attribute("sourceTable"),out var id)?id:Guid.Empty;
      public string Name=>(string)Request.Attribute("name")!;
      public System.Windows.Media.ImageSource? Preview=>preview.Value;
    }

    private static void InstallPlotTablePickerTemplate(Eto.Forms.DropDown picker,Eto.Drawing.Size size)
    {
      if(picker.ControlObject is not System.Windows.Controls.ComboBox native)return;
      var row=new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.DockPanel));
      var image=new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.Image),"TablePreview");
      image.SetValue(System.Windows.FrameworkElement.WidthProperty,(double)size.Width);
      image.SetValue(System.Windows.FrameworkElement.HeightProperty,(double)size.Height);
      double gap=NestTableThumbnail.RowGap/2.0;
      image.SetValue(System.Windows.FrameworkElement.MarginProperty,new System.Windows.Thickness(0,gap,MappingSpacing,gap));
      image.SetBinding(System.Windows.Controls.Image.SourceProperty,new System.Windows.Data.Binding(nameof(PlotTableChoice.Preview)));
      row.AppendChild(image);
      var caption=new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.TextBlock));
      caption.SetValue(System.Windows.FrameworkElement.VerticalAlignmentProperty,System.Windows.VerticalAlignment.Center);
      caption.SetValue(System.Windows.Controls.TextBlock.TextTrimmingProperty,System.Windows.TextTrimming.CharacterEllipsis);
      caption.SetBinding(System.Windows.Controls.TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(PlotTableChoice.Name)));
      row.AppendChild(caption);
      native.SetCurrentValue(System.Windows.Controls.ItemsControl.DisplayMemberPathProperty,string.Empty);
      System.Windows.Controls.TextSearch.SetTextPath(native,nameof(PlotTableChoice.Name));
      var items=new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.VirtualizingStackPanel));
      native.ItemsPanel=new System.Windows.Controls.ItemsPanelTemplate(items);
      System.Windows.Controls.ScrollViewer.SetCanContentScroll(native,true);
      System.Windows.Controls.VirtualizingPanel.SetIsVirtualizing(native,true);
      System.Windows.Controls.VirtualizingPanel.SetVirtualizationMode(native,System.Windows.Controls.VirtualizationMode.Recycling);
      native.ItemTemplate=new System.Windows.DataTemplate {VisualTree=row};

    }

    private sealed class ProjectPlotControls:Eto.Forms.Panel
    {
      private readonly (string Key,string Attribute,Eto.Forms.CheckBox Control)[] _options;
      private Guid _selectedTable,_hoveredTable;
      internal Guid HighlightedTable=>_hoveredTable==Guid.Empty?_selectedTable:_hoveredTable;
      internal event Action? TableHighlightChanged;
      private void HoverTable(Guid id)
      {
        Guid before=HighlightedTable;
        _hoveredTable=id;
        if(before!=HighlightedTable)TableHighlightChanged?.Invoke();
      }

      private readonly Dictionary<string,TablePlotOptions> _tableEdits=new(StringComparer.Ordinal);
      internal ProjectPlotControls(JsonObject saved,XElement initial,RhinoDoc? doc,IReadOnlyDictionary<Guid,ExportTable>? sourceTables)
      {
        var fallback=Config(nameof(DefaultProjectPlotOption),DefaultProjectPlotOption);
        (string,string,Eto.Forms.CheckBox) Option(string key,string attribute,string label,string tip)
        {
          var value=ToolsOptionStore.TryGetString(saved,key,out var text)&&Enum.TryParse<ProjectPlotOption>(text,true,out var parsed)&&Enum.IsDefined(parsed)?parsed:fallback;
          return (key,attribute,new Eto.Forms.CheckBox
          {
            Text=label,ThreeState=true,Checked=value==ProjectPlotOption.UseGlobal?null:value==ProjectPlotOption.On,
            ToolTip=tip+"\nDash: use PatternSmith's global setting.\nMerge keeps the destination project's plot options."
          });
        }
        _options=[
          Option(PlotReorderKey,PatternSmithProjectPlotContract.Reordering,"Enable reordering","On: let PatternSmith reorder elements for cutting.\nOff: disable reordering."),
          Option(PlotCommonLinesKey,PatternSmithProjectPlotContract.CommonLines,"Remove common lines","On: cut shared lines once.\nOff: retain each cut line."),
          Option(PlotMaterialEdgeKey,PatternSmithProjectPlotContract.MaterialEdge,"Don't cut lines on material edge","On: skip cuts along the material edge.\nOff: include them."),
          Option(PlotPerimetersLastKey,PatternSmithProjectPlotContract.PerimetersLast,"Cut perimeters last","On: cut perimeters last.\nOff: sort all elements together."),
          Option(PlotNotchesKey,PatternSmithProjectPlotContract.Notches,"Cut internal notches with internals","On: cut internal notches with other internal cuts.\nOff: cut them inline with perimeters."),
          Option(PlotReversalKey,PatternSmithProjectPlotContract.Reversal,"Allow element reversal","On: let PatternSmith reverse elements when sorting.\nOff: preserve their direction.")];
        var rows=new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Vertical,Padding=MappingSpacing,Spacing=MappingSpacing};
        foreach(var option in _options)rows.Items.Add(option.Control);
        var layout=new Eto.Forms.TableLayout {Padding=MappingSpacing,Spacing=new Eto.Drawing.Size(MappingSpacing,MappingSpacing),Rows={
          new Eto.Forms.TableRow(new Eto.Forms.GroupBox {Text="Project defaults",Content=rows})}};
        var size=NestTableThumbnail.PickerSize();
        var tables=initial.Elements("Table").Where(table=>table.Attribute("sourceTable")!=null).Select(table=>
        {
          var source=Guid.TryParse((string?)table.Attribute("sourceTable"),out var id)?sourceTables?.GetValueOrDefault(id):null;
          return new PlotTableChoice(table,new(()=>doc==null||source==null?null:
            NestTableThumbnail.Render(doc,source.Members.Select(doc.Objects.FindId).OfType<RhinoObject>(),source.Plane,size)));
        }).ToArray();
        if(tables.Length>0)
        {
          var picker=new Eto.Forms.DropDown {ItemTextBinding=Eto.Forms.Binding.Property<PlotTableChoice,string>(table=>table.Name),DataStore=tables,
            ToolTip="Hover over a table to highlight it in Rhino. Select it to edit overrides for this export."};
          InstallPlotTablePickerTemplate(picker,size);
          StyleDisabledDropdown(picker);
          NestTablePickerHover.WatchDropDown(picker,index=>HoverTable(index>=0&&index<tables.Length?tables[index].SourceId:Guid.Empty),flush:true);
          picker.SelectedIndex=0;
          var editor=new TablePlotOptions.Editor(choice=>StyleDisabledDropdown(choice));
          XElement Current()=>tables[picker.SelectedIndex].Request;
          void SelectTable()
          {
            var row=picker.SelectedIndex<0?null:Current();
            string? id=(string?)row?.Attribute("sourceTable");
            _selectedTable=picker.SelectedIndex<0?Guid.Empty:tables[picker.SelectedIndex].SourceId;
            editor.Bind(row==null||id==null?[]:[_tableEdits.GetValueOrDefault(id,TablePlotOptions.ReadRequest(row))]);
            TableHighlightChanged?.Invoke();
          }
          picker.SelectedIndexChanged+=(_,_)=>SelectTable();
          editor.Changed+=()=>
          {
            if(picker.SelectedIndex<0)return;
            var row=Current();var id=(string)row.Attribute("sourceTable")!;var saved=TablePlotOptions.ReadRequest(row);
            var next=editor.ApplyTo(saved);
            if(next==saved)_tableEdits.Remove(id);else _tableEdits[id]=next;
          };
          SelectTable();
          layout.Rows.Add(new Eto.Forms.TableRow(new Eto.Forms.GroupBox {Text="Table overrides",
            Content=new Eto.Forms.StackLayout {Padding=MappingSpacing,Spacing=MappingSpacing,
              HorizontalContentAlignment=Eto.Forms.HorizontalAlignment.Stretch,Items={picker,editor}}}));
        }
        layout.Rows.Add(new Eto.Forms.TableRow {ScaleHeight=true});
        Content=new Eto.Forms.Scrollable {Content=layout};
      }
      internal IReadOnlyDictionary<string,bool> Overrides=>_options.Where(option=>option.Control.Checked.HasValue)
        .ToDictionary(option=>option.Attribute,option=>option.Control.Checked!.Value,StringComparer.Ordinal);
      internal IEnumerable<object> TableFingerprint=>_tableEdits.OrderBy(pair=>pair.Key,StringComparer.Ordinal)
        .Select(pair=>new {pair.Key,pair.Value});
      internal void ApplyTables(XElement root)
      {
        foreach(var table in root.Elements("Table"))
          if((string?)table.Attribute("sourceTable") is {} id&&_tableEdits.TryGetValue(id,out var options))options.WriteRequest(table);
      }

      internal void Save(JsonObject section)
      {
        foreach(var option in _options)
          section[option.Key]=(option.Control.Checked switch {true=>ProjectPlotOption.On,false=>ProjectPlotOption.Off,_=>ProjectPlotOption.UseGlobal}).ToString();
      }
    }
    public override string EnglishName=>"vExportPatternSmith";
    protected override Result RunCommand(RhinoDoc doc,RunMode mode)=>RunWithWindow(doc,mode);

    private static XDocument PrepareRequest(RhinoDoc doc,IReadOnlyList<RhinoObject> sources,
      IReadOnlyList<vExportDXF.PreparedExportEntry> entries,Transform exportTranslation,bool removeGrain=false,
      Action<int,string>? report=null,CancellationToken cancellationToken=default,Func<string,bool>? approveMixedFaces=null,
      Action<string>? unsupportedNotice=null,PreparationConfiguration? preparation=null)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();var curveSettings=ReadCurveConversionSettings();
        if(doc.ModelUnitSystem is UnitSystem.None or UnitSystem.Unset or UnitSystem.CustomUnits)
          throw new InvalidOperationException("Set known standard document units before exporting a PatternSmith project.");
        double scale=RhinoMath.UnitScale(doc.ModelUnitSystem,UnitSystem.Inches);
        if(!double.IsFinite(scale)||scale<=0)throw new InvalidOperationException("Could not convert document units to inches.");
        if(!exportTranslation.TryGetInverse(out var restoreTranslation))throw new InvalidOperationException("Could not restore the prepared export coordinates.");
        double tolerance=Math.Max(doc.ModelAbsoluteTolerance,RhinoMath.ZeroTolerance)*scale;
        var selected=sources.Select(obj=>obj.Id).ToHashSet();
        var tables=ReadTables(doc,selected);
        int configuredWorkers=Config(nameof(CurveConversionWorkers),CurveConversionWorkers);
        int workers=configuredWorkers==0?Math.Min(Math.Max(1,Environment.ProcessorCount-1),Math.Clamp(Config(nameof(AutomaticCurveWorkerLimit),AutomaticCurveWorkerLimit),1,32)):Math.Clamp(configuredWorkers,1,32);
        var root=new XElement("PatternSmithRequest",new XAttribute("units","inches"),new XAttribute("conversionWorkers",workers),new XAttribute("workspaceGap",Number(Math.Max(0,global::vTools.CommandDefaults.Get("vExportPatternSmith","vTools.Commands.vExportPatternSmith.WorkspaceGapInches",WorkspaceGapInches)))),
          new XAttribute("reuseEquivalentSplines",Config(nameof(ReuseEquivalentSplines),ReuseEquivalentSplines)),new XAttribute("splineCacheMegabytes",Math.Clamp(Config(nameof(SplineCacheMegabytes),SplineCacheMegabytes),1,4096)),
          new XAttribute("distanceIndexLeafSegments",Math.Clamp(Config(nameof(DistanceIndexLeafSegments),DistanceIndexLeafSegments),1,256)),new XAttribute("progressIntervalMilliseconds",Math.Max(0,Config(nameof(NativeProgressIntervalMilliseconds),NativeProgressIntervalMilliseconds))));
        if(Config(nameof(CacheSplineConversions),CacheSplineConversions))root.SetAttributeValue("splineCacheDirectory",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),RuntimeFolderName,BuilderFolderName,SplineCacheFolderName));
        if(preparation is {NativeEffects:true,SeamEdgeTolerance:>0})root.SetAttributeValue("nativeSeamEdgeTolerance",Number(preparation.SeamEdgeTolerance));
        if(preparation is {NativeEffects:true,ForceSplineThinning:true})root.SetAttributeValue("forceSplineThinning",true);
        bool originalWorkspace=preparation?.OriginalWorkspaceLayout==true;
        if(originalWorkspace)
        {
          root.SetAttributeValue("workspaceMatchTolerance",Number(tolerance));
        }
        var materials=new PartMaterials(doc);var tableElements=new Dictionary<string,XElement>(StringComparer.OrdinalIgnoreCase);
        var ignored=new Dictionary<string,int>(StringComparer.Ordinal);
        void Ignore(string type)=>ignored[type]=ignored.GetValueOrDefault(type)+1;
        entries=entries.Select(entry=>entry with {SourceIds=entry.SourceIds.Where(id=>doc.Objects.FindId(id) is {} obj&&InspectExportObject(doc,obj,0,null)).ToArray()}).ToArray();
        var titleAnnotations=entries.Where(entry=>IsTitleAnnotation(doc,entry.SourceIds)).ToHashSet();
        var noteAnnotations=entries.Where(entry=>entry.SourceIds.Length>0&&entry.SourceIds.All(id=>doc.Objects.FindId(id) is {} obj&&(IsTitleObject(obj)||IsDimensionAnnotation(obj)))).ToHashSet();
        var savedFaces=new Dictionary<Guid,bool>();
        bool CuttingSide(Guid id)
        {
          if(savedFaces.TryGetValue(id,out bool saved))return saved;
          return savedFaces[id]=doc.Objects.FindId(id) is {} obj&&PartGroupData.ReadFaceDown(doc,obj);
        }
        var tableFaces=tables.ToDictionary(table=>table.Group,_=>new List<bool>());
        var tableByMember=new Dictionary<Guid,List<ExportTable>>();
        foreach(var table in tables)
          foreach(var id in table.Members)
          {
            if(!tableByMember.TryGetValue(id,out var owners))tableByMember[id]=owners=[];
            owners.Add(table);
          }
        var entryTables=new ExportTable?[entries.Count];
        var ambiguousEntries=new bool[entries.Count];
        for(int i=0;i<entries.Count;i++)
        {
          cancellationToken.ThrowIfCancellationRequested();
          var entry=entries[i];
          bool countSide=!entry.TableAnnotation&&!noteAnnotations.Contains(entry);
          foreach(var id in entry.SourceIds)
          {
            if(!tableByMember.TryGetValue(id,out var owners))continue;
            foreach(var owner in owners)
            {
              entryTables[i]??=owner;
              if(entryTables[i]!.Group!=owner.Group)ambiguousEntries[i]=true;
              if(!countSide)continue;
              var side=CuttingSide(id);
              var tableOrients=tableFaces[owner.Group];
              if(!tableOrients.Contains(side))tableOrients.Add(side);
            }
          }
        }
        var tableSides=tableFaces.ToDictionary(pair=>pair.Key,pair=>pair.Value.ToArray());
        var indexingMilliseconds=clock.Elapsed.TotalMilliseconds;
        var approvedTables=new HashSet<int>();
        int number=0;
        for(int i=0;i<entries.Count;i++)
        {
          var entry=entries[i];
          cancellationToken.ThrowIfCancellationRequested();
          report?.Invoke(number*100/Math.Max(1,entries.Count),"Preparing pattern "+(number+1)+" / "+entries.Count);
          if(doc.Objects.FindId(entry.Id) is not {IsDeleted:false} prepared)
            throw new InvalidOperationException("A prepared export object is no longer available.");
          if(ambiguousEntries[i])throw new InvalidOperationException("A prepared part belongs to more than one vNest table.");
          ExportTable? table=entryTables[i];
          if(table!=null&&entry.SourceIds.Any(id=>selected.Contains(id)&&!table.Members.Contains(id)))
            throw new InvalidOperationException("A prepared part mixes table-owned and standalone objects.");
          bool title=titleAnnotations.Contains(entry),note=noteAnnotations.Contains(entry)&&!title,annotation=entry.TableAnnotation||title||note;
          var assigned=table==null&&!annotation?materials.ForObjects(entry.SourceIds):null;
          var faces=annotation?[]:entry.SourceIds.Select(CuttingSide).Distinct().ToArray();
          if(faces.Length>1)throw new InvalidOperationException("An export part contains conflicting face-up and face-down settings.");
          bool faceDown=faces.FirstOrDefault();
          var sides=table==null?faces:tableSides[table.Group];
          string? tableName=table==null?null:sides.Length>1?NestWorkflow.CuttingTableName(table.Name,false)+MixedFacesSuffix:
            NestWorkflow.CuttingTableName(table.Name,sides.FirstOrDefault(table.FaceDown));
          if(table!=null&&!annotation&&sides.Length>1&&approvedTables.Add(table.Group))
          {
            if(approveMixedFaces==null)throw new InvalidOperationException("Approval is required to export table '"+table.Name+"' with mixed face-up and face-down parts.");
            if(!approveMixedFaces(table.Name))throw new OperationCanceledException("Mixed cutting-side export was not approved.");
          }
          string? material=table?.Material??assigned?.Name;
          string key=table!=null?"table-"+table.Group:assigned==null?"unassigned|"+faceDown:"material-"+material+"|"+Number(assigned.Width)+"|"+Number(assigned.Gap)+"|"+faceDown;
          if(!tableElements.TryGetValue(key,out var element))
          {
            element=new XElement("Table",new XAttribute("id","t"+tableElements.Count),
              new XAttribute("name",tableName??NestWorkflow.CuttingTableName(Config(nameof(StandaloneTableName),StandaloneTableName),faceDown)),
              new XAttribute("materialAssigned",material!=null),material==null?null:new XAttribute("material",material),
              new XAttribute("width",Number(table==null?assigned?.Width??Config(nameof(StandaloneMaterialWidthInches),StandaloneMaterialWidthInches):table.Width*scale)),
              new XAttribute("length",Number(table==null?Config(nameof(StandaloneMaterialLengthInches),StandaloneMaterialLengthInches):table.Length*scale)),
              new XAttribute("populated",table!=null?"true":"false"));
            var workspaceOrigin=table?.Plane.Origin??Point3d.Origin;
            // Apply the shared origin shift to the workspace only; nested copy coordinates stay table-local.
            workspaceOrigin.Transform(exportTranslation);
            if(table!=null&&Math.Abs(table.Plane.Normal*Vector3d.ZAxis-1)>RotationMetadataTolerance)
              throw new InvalidOperationException("Preserving PatternSmith workspace placement requires tables in the world XY plane.");
            element.SetAttributeValue("workspaceX",Number(workspaceOrigin.X*scale));element.SetAttributeValue("workspaceY",Number(workspaceOrigin.Y*scale));
            element.SetAttributeValue("workspaceRotation",Number(table==null?0:Math.Atan2(table.Plane.XAxis.Y,table.Plane.XAxis.X)));
            if(table!=null)
            {
              element.SetAttributeValue("copySpacingOverride",Number(table.Gap*scale));
              WriteTableSource(element,table);
            }
            else if(assigned!=null)element.SetAttributeValue("copySpacingOverride",Number(assigned.Gap));
            root.Add(element);tableElements[key]=element;
          }
          Transform transform=Transform.Scale(Point3d.Origin,scale)*(table==null?Transform.Identity:Transform.PlaneToPlane(table.Plane,Plane.WorldXY))*restoreTranslation;
          var label=annotation?null:NestWorkflow.PartLabelName(doc,entry.SourceIds.Select(doc.Objects.FindId)
            .OfType<RhinoObject>().Where(obj=>!obj.IsDeleted).Select(obj=>(obj.Geometry,obj.Attributes)),Plane.WorldXY);
          var pattern=new XElement("Pattern",new XAttribute("id","p"+(++number)),
            new XAttribute("name",entry.TableAnnotation?(tableName??"Table")+PatternSmithTableInformationContract.NameSuffix:title?TitleName(doc,entry):PartName(doc,entry,number,label)),new XAttribute("perimeter",note?"Box":annotation?TableAnnotationPerimeter:"Auto"),
            new XAttribute("annotation",annotation?"true":"false"),
            new XAttribute("materialAssigned",!annotation&&material!=null),
            new XAttribute("enforceMaterial",!annotation&&(table!=null||assigned!=null)));
          pattern.SetAttributeValue("faceDown",faceDown);
          if(entry.TableAnnotation)
          {
            pattern.SetAttributeValue("fitAnnotation",true);
            pattern.SetAttributeValue("minimumLabelHeight",Number(Math.Max(0,Config(nameof(MinimumTableLabelTextHeightInches),MinimumTableLabelTextHeightInches))));
          }
          else if(title)pattern.SetAttributeValue("fitTitle",true);
          if(table!=null&&!annotation)pattern.SetAttributeValue("sourceRotation",Number(NestedSourceRotation(doc,entry.SourceIds)));
          if(!annotation)
          {
            pattern.SetAttributeValue("previewLabel",label??"");
            var enforcement=entry.SourceIds.Select(id=>doc.Objects.FindId(id)?.Attributes.GetUserString(PatternSmithPartContract.MaterialEnforcedKey))
              .Where(value=>!string.IsNullOrEmpty(value)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(assigned!=null&&enforcement.Length==1&&bool.TryParse(enforcement[0],out bool enforce))
              pattern.SetAttributeValue("enforceMaterial",enforce);
            var partState=NestWorkflow.ExportPatternSmithPartState(doc,entry.SourceIds,table?.Group??-1,scale) with {CuttingFaceDown=faceDown};
            var settings=partState.Settings;
            pattern.SetAttributeValue("partState",System.Text.Json.JsonSerializer.Serialize(partState));
            if(table!=null&&(settings?.Overcut??entry.SourceIds.Any(id=>doc.Objects.FindId(id) is {} obj&&NestWorkflow.IsOvercutMarked(obj.Attributes))))
              pattern.SetAttributeValue("overcut",true);
            pattern.SetAttributeValue("copies",settings?.Copies??NestWorkflow.ConfiguredDefaultCopies);
            if(NestWorkflow.PatternSmithRotationStep(settings) is {} step)pattern.SetAttributeValue("rotationStep",Number(RhinoMath.ToRadians(step)));
            if(table!=null&&NestedSourceFlipped(doc,entry.SourceIds))pattern.SetAttributeValue("sourceFlipped",true);
          }
          bool nativeEffects=preparation?.NativeEffects==true && !annotation && (bool?)pattern.Attribute("sourceFlipped")!=true;
          if(nativeEffects&&preparation!.Export.NotchTrim!=NotchTrimMode.Split)pattern.SetAttributeValue("nativeEdgeSlitTolerance",Number(tolerance));
          string? tableLabelFont=entry.TableAnnotation?ConfiguredTableLabelFont():null;
          foreach(var entity in SerializeObject(doc,prepared,transform,tolerance,0,null,annotation,removeGrain,curveSettings,Ignore,tableLabelFont,nativeEffects,titleFont:title))
          {
            if(annotation&&!note&&entity.Name.LocalName is not ("Text" or "Point"))entity.SetAttributeValue("excludeFromPerimeter",false);
            if(entry.TableAnnotation&&table!=null&&entity.Name.LocalName=="Text"&&entity.Value.Equals(table.Name,StringComparison.OrdinalIgnoreCase))entity.Value=tableName!;
            pattern.Add(entity);
          }
          if(nativeEffects) AddNativeEffectCandidates(doc,pattern,entry.SourceIds,transform*exportTranslation,scale,tolerance,
            preparation!.Export.NotchTrim,curveSettings);
          if(title&&!entry.SourceIds.Select(doc.Objects.FindId).Any(obj=>obj!=null&&vTitle.IsTitleFrame(obj))) {
            foreach(var source in entry.SourceIds.Select(doc.Objects.FindId).Where(obj=>obj?.Geometry is TextEntity)) {
              using var frame=vTitle.CreateFrameForTitlePreview(source!, (TextEntity)source!.Geometry);
              if(frame==null||!frame.Transform(transform))throw new InvalidOperationException("Could not frame an exported title.");
              foreach(var entity in SerializeCurve(frame,new("Reference",PrimaryToolIndex),tolerance,curveSettings)) {
                entity.SetAttributeValue("excludeFromPerimeter",false);pattern.Add(entity);
              }
            }
          }
          if(!pattern.HasElements)continue;
          if(originalWorkspace&&!annotation)
          {
            if(table==null)pattern.SetAttributeValue("workspaceSource",WorkspaceSourceKey(
              entry.SourceIds.Where(id=>!removeGrain||doc.Objects.FindId(id) is {} obj&&!vExportDXF.IsExportGrain(doc,obj))));
            else
              SetOriginalWorkspacePose(doc,pattern,table,entry.SourceIds,exportTranslation,scale,removeGrain);
          }
          element.Add(pattern);
        }
        foreach(var empty in root.Elements("Table").Where(table=>!table.Elements("Pattern").Any()).ToArray())empty.Remove();
        unsupportedNotice?.Invoke(UnsupportedMessage(ignored));
        if(!root.Elements("Table").Any())throw new InvalidOperationException("No supported geometry remains; nothing was exported.");
        OrderRequestTables(root);Log.Write(nameof(vExportPatternSmith),"prepared request patterns={0} elapsedMs={1:F1} workers={2} setupAndIndexMs={3:F1}",number,clock.Elapsed.TotalMilliseconds,workers,indexingMilliseconds);return new XDocument(root);
    }
    private static string WorkspaceSourceKey(IEnumerable<Guid> ids)=>string.Join(";",ids.Distinct().Order().Select(id=>id.ToString("N")));
    private static Guid[] ReadWorkspaceSourceIds(string inventory)
    {
      try{return System.Text.Json.JsonSerializer.Deserialize<Guid[]>(inventory)??[];}
      catch(System.Text.Json.JsonException){return [];}
    }
    private static IEnumerable<RhinoObject> LinkedWorkspaceOriginals(RhinoDoc doc,IEnumerable<RhinoObject> parts)=>
      parts.Select(part=>part.Attributes.GetUserString(NestSourceObjectsKey)).OfType<string>().Distinct(StringComparer.Ordinal)
        .SelectMany(ReadWorkspaceSourceIds).Distinct().Select(doc.Objects.FindId).OfType<RhinoObject>()
        .Where(obj=>!obj.IsDeleted&&obj.Attributes.GetUserString(NestSourceObjectsKey)==null);
    private static RhinoObject[] IncludeWorkspaceAnnotations(RhinoDoc doc,RhinoObject[] targets)
    {
      var result=targets.ToDictionary(obj=>obj.Id);
      var tables=ReadTables(doc,result.Keys.ToHashSet());
      foreach(var id in tables.SelectMany(table=>table.Members).Distinct())
        if(doc.Objects.FindId(id) is {IsDeleted:false} obj&&obj.Attributes.GetUserString(NestTableMetadata.RoleKey) is
          NestTableMetadata.BorderRole or NestTableMetadata.LabelRole or NestTableMetadata.LabelFrameRole or NestTableMetadata.LabelDividerRole)
          result.TryAdd(id,obj);
      var contexts=new List<BoundingBox>();
      void AddTitleContext(IEnumerable<RhinoObject> objects)
      {
        var bounds=BoundingBox.Empty;
        foreach(var obj in objects)
          if(!IsTitleObject(obj)&&!IsDimensionAnnotation(obj)&&!NestTableMetadata.IsTableStructure(doc,obj)&&
            SupportedExportGeometry(obj.Geometry))
            bounds.Union(obj.Geometry.GetBoundingBox(true));
        if(bounds.IsValid)contexts.Add(bounds);
      }
      var placedIds=tables.SelectMany(table=>table.Members).ToHashSet();
      AddTitleContext(targets.Where(obj=>!placedIds.Contains(obj.Id)));
      AddTitleContext(LinkedWorkspaceOriginals(doc,targets));
      foreach(var table in tables)
      {
        var placed=targets.Where(obj=>table.Members.Contains(obj.Id)).ToArray();
        if(!LinkedWorkspaceOriginals(doc,placed).Any())AddTitleContext(placed);
      }

      double tolerance=doc.ModelAbsoluteTolerance;
      bool IsAboveWorkspace(BoundingBox area,BoundingBox bounds)
      {
        double reach=Math.Max(bounds.Diagonal.X,bounds.Diagonal.Y)*WorkspaceTitleReachFactor+tolerance;
        return area.Max.X>=bounds.Min.X-tolerance&&area.Min.X<=bounds.Max.X+tolerance&&
          area.Max.Y>=bounds.Max.Y-tolerance&&area.Min.Y<=bounds.Max.Y+reach;
      }
      var settings=new ObjectEnumeratorSettings {NormalObjects=true,LockedObjects=true,HiddenObjects=false,IncludeGrips=false};
      foreach(var title in doc.Objects.GetObjectList(settings).Where(obj=>obj.Geometry is TextEntity&&IsTitleObject(obj)))
      {
        var frame=(title.Attributes.GetGroupList()??[]).SelectMany(group=>doc.Groups.GroupMembers(group)??[])
          .Where(vTitle.IsTitleFrame).Select(obj=>(Object:obj,Bounds:obj.Geometry.GetBoundingBox(true)))
          .Where(item=>item.Bounds.IsValid&&item.Bounds.Contains(((TextEntity)title.Geometry).Plane.Origin))
          .OrderBy(item=>item.Bounds.Diagonal.X*item.Bounds.Diagonal.Y).FirstOrDefault();
        var area=frame.Object==null?title.Geometry.GetBoundingBox(true):frame.Bounds;
        if(!result.ContainsKey(title.Id)&&(!area.IsValid||!contexts.Any(bounds=>IsAboveWorkspace(area,bounds))))continue;
        result.TryAdd(title.Id,title);
        if(frame.Object!=null)result.TryAdd(frame.Object.Id,frame.Object);
      }
      return result.Values.ToArray();
    }
    private static void SetOriginalWorkspacePose(RhinoDoc doc,XElement pattern,ExportTable table,Guid[] placedIds,
      Transform exportTranslation,double scale,bool removeGrain)
    {
      var placed=placedIds.Select(doc.Objects.FindId).OfType<RhinoObject>()
        .Where(obj=>!removeGrain||!vExportDXF.IsExportGrain(doc,obj)).ToArray();
      var inventories=placed.Select(obj=>obj.Attributes.GetUserString(NestSourceObjectsKey)).OfType<string>()
        .Where(value=>value.Length>0).Distinct(StringComparer.Ordinal).Take(2).ToArray();
      if(inventories.Length!=1)return;
      var originalIds=ReadWorkspaceSourceIds(inventories[0]);
      var originals=originalIds.Select(doc.Objects.FindId).OfType<RhinoObject>().Where(obj=>!obj.IsDeleted&&
        obj.Attributes.GetUserString(NestSourceObjectsKey)==null&&InspectExportObject(doc,obj,0,null)&&
        (!removeGrain||!vExportDXF.IsExportGrain(doc,obj))).ToArray();
      if(originals.Length==0||originals.Any(obj=>table.Members.Contains(obj.Id)))return;
      bool flipped=(bool?)pattern.Attribute("sourceFlipped")==true;
      double tableAngle=Math.Atan2(table.Plane.XAxis.Y,table.Plane.XAxis.X);
      double expectedAngle=(flipped?tableAngle:-tableAngle)-((double?)pattern.Attribute("sourceRotation")??0);
      if(!TryAlignWorkspaceCurves(originals,placed,flipped,expectedAngle,doc.ModelAbsoluteTolerance,out var align))return;
      // Keep the same workspace-only origin shift as ordinary unplaced parts.
      var workspace=exportTranslation*align*Transform.PlaneToPlane(Plane.WorldXY,table.Plane);
      var origin=workspace*Point3d.Origin;
      var x=workspace*new Point3d(1,0,0)-origin;
      pattern.SetAttributeValue("workspaceSource",WorkspaceSourceKey(originals.Select(obj=>obj.Id)));
      pattern.SetAttributeValue("originalX",Number(origin.X*scale));
      pattern.SetAttributeValue("originalY",Number(origin.Y*scale));
      pattern.SetAttributeValue("originalAngle",Number(Math.Atan2(x.Y,x.X)));
    }
    private static bool TryAlignWorkspaceCurves(RhinoObject[] originals,RhinoObject[] placed,bool flipped,double expectedAngle,double tolerance,out Transform align)
    {
      align=Transform.Identity;
      var curves=originals.Where(obj=>obj.Geometry is Curve).Select(obj=>(Curve:(Curve)obj.Geometry,Layer:obj.Attributes.LayerIndex,
        Length:((Curve)obj.Geometry).GetLength())).ToArray();
      var anchors=placed.Where(obj=>obj.Geometry is Curve).Select(obj=>(Curve:(Curve)obj.Geometry,Layer:obj.Attributes.LayerIndex,
        Length:((Curve)obj.Geometry).GetLength())).OrderByDescending(item=>item.Curve.IsClosed).ThenByDescending(item=>item.Length);
      foreach(var anchor in anchors.Take(WorkspaceFitAnchorLimit))
      {
        var a=anchor.Curve.PointAtStart;
        var direction=anchor.Curve.PointAtNormalizedLength(WorkspaceFitChordFraction)-a;
        if(Math.Abs(direction.Z)>tolerance||!direction.Unitize())continue;
        var from=new Plane(a,direction,Vector3d.CrossProduct(Vector3d.ZAxis,direction));
        var matches=new List<Transform>();
        foreach(var original in curves.Where(item=>item.Layer==anchor.Layer&&item.Curve.IsClosed==anchor.Curve.IsClosed&&Math.Abs(item.Length-anchor.Length)<=tolerance))
        {
          var b=original.Curve.PointAtStart;
          var axis=original.Curve.PointAtNormalizedLength(WorkspaceFitChordFraction)-b;
          if(Math.Abs(axis.Z)>tolerance||!axis.Unitize())continue;
          var to=new Plane(b,axis,Vector3d.CrossProduct(Vector3d.ZAxis,axis));
          var transform=Transform.PlaneToPlane(from,to)*(flipped?Transform.Scale(from,1,-1,1):Transform.Identity);
          using var trial=anchor.Curve.DuplicateCurve();
          if(trial.Transform(transform)&&PartCopyLinks.SameCurvePath(trial,original.Curve,tolerance))matches.Add(transform);
          if(matches.Count>WorkspaceFitCandidateLimit)break;
        }
        if(matches.Count==1){align=matches[0];return true;}
        if(matches.Count>1&&matches.Count<=WorkspaceFitCandidateLimit)
        {
          // Equal sides can all fit the picked edge. Check the rest of the part before using the saved rotation to break a true symmetry.
          double RotationError(Transform transform)=>Math.Abs(Math.IEEERemainder(Math.Atan2(transform.M10,transform.M00)-expectedAngle,2*Math.PI));
          foreach(var candidate in matches.OrderBy(RotationError))
            if(WholeWorkspacePartMatches(originals,placed,candidate,tolerance)){align=candidate;return true;}
        }
      }
      return false;
    }
    private static bool WholeWorkspacePartMatches(RhinoObject[] originals,RhinoObject[] placed,Transform align,double tolerance)
    {
      if(originals.Length!=placed.Length)return false;
      var remaining=originals.ToList();
      foreach(var copy in placed)
      {
        using var moved=copy.Geometry.Duplicate();
        if(!moved.Transform(align))return false;
        int index=remaining.FindIndex(original=>original.Attributes.LayerIndex==copy.Attributes.LayerIndex&&Matches(original.Geometry));
        if(index<0)return false;
        remaining.RemoveAt(index);

        bool Matches(GeometryBase original)
        {
          if(GeometryBase.GeometryEquals(moved,original))return true;
          if(moved is Curve a&&original is Curve b)return PartCopyLinks.SameCurvePath(a,b,tolerance);
          if(moved is Rhino.Geometry.Point x&&original is Rhino.Geometry.Point y)return x.Location.DistanceTo(y.Location)<=tolerance;
          if(moved is not TextEntity left||original is not TextEntity right||
            left.PlainText!=right.PlainText||Math.Abs(left.TextHeight-right.TextHeight)>tolerance)return false;
          var aa=left.GetBoundingBox(true);var bb=right.GetBoundingBox(true);
          return aa.IsValid&&bb.IsValid&&aa.Min.DistanceTo(bb.Min)<=tolerance&&aa.Max.DistanceTo(bb.Max)<=tolerance&&
            left.Plane.XAxis.EpsilonEquals(right.Plane.XAxis,RotationMetadataTolerance)&&
            left.Plane.YAxis.EpsilonEquals(right.Plane.YAxis,RotationMetadataTolerance);
        }
      }
      return true;
    }
    private static double NestedSourceRotation(RhinoDoc doc,IReadOnlyList<Guid> sourceIds)
    {
      double? angle=null;
      foreach(var id in sourceIds)
      {
        string? saved=doc.Objects.FindId(id)?.Attributes.GetUserString(NestedRotationKey);if(string.IsNullOrWhiteSpace(saved))continue;
        if(!double.TryParse(saved,NumberStyles.Float,CultureInfo.InvariantCulture,out double degrees)||!double.IsFinite(degrees))
          throw new InvalidOperationException("A nested part has invalid source-rotation metadata.");
        degrees%=360;
        if(angle is {} previous&&Math.Abs(Math.IEEERemainder(degrees-previous,360))>RotationMetadataTolerance)
          throw new InvalidOperationException("A prepared part combines objects with different nested rotation angles.");
        angle??=degrees;
      }
      return RhinoMath.ToRadians(angle??0);
    }
    private static bool NestedSourceFlipped(RhinoDoc doc,IReadOnlyList<Guid> sourceIds)
    {
      var flags=sourceIds.Select(id=>doc.Objects.FindId(id)?.Attributes.GetUserString(NestedFlipKey))
        .Where(value=>!string.IsNullOrWhiteSpace(value)).Select(value=>bool.TryParse(value,out bool flag)?flag:
          throw new InvalidOperationException("A nested part has invalid flip metadata.")).Distinct().ToArray();
      if(flags.Length>1)throw new InvalidOperationException("A prepared part combines flipped and unflipped objects.");
      return flags.FirstOrDefault();
    }
    private static void OrderRequestTables(XElement root)
    {
      string Key(string name)=>System.Text.RegularExpressions.Regex.Replace(name,"[0-9]+",match=>
      {string digits=match.Value.TrimStart('0');if(digits.Length==0)digits="0";return digits.Length.ToString("D10",CultureInfo.InvariantCulture)+"/"+digits;});
      var tables=root.Elements("Table").OrderBy(table=>(string?)table.Attribute("populated")=="false"?1:0)
        .ThenBy(table=>Key((string?)table.Attribute("name")??""),StringComparer.OrdinalIgnoreCase).ToArray();
      root.ReplaceNodes(tables);
    }

    private static RhinoObject[] SelectDefaultProjectExportTargets(RhinoDoc doc)
    {
      var drawing=doc.Objects.GetObjectList(new ObjectEnumeratorSettings
        {NormalObjects=true,HiddenObjects=false,LockedObjects=false,IncludeLights=false,IncludeGrips=false,IncludePhantoms=false}).ToArray();
      var tableMembers=NestTableMetadata.TableGroups(doc).SelectMany(group=>doc.Groups.GroupMembers(group)??[])
        .Select(obj=>obj.Id).ToHashSet();
      var nested=drawing.Where(obj=>tableMembers.Contains(obj.Id)).ToArray();
      if(nested.Length==0)return drawing;
      if(!doc.IsHeadless)
      {
        foreach(var obj in nested)doc.Objects.Select(obj.Id,true,true,persistentSelect:true);
        doc.Views.Redraw();
      }
      return nested;
    }

    internal static Result RunWithWindow(RhinoDoc doc,RunMode mode,bool clipboard=false,bool showMappings=true)
    {
      string command=clipboard?nameof(vCopyToPatternSmith):nameof(vExportPatternSmith);
      using var cancellation=new CancellationTokenSource();EventHandler escape=(_,_)=>cancellation.Cancel();RhinoApp.EscapeKeyPressed+=escape;
      Task<CatalogResult>? catalogRead=null;
      try
      {
        StatusBar.ShowProgressMeter(0,100,"Reading PatternSmith export sources (Esc to cancel)",true,false);
        var selected=doc.Objects.GetSelectedObjects(false,false).ToArray();
        if(clipboard&&selected.Length==0)
        {
          using var picker=new Rhino.Input.Custom.GetObject();
          picker.SetCommandPrompt("Select objects to copy to PatternSmith");
          picker.GroupSelect=true;picker.GetMultiple(1,0);
          if(picker.CommandResult()!=Result.Success)return picker.CommandResult();
          selected=picker.Objects().Select(reference=>reference.Object()).OfType<RhinoObject>().DistinctBy(obj=>obj.Id).ToArray();
        }
        var targets=clipboard||selected.Length>0?selected:SelectDefaultProjectExportTargets(doc);
        if(targets.Length==0)return Result.Nothing;
        if(clipboard)RequireWorkspaceClipboardSources(doc,targets);
        var ignored=new Dictionary<string,int>(StringComparer.Ordinal);
        bool anySupported=false;
        foreach(var target in targets)anySupported|=InspectExportObject(doc,target,0,ignored);
        string ignoredMessage=UnsupportedMessage(ignored);
        if(!anySupported)
        {RhinoApp.WriteLine(command+": "+ignoredMessage+" No supported geometry to copy or export.");return Result.Nothing;}
        if(clipboard&&!showMappings)
        {
          if(ignoredMessage.Length>0)RhinoApp.WriteLine(command+": "+ignoredMessage);
          return CopyWithDefaults(doc,targets,cancellation.Token);
        }
        var token=cancellation.Token;
        var setup=Stopwatch.StartNew();
        catalogRead=Task.Run(()=>LoadMaterialCatalog(token),token);
        var initial=CreateMappingRequest(doc,targets,out var sourceTables);
        double mappingMilliseconds=setup.Elapsed.TotalMilliseconds;
        var catalog=WaitForCatalogWithUi(catalogRead);
        catalogRead=null;
        Log.Write(command,"mapping setup objects={0} geometryMs={1:F1} remainingCatalogWaitMs={2:F1}",
          targets.Length,mappingMilliseconds,setup.Elapsed.TotalMilliseconds-mappingMilliseconds);
        StatusBar.HideProgressMeter();
        var names=AssignedMaterialTables(initial).Attributes("material").Select(attribute=>attribute.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var ownCatalogIds=catalog.Materials.Where(material=>names.Contains(material.Name,StringComparer.OrdinalIgnoreCase)).Select(material=>material.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids=MaterialLibrary.PatternSmithCustomIds(names,catalog.ReservedIds.Except(ownCatalogIds,StringComparer.OrdinalIgnoreCase));
        string outputPath=Path.ChangeExtension(string.IsNullOrWhiteSpace(doc.Path)?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),string.IsNullOrWhiteSpace(doc.Name)?DefaultFileStem:doc.Name):doc.Path,"project");
        outputPath=SessionOutputPath(doc,outputPath);
        using var mappings=new ExportMappingDialog(initial,catalog,ids,outputPath,doc:doc,clipboard:clipboard,sourceTables:sourceTables);
        string? publishedPath=null;
        mappings.ReportUnsupportedObjects(ignoredMessage);
        mappings.SetUnsupportedSources(targets.Select(obj=>obj.Id));
        RhinoObject[] CurrentTargets()
        {
          var live=targets.Select(source=>doc.Objects.FindId(source.Id)).OfType<RhinoObject>().Where(obj=>!obj.IsDeleted).ToArray();
          return clipboard?live:IncludeWorkspaceAnnotations(doc,live);
        }
        mappings.PreparationSourceFingerprint=()=>
        {
          bool originalLayout=mappings.Preparation.OriginalWorkspaceLayout;
          var active=CurrentTargets();
          var geometry=originalLayout?active.Concat(LinkedWorkspaceOriginals(doc,active)).DistinctBy(obj=>obj.Id):active;
          return string.Join(";",geometry.Select(obj=>obj.Id.ToString("N")+":"+obj.Geometry.DataCRC(0)+":"+
            obj.Attributes.ToJSON(new Rhino.FileIO.SerializationOptions {WriteRenderMeshes=false,WriteAnalysisMeshes=false})))+
            string.Join(";",active.SelectMany(obj=>(obj.Attributes.GetGroupList()??[]).Where(index=>doc.Groups[index] is {IsDeleted:false})
              .Select(index=>PartGroupData.GroupKey(doc.Groups[index].Id)).Concat(new[]{"boundary-"+obj.Id.ToString("N"),obj.Attributes.GetUserString(PartGroupData.SourceSettingsKey)??""}))
              .Distinct().Select(key=>key+"="+doc.Strings.GetValue(PartGroupData.NestSection,key)));
        };
        mappings.PrepareConversion=(owner,token,report)=>
        {
          var preparation=owner.Preparation;
          preparation=preparation with {Export=preparation.Export with {CleanupAction=owner.TakeCleanupAction(preparation.Export.CleanupAction)}};
          var (result,request)=PreparePatternSmithRequest(doc,CurrentTargets(),preparation,token,report,
            owner.KeepPreparationResponsive,owner.ReviewFindings,owner.ApproveMixedFaces,owner.ReportUnsupportedObjects,owner.ShowFindings,owner.SetCleanupFeedback);
          if(result!=Result.Success||request==null)throw new OperationCanceledException("Curve preparation was cancelled.");
          owner.ApplyConversionSettings(request.Root!);
          return request;
        };
        mappings.ExecuteExport=(owner,exportDestination)=>
        {
            var request=owner.PreparedRequest();
            owner.ApplyResolvedMappings(request.Root!);ValidateToolMappings(request.Root!);
            owner.SetTimingWorkload(request.Root!);
            string preparedProject=owner.PrepareNativeProject(request);
            if(clipboard)
            {
              owner.ExportToken.ThrowIfCancellationRequested();
              WriteClipboard(PatternSmithClipboard.ReadPreparedPayload(preparedProject),request.Root!);
              return Result.Success;
            }
            var selectedDestination=exportDestination??throw new InvalidOperationException("No PatternSmith project destination was selected.");
            string destination=selectedDestination.Path;
            int patterns=request.Root!.Elements("Table").Elements("Pattern").Count();
            int copies=request.Root.Elements("Table").Where(table=>(string?)table.Attribute("populated")=="true").Elements("Pattern").Count(pattern=>(string?)pattern.Attribute("annotation")!="true");
            if(owner.Preparation.OriginalWorkspaceLayout)
            {
              using var archive=System.IO.Compression.ZipFile.OpenRead(preparedProject);
              using var stream=archive.GetEntry("project.xml")!.Open();
              XNamespace native="http://autometrix.com/xml";
              patterns=XDocument.Load(stream).Root!.Element(native+"Patterns")!.Elements().Count(pattern=>pattern.Element(native+"VToolsMaterialUsageSummary")==null);
            }
            owner.ExportToken.ThrowIfCancellationRequested();
            if(selectedDestination.Action==ExistingFileAction.Merge)
            {
              string original=ProjectFileHash(destination);
              string merged=Path.Combine(Path.GetTempPath(),MergeTemporaryPrefix+Guid.NewGuid().ToString("N")+".project");
              try
              {
                var merge=new XElement("PatternSmithMerge",new XAttribute("existing",destination),new XAttribute("incoming",preparedProject),new XAttribute("gap",owner.MergeSpacingInches));
                if(request.Root!.Element("PreviewTools") is {} tools)merge.Add(new XElement(tools));
                if(request.Root.Element("WorkspaceMaterialUsage") is {} usage)merge.Add(new XElement(usage));
                BuildNativeProject(new XDocument(merge),merged,owner.ExportToken,owner.ReportProgress);
                PublishNativeProject(merged,destination,owner.ExportToken,expectedDestinationHash:original);
              }
              finally{ExportMappingDialog.DeleteNativeProject(merged);}
            }
            else PublishNativeProject(preparedProject,destination,owner.ExportToken,overwrite:selectedDestination.Action==ExistingFileAction.Overwrite,
              plotOverrides:owner.ProjectPlotOverrides,preserveProjectExtensions:selectedDestination.Action==ExistingFileAction.Overwrite);
            owner.RememberSuccessfulOutput(destination);
            publishedPath=destination;
            Log.Write(nameof(vExportPatternSmith),"exported patterns={0} copies={1} materialSource={2} path={3} target={4}",patterns,copies,catalog.Source,destination,request.Root!.Attribute("targetVersion")?.Value??"unknown");
            RhinoApp.WriteLine($"vExportPatternSmith: exported {CountText.Format(patterns,"pattern")} and {CountText.Format(copies,"placed copy","placed copies")} to {destination}.");
            return Result.Success;
        };
        bool completed;
        try{completed=mappings.ShowSemiModal(doc,RhinoEtoApp.MainWindowForDocument(doc));}
        finally{mappings.ClearUnsupportedHighlights();}
        if(!completed)return Result.Cancel;
        if(mode==RunMode.Interactive&&publishedPath!=null)OfferToOpenExport(doc,publishedPath);
        return Result.Success;
      }
      catch(OperationCanceledException){RhinoApp.WriteLine(command+": cancelled.");return Result.Cancel;}
      catch(Exception ex){Log.Write(command,"export failed: {0}",ex);RhinoApp.WriteLine(command+": "+ex.Message);return Result.Failure;}
      finally
      {
        if(catalogRead!=null)
        {
          cancellation.Cancel();
          _=catalogRead.ContinueWith(task=>{_=task.Exception;},TaskScheduler.Default);
        }
        RhinoApp.EscapeKeyPressed-=escape;StatusBar.HideProgressMeter();
      }
    }

    private enum ExportCompletionAction { Ask, OpenFile, OpenFolder, Close }

    private static ExportCompletionAction ReadAfterExport(JsonObject? section)
    {
      if(ToolsOptionStore.TryGetString(section,AfterExportKey,out var text)&&
        Enum.TryParse<ExportCompletionAction>(text,true,out var action)&&Enum.IsDefined(action))return action;
      return Config(nameof(DefaultAfterExport),DefaultAfterExport);
    }

    private static Eto.Forms.Dialog<(ExportCompletionAction Action,bool Remember)> CreateExportOpenPrompt(string destination)
    {
      var dialog=new Eto.Forms.Dialog<(ExportCompletionAction,bool)> {Title="PatternSmith export complete",Padding=MappingSpacing,Resizable=false};
      var file=new Eto.Forms.Button {Text="Open File"};
      var folder=new Eto.Forms.Button {Text="Open Folder"};
      var close=new Eto.Forms.Button {Text="Close"};
      var remember=new Eto.Forms.CheckBox {Text="Remember this choice",Checked=RememberExportChoiceByDefault};
      void Choose(ExportCompletionAction action)=>dialog.Close((action,remember.Checked==true));
      file.Click+=(_,_)=>Choose(ExportCompletionAction.OpenFile);
      folder.Click+=(_,_)=>Choose(ExportCompletionAction.OpenFolder);
      close.Click+=(_,_)=>Choose(ExportCompletionAction.Close);
      dialog.DefaultButton=close;
      dialog.KeyDown+=(_,e)=>
      {
        if(e.Key!=Eto.Forms.Keys.Escape)return;
        e.Handled=true;dialog.Close(default); // Dismiss without recording an explicit choice.
      };
      dialog.Content=new Eto.Forms.StackLayout {Spacing=MappingSpacing,HorizontalContentAlignment=Eto.Forms.HorizontalAlignment.Stretch,Items={
        new Eto.Forms.Label {Text=destination,Width=ExportOpenPromptWidth,Wrap=Eto.Forms.WrapMode.Word},
        remember,
        new Eto.Forms.Label {Text="Change in vSettings > vExportPatternSmith > After Export.",Wrap=Eto.Forms.WrapMode.Word},
        new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Horizontal,Spacing=MappingSpacing,Items={
          new Eto.Forms.StackLayoutItem(null,true),file,folder,close}}}};
      return dialog;
    }

    private static void OfferToOpenExport(RhinoDoc doc,string destination)
    {
      try
      {
        var action=ToolsOptionStore.Read("vExportPatternSmith",ReadAfterExport);
        if(action==ExportCompletionAction.Ask)
        {
          using var dialog=CreateExportOpenPrompt(destination);
          var choice=dialog.ShowModal(RhinoEtoApp.MainWindowForDocument(doc));
          action=choice.Action;
          if(choice.Remember&&action!=ExportCompletionAction.Ask&&
            !ToolsOptionStore.Update("vExportPatternSmith",section=>section[AfterExportKey]=action.ToString()))
          {
            Log.Write(nameof(vExportPatternSmith),"could not remember the export completion choice: {0}",ToolsOptionStore.LastError);
            RhinoApp.WriteLine($"{nameof(vExportPatternSmith)}: could not remember the export completion choice.");
          }
        }
        if(action is not (ExportCompletionAction.OpenFile or ExportCompletionAction.OpenFolder))return;
        if(action==ExportCompletionAction.OpenFile&&TryOpenWithFixer(destination))return;
        string target=action==ExportCompletionAction.OpenFile?destination:Path.GetDirectoryName(destination)!;
        using var launched=Process.Start(new ProcessStartInfo(target){UseShellExecute=true});
      }
      catch(Exception ex)
      {
        Log.Write(nameof(vExportPatternSmith),"export succeeded, but could not open the project or folder: {0}",ex);
        RhinoApp.WriteLine($"{nameof(vExportPatternSmith)}: exported successfully, but could not open the project or folder. {ex.Message}");
      }
    }

    private static bool TryOpenWithFixer(string destination)
    {
      try
      {
        // The Fixer host accepts a project on cold start, but cannot start beside an existing editor.
        var running=Process.GetProcessesByName(PatternSmithProcessName);
        foreach(var process in running)process.Dispose();
        if(running.Length>0)return false;
        using var identity=WindowsIdentity.GetCurrent();
        if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))return false;
        if(identity.User?.Value is not {} sid||FindFixerHost(sid) is not {} host)return false;
        var start=new ProcessStartInfo(host){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(host)!};
        start.ArgumentList.Add(Path.GetFullPath(destination));
        using var opened=Process.Start(start);
        return opened!=null;
      }
      catch(Exception ex)
      {
        Log.Write(nameof(vExportPatternSmith),"could not open project through PatternSmith Fixer; using the Windows association: {0}",ex.Message);
        return false;
      }
    }

    private static string? FindFixerHost(string sid)
    {
      static string? HostBeside(string? resident)
      {
        if(string.IsNullOrWhiteSpace(resident)||!Path.IsPathFullyQualified(resident)||
          !Path.GetFileName(resident).Equals(FixerExecutableName,StringComparison.OrdinalIgnoreCase)||!File.Exists(resident))return null;
        string directory=Path.GetDirectoryName(resident)!;
        string host=Path.Combine(directory,PatternSmithProcessName+".exe");
        return File.Exists(host)&&File.Exists(Path.Combine(directory,FixerBootstrapName))?host:null;
      }
      var residents=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(FixerExecutableName));
      try
      {
        foreach(var resident in residents)
          try{if(HostBeside(resident.MainModule?.FileName) is {} host)return host;}
          catch(System.ComponentModel.Win32Exception){/* The tray may be elevated; use its registered task instead. */}
          catch(InvalidOperationException){/* The tray may have exited during discovery. */}
      }
      finally{foreach(var resident in residents)resident.Dispose();}
      var scheduler=Type.GetTypeFromProgID("Schedule.Service");
      if(scheduler==null)return null;
      string name=FixerStartupTaskPrefix+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..16];
      dynamic? service=null,folder=null,task=null;
      try
      {
        service=Activator.CreateInstance(scheduler);
        if(service==null)return null;
        service.Connect();folder=service.GetFolder("\\");task=folder.GetTask(name);
        XElement registration=XElement.Parse((string)task.Xml);
        XNamespace ns=registration.Name.Namespace;
        if((string?)registration.Element(ns+"RegistrationInfo")?.Element(ns+"Source")!=FixerStartupTaskSource||
          !string.Equals((string?)registration.Element(ns+"Principals")?.Element(ns+"Principal")?.Element(ns+"UserId"),sid,StringComparison.OrdinalIgnoreCase))return null;
        return HostBeside((string?)registration.Element(ns+"Actions")?.Element(ns+"Exec")?.Element(ns+"Command"));
      }
      catch(COMException ex) when((uint)ex.HResult==0x80070002){return null;} // No registered task for this user.
      finally
      {
        foreach(object? value in new object?[]{task,folder,service})
          if(value!=null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);
      }
    }

    private static void WriteClipboard(PatternSmithClipboard.PreparedPayload payload,XElement request)
    {
      PatternSmithClipboard.Write(payload);
      RhinoApp.WriteLine($"{nameof(vCopyToPatternSmith)}: copied {CountText.Format(request.Elements("Table").Elements("Pattern").Count(),"pattern")}. Press Ctrl+V in PatternSmith.");
    }

    private static Result CopyWithDefaults(RhinoDoc doc,RhinoObject[] targets,CancellationToken token)
    {
      var preparation=ReadPreparation() with {OriginalWorkspaceLayout=false};
      void Report(int percent,string stage)=>StatusBar.UpdateProgressMeter(stage,percent,true);
      Action responsive=()=>{RhinoApp.Wait();token.ThrowIfCancellationRequested();};
      var review=vCopyToPatternSmith.BeginCleanupReview(doc,targets,preparation.Export,preparation.Geometry);
      RhinoApp.WriteLine($"{nameof(vCopyToPatternSmith)}: preparing patterns. Esc to cancel.");
      var (result,request)=PreparePatternSmithRequest(doc,targets,preparation,token,Report,responsive,review,unsupported:message=>
      {
        if(message.Length>0)RhinoApp.WriteLine($"{nameof(vCopyToPatternSmith)}: {message}");
      });
      if(result!=Result.Success||request==null)return result;
      var payload=ConvertClipboardCopy(request,preparation.Export.NotchSplitLayer,token,Report);
      token.ThrowIfCancellationRequested();
      WriteClipboard(payload,request.Root!);
      return Result.Success;
    }

    private static (Result Result,XDocument? Request) PreparePatternSmithRequest(RhinoDoc doc,RhinoObject[] targets,
      PreparationConfiguration preparation,CancellationToken token,Action<int,string>? report=null,Action? responsive=null,
      Func<int,int,string?,vCleanup.ExportCleanupAction?>? review=null,Func<string,bool>? approveMixedFaces=null,Action<string>? unsupported=null,
      Action<int,int>? findingsChanged=null,Action<vExportDXF.ExportCleanupFeedback>? cleanupReviewReady=null)
    {
      XDocument? request=null;Exception? error=null;
      void CheckResponsive(){token.ThrowIfCancellationRequested();responsive?.Invoke();}
      token.ThrowIfCancellationRequested();
      // Native inline notches need their strokes available separately after trimming, not baked into the cut curve.
      var export=preparation.NativeEffects && preparation.Export.NotchTrim==NotchTrimMode.Trim
        ?preparation.Export with {NotchJoin=false}:preparation.Export;
      var preserve=preparation.NativeEffects && export.Optimize && preparation.Geometry.SimplifyCurves
        ?NativeEffectShapeSources(doc,targets,export.NotchTrim):null;
      var result=vExportDXF.RunPreparedExport(doc,RunMode.Interactive,(working,sources,entries,translation,removeGrain)=>
      {
        request=PrepareRequest(working,sources,entries,translation,removeGrain,report,token,approveMixedFaces,unsupported,preparation);
        return Result.Success;
      },stage=>{report?.Invoke(0,stage);CheckResponsive();},export,targets,preparation.Geometry,review,CheckResponsive,
        findingsChanged,ex=>error=ex,cleanupReviewReady,recordSource:true,preserveSourceShapes:preserve,independentTitle:IsTitleObject);
      if(result==Result.Failure)throw new InvalidOperationException("Curve preparation failed: "+(error?.Message??"see the vTools log for details"),error);
      return (result,request);
    }

    private static void RequireWorkspaceClipboardSources(RhinoDoc doc,IEnumerable<RhinoObject> targets)
    {
      if(ReadTables(doc,targets.Select(obj=>obj.Id).ToHashSet()).Count>0)
        throw new InvalidOperationException("Copy original workspace parts. Use PatternSmith project export for placed nests.");
    }

    internal static (XDocument? Request,string SplitLayer) PrepareRhinoClipboardPaste(RhinoDoc doc,uint sequence,CancellationToken token,
      Func<int,int,string?,vCleanup.ExportCleanupAction?>? reviewFindings=null)
    {
      var targets=doc.Objects.GetObjectList(new ObjectEnumeratorSettings
        {NormalObjects=true,HiddenObjects=true,LockedObjects=true,IdefObjects=false})
        .ToArray();
      if(!targets.Any(obj=>InspectExportObject(doc,obj,0,null)))throw new InvalidOperationException("The Rhino clipboard has no supported flat geometry.");
      RequireWorkspaceClipboardSources(doc,targets);
      var preparation=ReadPreparation() with {OriginalWorkspaceLayout=false};
      string? reason=null;
      var review=reviewFindings??vCopyToPatternSmith.BeginCleanupReview(doc,targets,preparation.Export,preparation.Geometry,sequence,message=>reason=message);
      var (result,request)=PreparePatternSmithRequest(doc,targets,preparation,token,review:review);
      token.ThrowIfCancellationRequested();
      if(result==Result.Cancel&&reviewFindings!=null)return (null,preparation.Export.NotchSplitLayer);
      if(result!=Result.Success||request==null)
        throw new InvalidOperationException(reason??"Rhino clipboard preparation did not produce any geometry.");
      return (request,preparation.Export.NotchSplitLayer);
    }

    internal static PatternSmithClipboard.PreparedPayload ConvertClipboardCopy(XDocument request,string splitLayer,
      CancellationToken token,Action<int,string>? report=null,bool background=false)
    {
      var root=request.Root!;
      var saved=ToolsOptionStore.Read(nameof(vExportPatternSmith),section=>ToolsOptionStore.Clone(section) as JsonObject??new());
      var materialTables=AssignedMaterialTables(root).ToArray();
      if(materialTables.Length>0)
      {
        var catalog=background?LoadMaterialCatalog(token):ReadCatalogWithUi(token);
        var presets=MaterialLibrary.LoadMaterialPresets().ToDictionary(material=>material.Name,StringComparer.OrdinalIgnoreCase);
        foreach(var table in materialTables)
        {
          string name=(string)table.Attribute("material")!;
          var preference=InitialMaterialPreference(saved,name,presets.GetValueOrDefault(name)?.PatternSmith);
          var material=ExportMappingDialog.MatchMaterial(name,preference,catalog);
          if(ExportMappingDialog.MaterialNeedsReview(name,preference,material,catalog))
            throw new InvalidOperationException($"Review the material mapping for '{name}' with {nameof(vCopyToPatternSmith)}.");
          if(material!=null)ApplyCatalogMaterial(table,material,clipboard:true);
        }
      }
      var configured=ReadConfiguredTools();
      var available=SelectedCutter(configured)?.Tools??configured.Tools;
      ApplyLayerTools(root,splitLayer,(layer,entity)=>ExportMappingDialog.LayerChoices(saved,configured,available,layer,entity).Selected,
        $" with {nameof(vCopyToPatternSmith)}");
      ApplyDiamondLabelTool(root,configured.DiamondLabelTool);
      ApplyOutputFormat(root,clipboard:true);
      ValidateToolMappings(root);
      string output=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xml");
      try
      {
        BuildNativeProject(request,output,token,report,background:background);
        token.ThrowIfCancellationRequested();
        return PatternSmithClipboard.ReadPreparedPayload(output);
      }
      finally{ExportMappingDialog.DeleteNativeProject(output);}
    }

    private static void ApplyCatalogMaterial(XElement table,CatalogMaterial material,bool clipboard)
    {
      table.SetAttributeValue("materialId",material.Id);
      table.SetAttributeValue("material",material.Name);
      if(clipboard)table.SetAttributeValue("clipboardCatalogId",material.Id);
      foreach(var attribute in material.Settings.Attributes())table.SetAttributeValue(attribute.Name,attribute.Value);
    }

    private static ConfiguredCutter? SelectedCutter(ToolConfiguration configured)=>
      configured.Cutters.FirstOrDefault(cutter=>cutter.Id==configured.SelectedCutterId)??configured.Cutters.FirstOrDefault();

    private static IEnumerable<IGrouping<string,XElement>> MappedLayerGroups(XElement root)=>
      root.Elements("Table").Elements("Pattern").Descendants().Where(entity=>entity.Attribute("sourceLayer")!=null)
        .GroupBy(entity=>(string)entity.Attribute("sourceLayer")!,StringComparer.OrdinalIgnoreCase);

    private static void ApplyLayerTools(XElement root,string splitLayer,Func<string,XElement,ConfiguredTool?> select,string hint="")
    {
      foreach(var group in MappedLayerGroups(root))
      {
        Tool tool;
        if(select(group.Key,group.First()) is {} selected)tool=new(selected.Process,selected.Index);
        else if(group.Key.Equals(splitLayer,StringComparison.OrdinalIgnoreCase))
        {
          tool=DefaultToolForLayer(group.Key.Split(new[]{"::"},StringSplitOptions.None).Last(),Color.Black);
          if(tool.Process=="Unmapped")tool=new("Reference",PrimaryToolIndex);
        }
        else throw new InvalidOperationException($"Choose a PatternSmith tool for layer '{group.Key}'{hint}.");
        foreach(var entity in group)SetToolAttributes(entity,tool.Process,tool.Index);
      }
    }

    private static void ApplyDiamondLabelTool(XElement root,ConfiguredTool? tool)
    {
      foreach(var label in root.Elements("Table").Elements("Pattern").Elements("Text"))
      {
        if(label.Attribute(DiamondLabelRequestAttribute) is not {} marker)continue;
        if(tool!=null)SetToolAttributes(label,tool.Process,tool.Index);
        marker.Remove();
      }
    }

    private static void ApplyOutputFormat(XElement root,bool clipboard,PatternSmithTargetVersion target=DefaultTargetVersion)
    {
      root.SetAttributeValue("targetVersion",clipboard?null:target.ToString());
      root.SetAttributeValue("legacyTableFontSizing",!clipboard&&target==PatternSmithTargetVersion.PatternSmith10Only);
      root.SetAttributeValue("sharedStrokeText",!clipboard&&target==PatternSmithTargetVersion.PatternSmith10And11);
      if(clipboard)root.SetAttributeValue("clipboardPatterns",true);
    }

    private static JsonNode? InitialMaterialPreference(JsonObject saved,string name,MaterialLibrary.PatternSmithReference? presetLink)
    {
      var previous=(saved["materials"] as JsonObject)?.FirstOrDefault(pair=>pair.Key.Equals(name,StringComparison.OrdinalIgnoreCase)).Value;
      var baseline=MaterialLibrary.ReadPatternSmith((saved["material_baselines"] as JsonObject)?.FirstOrDefault(pair=>pair.Key.Equals(name,StringComparison.OrdinalIgnoreCase)).Value);
      return presetLink!=null&&presetLink!=baseline?MaterialLibrary.PatternSmithJson(presetLink):previous;
    }
    private static XElement CreateMappingRequest(RhinoDoc doc,IReadOnlyList<RhinoObject> targets,out IReadOnlyDictionary<Guid,ExportTable> sourceTables)
    {
      var root=new XElement("PatternSmithRequest",new XAttribute("sourceCount",targets.Count));var tables=ReadTables(doc,targets.Select(obj=>obj.Id).ToHashSet());
      sourceTables=tables.ToDictionary(table=>table.SourceGroup);
      foreach(var table in tables)
      {
        var row=new XElement("Table",new XAttribute("material",table.Material),new XAttribute("materialAssigned",true),new XAttribute("name",table.Name),new XAttribute("populated",true));
        WriteTableSource(row,table);root.Add(row);
      }
      var assignments=new PartMaterials(doc);
      var standalone=targets.Where(obj=>!NestTableMetadata.IsTableStructure(doc,obj)&&!tables.Any(table=>table.Members.Contains(obj.Id)))
        .Where(obj=>InspectExportObject(doc,obj,0,null))
        .Select(obj=>IsTitleObject(obj)||IsDimensionAnnotation(obj)?null:assignments.ForObjects([obj.Id])).ToArray();
      foreach(var material in standalone.Where(material=>material!=null).Select(material=>material!.Name).Distinct(StringComparer.OrdinalIgnoreCase))
        root.Add(new XElement("Table",new XAttribute("material",material),new XAttribute("materialAssigned",true),new XAttribute("name",Config(nameof(StandaloneTableName),StandaloneTableName)),new XAttribute("populated",false)));
      if(!root.HasElements||standalone.Any(material=>material==null))root.Add(new XElement("Table",new XAttribute("materialAssigned",false),new XAttribute("name",Config(nameof(StandaloneTableName),StandaloneTableName)),new XAttribute("populated",false)));
      var pattern=new XElement("Pattern");root.Element("Table")!.Add(pattern);var layers=new Dictionary<string,XElement>(StringComparer.OrdinalIgnoreCase);
      void Visit(RhinoObject obj,int depth,Color? parent=null)
      {
        if(depth>Config(nameof(MaximumBlockDepth),MaximumBlockDepth))throw new InvalidOperationException("Source blocks exceed the supported nesting depth.");
        if(NestTableMetadata.IsTableStructure(doc,obj)||IsTitleObject(obj)||IsDimensionAnnotation(obj))return;
        var color=ObjectColor(doc,obj.Attributes,parent);
        if(obj is InstanceObject block){foreach(var child in block.InstanceDefinition.GetObjects())Visit(child,depth+1,color);return;}
        if(!SupportedExportGeometry(obj.Geometry)||vDiamonds.IsExportLabel(doc,obj))return;
        var tool=ResolveTool(doc,obj.Attributes,color);
        if(tool.SourceLayer==null)return;
        bool grain=vExportDXF.IsExportGrain(doc,obj);
        if(layers.TryGetValue(tool.SourceLayer,out var existing))
        {if(!grain)existing.SetAttributeValue("grainOnly",null);return;}
        var entity=WithTool(new XElement("Line"),tool);
        entity.SetAttributeValue("layerColor",unchecked((uint)(doc.Layers.FindIndex(obj.Attributes.LayerIndex)?.Color??Color.Gray).ToArgb()).ToString("X8",CultureInfo.InvariantCulture));
        if(grain)entity.SetAttributeValue("grainOnly",true);
        layers.Add(tool.SourceLayer,entity);pattern.Add(entity);
      }
      foreach(var obj in targets)Visit(obj,0);
      OrderRequestTables(root);return root;
    }

    private static IEnumerable<XElement> AssignedMaterialTables(XElement root)=>root.Elements("Table")
      .Where(table=>(bool?)table.Attribute("materialAssigned")!=false&&!string.IsNullOrWhiteSpace((string?)table.Attribute("material")));
    private static void WriteTableSource(XElement row,ExportTable table)
    {
      row.SetAttributeValue("sourceTable",table.SourceGroup.ToString("D"));
      table.PlotOptions.WriteRequest(row);
    }
    private static List<ExportTable> ReadTables(RhinoDoc doc,IReadOnlySet<Guid> selected)
    {
      var result=new List<ExportTable>();
      foreach(int group in NestTableMetadata.TableGroups(doc))
      {
        var members=doc.Groups.GroupMembers(group)??[];
        if(!members.Any(obj=>selected.Contains(obj.Id)))continue;
        var borders=members.Where(obj=>NestTableMetadata.IsTableBorder(doc,obj)&&NestTableMetadata.IsBorderGroup(doc,obj,group)).ToArray();
        if(borders.Length!=1)throw new InvalidOperationException("A selected vNest table has no unique material border: '"+doc.Groups.GroupName(group)+"'.");
        if(!vNest.TryGetExportTable(doc,borders[0],out var frame,out double width,out double length,out string material,out string name))
          throw new InvalidOperationException("Could not resolve the material frame of vNest table '"+doc.Groups.GroupName(group)+"'.");
        // vNest packs width along frame.X and length along frame.Y. This proper
        // plane rotation preserves handedness and makes PS X=length, Y=width.
        var psPlane=new Plane(frame.PointAt(width,0),frame.YAxis,-frame.XAxis);
        result.Add(new(group,psPlane,width,length,material,name,members.Select(obj=>obj.Id).ToHashSet(),vNest.ExportTableGap(doc,borders[0],group,material))
          {FaceDown=vNest.ExportTableFaceDown(borders[0]),SourceGroup=doc.Groups[group].Id,BorderId=borders[0].Id,PlotOptions=TablePlotOptions.Read(borders[0].Attributes)});
      }
      return result;
    }

    private static bool IsTitleAnnotation(RhinoDoc doc,IReadOnlyList<Guid> ids)=>ids.Count>0&&ids.All(id=>doc.Objects.FindId(id) is {} obj&&IsTitleObject(obj));
    private static bool IsTitleObject(RhinoObject obj)=>obj.Attributes.GetUserString(vTitle.TitleFlagKey)==vTitle.TitleFlagValue||vTitle.IsTitleFrame(obj);
    private static bool IsDimensionAnnotation(RhinoObject obj)=>obj.Geometry is Dimension or Leader;
    private static bool SupportedExportGeometry(GeometryBase geometry)=>geometry is Curve or Rhino.Geometry.Point or TextEntity or Dimension or Leader or InstanceReferenceGeometry;
    private static bool InspectExportObject(RhinoDoc doc,RhinoObject obj,int depth,Dictionary<string,int>? ignored)
    {
      if(depth>Math.Max(1,Config(nameof(MaximumBlockDepth),MaximumBlockDepth)))throw new InvalidOperationException("Source blocks exceed the supported nesting depth.");
      if(ZeroLengthCurve(obj.Geometry))return false;
      if(obj is InstanceObject block)
      {
        bool supported=false;
        foreach(var child in block.InstanceDefinition.GetObjects())supported|=InspectExportObject(doc,child,depth+1,ignored);
        return supported;
      }
      if(SupportedExportGeometry(obj.Geometry))return true;
      if(ignored!=null&&(obj.Geometry is not Hatch||!NestTableMetadata.HasDecorationRole(obj.Attributes)))
      {string type=obj.Geometry.GetType().Name;ignored[type]=ignored.GetValueOrDefault(type)+1;}
      return false;
    }
    private static string UnsupportedMessage(IReadOnlyDictionary<string,int> ignored)=>ignored.Count==0?string.Empty:
      "Ignored "+CountText.Format(ignored.Values.Sum(),"unsupported object")+" ("+string.Join("; ",ignored.OrderBy(pair=>pair.Key,StringComparer.Ordinal).Select(pair=>pair.Key+": "+pair.Value))+").";
    private static GeometryBase[] AnnotationDisplayPieces(RhinoDoc doc,AnnotationBase source)
    {
      using var annotation=(AnnotationBase)source.Duplicate();
      using var style=annotation.GetDimensionStyle(doc.DimStyles.FindId(annotation.DimensionStyleId)??doc.DimStyles.Current);
#pragma warning disable CS0618 // Rhino 8 needs the UnitSystem overload; Rhino 9 retains it for compatibility.
      if(annotation is Dimension dimension)dimension.UpdateDimensionText(style,doc.ModelUnitSystem);
#pragma warning restore CS0618
      return annotation is Dimension resolved?resolved.Explode():((Leader)annotation).Explode();
    }
    private static void CollectUnsupportedHighlights(RhinoDoc doc,RhinoObject obj,Transform transform,int depth,Dictionary<Guid,GeometryBase> highlights)
    {
      if(depth>Math.Max(1,Config(nameof(MaximumBlockDepth),MaximumBlockDepth)))return;
      if(ZeroLengthCurve(obj.Geometry))return;
      if(obj is InstanceObject instance)
      {
        foreach(var child in instance.InstanceDefinition.GetObjects())CollectUnsupportedHighlights(doc,child,transform*instance.InstanceXform,depth+1,highlights);
        return;
      }
      if(obj.Geometry is Hatch&&NestTableMetadata.HasDecorationRole(obj.Attributes))return;
      bool ignored=!SupportedExportGeometry(obj.Geometry)||obj.Geometry is Curve {IsValid:false}&&IsTitleObject(obj);
      if(IsDimensionAnnotation(obj))
      {
        var pieces=AnnotationDisplayPieces(doc,(AnnotationBase)obj.Geometry);
        try
        {
          ignored=pieces.Any(piece=>!SupportedExportGeometry(piece)||piece is Curve {IsValid:false}&&!ZeroLengthCurve(piece));
          foreach(var block in pieces.OfType<InstanceReferenceGeometry>())
            if(doc.InstanceDefinitions.FindId(block.ParentIdefId) is {} definition)
              foreach(var child in definition.GetObjects())CollectUnsupportedHighlights(doc,child,transform*block.Xform,depth+1,highlights);
        }
        finally{foreach(var piece in pieces)piece.Dispose();}
      }
      if(!ignored)return;
      var copy=obj.Geometry.Duplicate();
      try
      {
        if(!copy.Transform(transform))return;
        if(!copy.IsValid)
        {
          var bounds=copy.GetBoundingBox(true);if(!bounds.IsValid)return;
          copy.Dispose();copy=new Rhino.Geometry.Point(bounds.Center);
        }
        highlights.Add(Guid.NewGuid(),copy);copy=null!;
      }
      finally{copy?.Dispose();}
    }
    private static string TitleName(RhinoDoc doc,vExportDXF.PreparedExportEntry entry)=>entry.SourceIds.Select(doc.Objects.FindId)
      .Select(obj=>(obj?.Geometry as TextEntity)?.PlainText.Trim()).FirstOrDefault(text=>!string.IsNullOrEmpty(text))??entry.GroupName??"Title";
    private static string PartName(RhinoDoc doc,vExportDXF.PreparedExportEntry entry,int number,string? label)
    {
      foreach(var id in entry.SourceIds)
      {
        if(doc.Objects.FindId(id) is not {} source)continue;
        if(source.Attributes.GetUserString(PartGroupData.SourceSettingsKey) is {Length:>0} key&&
          doc.Strings.GetValue(PartGroupData.NamesSection,key) is {Length:>0} saved)return saved;
        foreach(int group in source.Attributes.GetGroupList()??[])
          if(doc.Groups[group] is {IsDeleted:false} owner&&
            doc.Strings.GetValue(PartGroupData.NamesSection,PartGroupData.GroupKey(owner.Id)) is {Length:>0} name)return name;
      }
      if(label!=null)return label;
      return string.IsNullOrWhiteSpace(entry.GroupName)||System.Text.RegularExpressions.Regex.IsMatch(entry.GroupName,@"^vNest_[0-9a-f]+_part_\d+$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        ?"Part "+number:entry.GroupName;
    }

    private static IEnumerable<XElement> SerializeObject(RhinoDoc doc,RhinoObject obj,Transform transform,
      double tolerance,int depth,Color? parentColor,bool tableAnnotation=false,bool removeGrain=false,CurveConversionSettings? curveSettings=null,Action<string>? ignored=null,
      string? tableLabelFont=null,bool exportOrigin=false,bool titleFont=false)
    {
      if(depth>Math.Max(1,Config(nameof(MaximumBlockDepth),MaximumBlockDepth)))throw new InvalidOperationException("Prepared blocks exceed the supported nesting depth.");
      if(removeGrain&&vExportDXF.IsExportGrain(doc,obj))yield break;
      Color color=ObjectColor(doc,obj.Attributes,parentColor);
      if(obj is InstanceObject instance)
      {
        if(instance.InstanceDefinition is not {} definition)throw new InvalidOperationException("A prepared block definition is missing.");
        foreach(var child in definition.GetObjects())
          foreach(var entity in SerializeObject(doc,child,transform*instance.InstanceXform,tolerance,depth+1,color,tableAnnotation,removeGrain,curveSettings,ignored,tableLabelFont,exportOrigin,titleFont))yield return entity;
        yield break;
      }
      if(NestTableMetadata.HasDecorationRole(obj.Attributes)&&!tableAnnotation)yield break;
      if(tableAnnotation&&obj.Geometry is Hatch)yield break;
      bool diamondLabel=!tableAnnotation&&obj.Geometry is TextEntity &&
        (vDiamonds.IsExportLabel(doc,obj) ||
         (Guid.TryParse(obj.Attributes.GetUserString(vExportDXF.PreparedSourceKey),out var sourceId) &&
          doc.Objects.FindId(sourceId) is {} source && vDiamonds.IsExportLabel(doc,source)));
      bool sharedOvercut=NestWorkflow.IsSharedOvercutEdge(obj.Attributes);
      Tool tool=tableAnnotation||diamondLabel||sharedOvercut?new("Reference",PrimaryToolIndex):ResolveTool(doc,obj.Attributes,color);
      if((tableLabelFont!=null||titleFont)&&obj.Geometry is TextEntity text)
      {
        var font=titleFont?text.Font:null;
        string family=tableLabelFont??(font?.EnglishFamilyName is {Length:>0} original?original:ConfiguredTableLabelFont());
        var serialized=SerializeTextCore(doc,text,transform,tool,tolerance,family);
        if(font?.Bold==true)serialized.SetAttributeValue("fontBold",true);
        if(font?.Italic==true)serialized.SetAttributeValue("fontItalic",true);
        yield return serialized;yield break;
      }
      foreach(var entity in SerializeGeometry(doc,obj.Geometry,transform,tool,tolerance,depth,curveSettings,ignored))
      {
        if(diamondLabel)entity.SetAttributeValue(DiamondLabelRequestAttribute,true);
        if(entity.Name=="Line"&&obj.Attributes.GetUserString(MatchingNotches.Prefix+"object_role")=="notch"&&
          obj.Attributes.GetUserString(MatchingNotches.Prefix+"notch_type")=="I")entity.SetAttributeValue("inwardSlit",true);
        if(obj.Attributes.GetUserString(vExportDXF.PreparedSourceKey) is {} id)
        {
          entity.SetAttributeValue("rhinoSource",id);
          if(exportOrigin&&obj.Geometry is Curve)entity.SetAttributeValue("origin",id);
        }
        yield return entity;
      }
    }
    private static IEnumerable<XElement> SerializeGeometry(RhinoDoc doc,GeometryBase source,Transform transform,Tool tool,
      double tolerance,int depth,CurveConversionSettings? curveSettings,Action<string>? ignored)
    {
      if(depth>Math.Max(1,Config(nameof(MaximumBlockDepth),MaximumBlockDepth)))throw new InvalidOperationException("Prepared annotations exceed the supported nesting depth.");
      if(source is TextEntity text)
      {
        yield return SerializeText(doc,text,transform,tool,tolerance);yield break;
      }
      if(source is Dimension or Leader)
      {
        var pieces=AnnotationDisplayPieces(doc,(AnnotationBase)source);
        if(pieces==null||pieces.Length==0)throw new InvalidOperationException("Could not resolve the displayed geometry of "+source.GetType().Name+".");
        try
        {
          var reference=new Tool("Reference",PrimaryToolIndex);
          foreach(var piece in pieces)foreach(var entity in SerializeGeometry(doc,piece,transform,reference,tolerance,depth+1,curveSettings,ignored))yield return entity;
        }
        finally{foreach(var piece in pieces)piece.Dispose();}
        yield break;
      }
      if(source is InstanceReferenceGeometry block)
      {
        var definition=doc.InstanceDefinitions.FindId(block.ParentIdefId)??throw new InvalidOperationException("An annotation arrowhead block is missing.");
        foreach(var child in definition.GetObjects())
          foreach(var entity in SerializeObject(doc,child,transform*block.Xform,tolerance,depth+1,null,tableAnnotation:true,curveSettings:curveSettings,ignored:ignored))yield return entity;
        yield break;
      }
      if(ZeroLengthCurve(source))yield break;
      if(!SupportedExportGeometry(source)){ignored?.Invoke(source.GetType().Name);yield break;}
      if(IgnoreInvalidAnnotationDisplay(source,tool,ignored))yield break;
      using var geometry=source.Duplicate();
      if(!geometry.Transform(transform))throw new InvalidOperationException("Could not transform prepared geometry into PatternSmith coordinates.");
      if(ZeroLengthCurve(geometry)||IgnoreInvalidAnnotationDisplay(geometry,tool,ignored))yield break;
      var bounds=geometry.GetBoundingBox(true);
      if(!bounds.IsValid||Math.Abs(bounds.Min.Z)>tolerance||Math.Abs(bounds.Max.Z)>tolerance)
        throw new InvalidOperationException("Prepared geometry must lie in its table plane (or WorldXY for standalone parts).");
      if(geometry is Curve curve)
      {foreach(var entity in SerializeCurve(curve,tool,tolerance,curveSettings))yield return entity;yield break;}
      if(geometry is Rhino.Geometry.Point point)
      {
        yield return WithTool(new XElement("Point",new XAttribute("x",Number(point.Location.X)),new XAttribute("y",Number(point.Location.Y)),
          new XAttribute("radius",Number(Config(nameof(PointMarkerRadiusInches),PointMarkerRadiusInches))),new XAttribute("rotation","0")),tool);yield break;
      }
      ignored?.Invoke(source.GetType().Name);
    }
    private static bool IgnoreInvalidAnnotationDisplay(GeometryBase geometry,Tool tool,Action<string>? ignored)
    {
      if(geometry is not Curve curve||curve.IsValid||tool.Process!="Reference"||tool.SourceLayer!=null)return false;
      curve.IsValidWithLog(out string reason);
      ignored?.Invoke("invalid "+curve.GetType().Name+" annotation display");
      Log.Write(nameof(vExportPatternSmith),"ignored invalid annotation display curve type={0}: {1}",curve.GetType().Name,reason);
      return true;
    }
    private static bool ZeroLengthCurve(GeometryBase geometry)
    {
      if(geometry is not Curve curve)return false;
      if(curve is PolylineCurve {PointCount:<2} or PolyCurve {SegmentCount:0} or NurbsCurve {Points.Count:<2})return true;
      if(curve is LineCurve)return curve.PointAtStart.IsValid&&curve.PointAtEnd.IsValid&&curve.PointAtStart.DistanceTo(curve.PointAtEnd)<=RhinoMath.ZeroTolerance;
      var bounds=curve.GetBoundingBox(true);
      return bounds.IsValid&&bounds.Diagonal.Length<=RhinoMath.ZeroTolerance; // Kernel-zero spatial extent only; closed curves and invalid nonempty geometry must not be mistaken for empty curves.
    }

    private sealed record NativeNotchCandidate(Guid Source,Guid[] Pieces,XElement Effect);

    private static HashSet<Guid> NativeEffectShapeSources(RhinoDoc doc,RhinoObject[] targets,NotchTrimMode trim)
    {
      var curves=targets.Where(obj=>obj.Geometry is Curve).ToArray();
      var ids=curves.Select(obj=>obj.Id).ToHashSet();
      var preserve=new HashSet<Guid>();
      foreach(var seam in vSeam.ExportAllowances(doc,curves))
      {
        preserve.UnionWith(seam.Outputs);
        preserve.UnionWith(seam.SignedWidths.Keys);
      }
      if(trim!=NotchTrimMode.Split)
        foreach(var obj in curves.Where(obj=>obj.Attributes.GetUserString(MatchingNotches.Prefix+"object_role")=="notch"))
        {
          var sources=NativeNotchReferences(obj.Attributes).Where(ids.Contains).ToArray();
          preserve.Add(obj.Id);
          preserve.UnionWith(sources);
        }
      return preserve;
    }

    private static Guid[] NativeNotchReferences(ObjectAttributes attributes)
    {
      var references=MatchingNotches.ReferenceIds(attributes);
      if(references.Length==0 && Guid.TryParse(attributes.GetUserString(MatchingNotches.Prefix+"curve_id"),out var id))references=[id];
      if(references.Length==0 && attributes.GetUserString(MatchingNotches.SourceCurveIdsKey) is {} savedIds)
        try{references=System.Text.Json.JsonSerializer.Deserialize<Guid[]>(savedIds)??[];}catch(System.Text.Json.JsonException){}
      return references;
    }

    private static void AddNativeEffectCandidates(RhinoDoc doc,XElement pattern,Guid[] sourceIds,Transform transform,
      double scale,double tolerance,NotchTrimMode trim,CurveConversionSettings curves)
    {
      var objects=sourceIds.Select(doc.Objects.FindId).Where(obj=>obj is {IsDeleted:false,Geometry:Curve})
        .Cast<RhinoObject>().DistinctBy(obj=>obj.Id).ToDictionary(obj=>obj.Id);
      var effects=objects.Values.Where(obj=>vSeam.IsAttachedAllowance(obj) ||
        obj.Attributes.GetUserString(MatchingNotches.Prefix+"object_role")=="notch").Select(obj=>obj.Id.ToString("N")).ToArray();
      if(effects.Length>0)pattern.SetAttributeValue("effectOrigins",string.Join(";",effects));
      var prepared=pattern.Elements().Where(entity=>Guid.TryParseExact((string?)entity.Attribute("origin"),"N",out _))
        .ToLookup(entity=>Guid.ParseExact((string)entity.Attribute("origin")!,"N"));
      var notchCandidates=new List<NativeNotchCandidate>();
      if(trim!=NotchTrimMode.Split)
        foreach(var group in objects.Values.Where(obj=>obj.Attributes.GetUserString(MatchingNotches.Prefix+"object_role")=="notch")
          .GroupBy(obj=>obj.Attributes.GetUserString(MatchingNotches.Prefix+"component_set")??obj.Id.ToString("N")))
        {
          var parts=group.ToArray();
          if(parts.All(obj=>prepared.Contains(obj.Id)) && ReadNativeNotchCandidate(doc,objects,parts,transform,scale,tolerance,trim) is {} notch)
          {
            CopyPreparedTool(notch.Effect,prepared[parts[0].Id].First());
            notchCandidates.Add(notch);
          }
        }

      foreach(var seam in vSeam.ExportAllowances(doc,objects.Values.ToArray()))
      {
        if(!seam.Outputs.All(prepared.Contains) || !seam.SignedWidths.Keys.All(prepared.Contains))continue;
        var tools=seam.Outputs.SelectMany(id=>prepared[id]).Select(entity=>
          ((string?)entity.Attribute("sourceLayer"),(string?)entity.Attribute("tool"),(string?)entity.Attribute("index"))).Distinct().ToArray();
        if(tools.Length!=1)continue;
        var allowanceTool=prepared[seam.Outputs[0]].First();
        var notches=notchCandidates.Where(notch=>seam.SignedWidths.ContainsKey(notch.Source)).ToArray();
        var baseSources=new Dictionary<Guid,XElement>();
        foreach(var pair in seam.SignedWidths)
        {
          var source=EffectSource(pair.Key);
          if(source==null)break;
          if(pair.Value!=0)
          {
            var effect=new XElement("Seam",new XAttribute("Width",Number(pair.Value*scale)));
            if(seam.Styles?.GetValueOrDefault(pair.Key) is {} authored)
            {
              effect.SetAttributeValue("StartStyle",authored.Start);
              effect.SetAttributeValue("EndStyle",authored.End);
            }
            CopyPreparedTool(effect,allowanceTool);
            source.Add(effect);
          }
          baseSources.Add(pair.Key,source);
        }
        if(baseSources.Count!=seam.SignedWidths.Count)continue;
        var replaced=seam.Outputs.Concat(baseSources.Keys).ToArray();
        if(notches.Length>0)
        {
          var combined=baseSources.ToDictionary(pair=>pair.Key,pair=>new XElement(pair.Value));
          foreach(var notch in notches)combined[notch.Source].Add(new XElement(notch.Effect));
          AddSet(replaced.Concat(notches.SelectMany(notch=>notch.Pieces)),combined.Values);
        }
        AddSet(replaced,baseSources.Values);
      }
      foreach(var group in notchCandidates.GroupBy(notch=>notch.Source))
      {
        var source=EffectSource(group.Key);
        if(source==null)continue;
        foreach(var notch in group)source.Add(new XElement(notch.Effect));
        AddSet(group.SelectMany(notch=>notch.Pieces).Append(group.Key),[source]);
      }

      void AddSet(IEnumerable<Guid> replaced,IEnumerable<XElement> candidates)=>pattern.Add(new XElement("EffectSet",
        new XAttribute("replace",string.Join(";",replaced.Distinct().Select(id=>id.ToString("N")))),
        new XAttribute("tolerance",Number(tolerance)),candidates));

      XElement? EffectSource(Guid id)
      {
        if(!prepared.Contains(id) || !objects.TryGetValue(id,out var obj) || obj.Geometry is not Curve original)return null;
        var first=prepared[id].First();
        // A single native source cannot represent pieces deliberately moved to different tool layers.
        if(prepared[id].Any(piece=>(string?)piece.Attribute("sourceLayer")!=(string?)first.Attribute("sourceLayer")))return null;
        using var geometry=original.DuplicateCurve();
        if(!geometry.Transform(transform))return null;
        var bounds=geometry.GetBoundingBox(true);
        if(!bounds.IsValid || Math.Abs(bounds.Min.Z)>tolerance || Math.Abs(bounds.Max.Z)>tolerance)return null;
        try
        {
          var entities=SerializeCurve(geometry,new Tool((string)first.Attribute("tool")!,int.Parse((string)first.Attribute("index")!,CultureInfo.InvariantCulture),
            (string?)first.Attribute("sourceLayer")),tolerance,curves).ToArray();
          if(entities.Length==0)return null;
          if(first.Attribute("excludeFromPerimeter") is {} excluded)
            foreach(var entity in entities)entity.SetAttributeValue(excluded.Name,excluded.Value);
          return new XElement("Source",entities);
        }
        catch(InvalidOperationException){return null;}
      }
    }

    private static void CopyPreparedTool(XElement target,XElement source)
    {
      foreach(string name in new[]{"tool","index","sourceLayer"})
        target.SetAttributeValue(name,(string?)source.Attribute(name));
    }

    private static NativeNotchCandidate? ReadNativeNotchCandidate(RhinoDoc doc,IReadOnlyDictionary<Guid,RhinoObject> objects,
      RhinoObject[] pieces,Transform transform,double scale,double tolerance,NotchTrimMode trim)
    {
      string prefix=MatchingNotches.Prefix;
      var attributes=pieces[0].Attributes;
      string? Meta(string name)=>attributes.GetUserString(prefix+name);
      var type=MatchingNotches.CanonicalType(Meta("notch_type"));
      string? style=MatchingNotches.ProfileType(type) switch {"I"=>"Slit","T"=>"T","V"=>"V","U"=>"Castle",_=>null};
      if(style==null || !MatchingNotches.TryPoint(doc,attributes,"curve_point",out var anchor) ||
        !double.TryParse(Meta("notch_length"),NumberStyles.Float,CultureInfo.InvariantCulture,out double depth) ||
        !double.IsFinite(depth) || depth<=0)return null;
      double.TryParse(Meta("notch_width"),NumberStyles.Float,CultureInfo.InvariantCulture,out double width);
      if(!double.IsFinite(width) || width<0 || style!="Slit" && width<=0)return null;
      double.TryParse(Meta("notch_offset"),NumberStyles.Float,CultureInfo.InvariantCulture,out double offset);
      if(offset>0 && style is "Slit" or "T")depth=Math.Min(depth,offset);
      bool NearAnchor(RhinoObject obj,out double parameter)
      {
        parameter=0;
        return obj.Geometry is Curve curve && curve.ClosestPoint(anchor,out parameter) &&
          curve.PointAt(parameter).DistanceTo(anchor)*scale<=tolerance;
      }
      var references=NativeNotchReferences(attributes);
      var sources=references.Distinct().Where(id=>objects.TryGetValue(id,out var obj) && NearAnchor(obj,out _)).Take(2).ToArray();
      // A joined sew curve replaces the old IDs; a later move can also leave the legacy point behind.
      if(sources.Length==0 && references.Length>0 && !references.Any(objects.ContainsKey))
      {
        var joined=objects.Values.Where(vSeam.IsJoinedAllowanceSource).ToArray();
        double cosine=Math.Cos(ConfiguredApproximationAngle());
        if(MatchingNotches.TryPoint(Meta("tangent_hint"),out var hint))
        {
          var direction=new Vector3d(hint.X,hint.Y,hint.Z);
          if(direction.Unitize())
            sources=joined.Where(obj=>NearAnchor(obj,out double parameter) &&
              Math.Abs(((Curve)obj.Geometry).TangentAt(parameter)*direction)>=cosine).Select(obj=>obj.Id).Take(2).ToArray();
        }
        if(sources.Length==0 && style is "V" or "Castle" && pieces.Length==1 &&
          pieces[0].Geometry is Curve stroke && stroke.TryGetPolyline(out var points) && points.Count>=3)
        {
          var chord=points[^1]-points[0];
          var mouth=points[0]+chord*.5;
          if(chord.Unitize())
          {
            var matches=new List<(Guid Id,Point3d Anchor)>();
            foreach(var obj in joined)
            {
              var curve=(Curve)obj.Geometry;
              if(!curve.ClosestPoint(mouth,out double t) || Math.Abs(curve.TangentAt(t)*chord)<cosine)continue;
              var point=curve.PointAt(t);
              if(Math.Abs(point.DistanceTo(mouth)-Math.Abs(offset))*scale<=tolerance)
                matches.Add((obj.Id,point));
            }
            if(matches.Count==1){sources=[matches[0].Id];anchor=matches[0].Anchor;}
          }
        }
      }
      if(sources.Length!=1)return null;
      anchor.Transform(transform);
      var effect=new XElement("Notch",new XAttribute("Style",style),new XAttribute("Depth",Number(depth*scale)),new XAttribute("Width",Number(width*scale)),
        new XAttribute("DistanceUnits",Meta("mode")=="percent"?"Fractional":"Native"),
        new XAttribute("ExecutionStyle",trim==NotchTrimMode.Trim && style is "V" or "Castle"?"Inline":"Discrete"),
        new XAttribute("Side",MatchingNotches.IsExternalType(type)?"External":"Internal"),
        new XAttribute("pieces",string.Join(";",pieces.Select(obj=>obj.Id.ToString("N")))),P(anchor));
      return new(sources[0],pieces.Select(obj=>obj.Id).ToArray(),effect);
    }

    private static IEnumerable<XElement> SerializeCurve(Curve curve,Tool tool,double tolerance,CurveConversionSettings? curveSettings=null)
    {
      if(ZeroLengthCurve(curve))yield break;
      curveSettings??=ReadCurveConversionSettings();
      if(!curve.IsValid)
      {curve.IsValidWithLog(out string reason);throw new InvalidOperationException("A prepared "+curve.GetType().Name+" curve is invalid: "+reason);}
      if(curve.IsLinear())
      {yield return WithTool(new XElement("Line",P(curve.PointAtStart),P(curve.PointAtEnd)),tool);yield break;}
      if(curve.TryGetCircle(out var circle))
      {
        yield return WithTool(new XElement("Circle",new XAttribute("x",Number(circle.Center.X)),new XAttribute("y",Number(circle.Center.Y)),
          new XAttribute("radius",Number(circle.Radius))),tool);yield break;
      }
      if(curve.TryGetArc(out var arc))
      {
        var start=curve.PointAtStart;var radius=start-arc.Center;var tangent=curve.TangentAtStart;
        double angle=Math.Atan2(start.Y-arc.Center.Y,start.X-arc.Center.X);
        double sweep=(radius.X*tangent.Y-radius.Y*tangent.X<0?-1:1)*arc.Angle;
        yield return WithTool(new XElement("Arc",new XAttribute("x",Number(arc.Center.X)),new XAttribute("y",Number(arc.Center.Y)),
          new XAttribute("radius",Number(arc.Radius)),new XAttribute("start",Number(angle)),new XAttribute("sweep",Number(sweep))),tool);yield break;
      }
      if(curve.TryGetPolyline(out var polyline))
      {yield return WithTool(new XElement("Polyline",new XAttribute("closed",curve.IsClosed?"true":"false"),polyline.Select(P)),tool);yield break;}
      XElement BezierRequest(IEnumerable<Point3d> points,bool closed,double approximationError)
      {
        string mode=curveSettings.Mode;
        if(mode is not ("NativeSpline" or "Bezier"))throw new InvalidOperationException("Choose NativeSpline or Bezier in vSettings / vExportPatternSmith / curve_mode.");
        var request=WithTool(new XElement("BezierGroup",new XAttribute("closed",closed),
          new XAttribute("tolerance",Number(tolerance-approximationError)),
          approximationError>0?new XAttribute("approximationError",Number(approximationError)):null,points.Select(P)),tool);
        ApplySplineConversion(request,mode=="NativeSpline",curveSettings.ThinError);
        return request;
      }

      if(curve is PolyCurve)
      {
        var segments=curve.DuplicateSegments();
        try
        {
          double angle=ConfiguredApproximationAngle();
          double cosine=Math.Cos(angle);
          int start=0;
          while(start<segments.Length)
          {
            int end=start+1;
            while(end<segments.Length && CanKeepSmoothJunction(segments[end-1],segments[end],tolerance,cosine))end++;
            if(end-start>1 && TryCombineSmoothControls(segments.AsSpan(start,end-start),tolerance,out var points,out var error))
              yield return BezierRequest(points,curve.IsClosed&&start==0&&end==segments.Length&&
                CanKeepSmoothJunction(segments[^1],segments[0],tolerance,cosine),error);
            else
              for(int i=start;i<end;i++)
                foreach(var entity in SerializeCurve(segments[i],tool,tolerance,curveSettings))yield return entity;
            start=end;
          }
        }
        finally{foreach(var segment in segments)segment.Dispose();}
        yield break;
      }

      var (controls,fitError)=CubicControls(curve,tolerance);
      yield return BezierRequest(controls,curve.IsClosed,fitError);
    }

    private static bool CanKeepSmoothJunction(Curve first,Curve second,double tolerance,double cosine) =>
      !first.IsClosed && !second.IsClosed &&
      first.PointAtEnd.DistanceTo(second.PointAtStart)<=tolerance/CubicFitToleranceDivisor &&
      first.TangentAtEnd*second.TangentAtStart>=cosine;

    private static bool TryCombineSmoothControls(ReadOnlySpan<Curve> segments,double tolerance,
      out List<Point3d> points,out double error)
    {
      points=[];error=0;
      try
      {
        foreach(var segment in segments)
        {
          var (controls,fit)=CubicControls(segment,tolerance);
          if(points.Count==0)points.AddRange(controls);
          else
          {
            fit+=points[^1].DistanceTo(controls[0]);
            points.AddRange(controls.Skip(1));
          }
          error=Math.Max(error,fit);
        }
        return error<tolerance;
      }
      catch(InvalidOperationException){return false;}
    }

    private static (List<Point3d> Controls,double Error) CubicControls(Curve curve,double tolerance)
    {
      using(var nurbs=curve.ToNurbsCurve())
      {
        if(nurbs!=null&&!nurbs.IsRational&&nurbs.Degree<=3&&(nurbs.Degree==3||nurbs.IncreaseDegree(3))&&
          nurbs.MakePiecewiseBezier(false)&&nurbs.Points.Count>=4&&(nurbs.Points.Count-1)%3==0)
        {
          return (nurbs.Points.Select(point=>point.Location).ToList(),0);
        }
      }
      return FitCubicControls(curve,tolerance);
    }

    private static double ConfiguredApproximationAngle()
    {
      double angle=Config(nameof(ApproximationAngleRadians),ApproximationAngleRadians);
      return double.IsFinite(angle)&&angle>0?angle:ApproximationAngleRadians;
    }

    private static (List<Point3d> Controls,double Error) FitCubicControls(Curve curve,double tolerance)
    {
      var failure=new InvalidOperationException("Could not fit a smooth "+curve.GetType().Name+" within the document tolerance.");
      double fit=Math.Max(RhinoMath.SqrtEpsilon,tolerance/CubicFitToleranceDivisor);
      if(fit*2>=tolerance)throw failure;
      var segments=BezierCurve.CreateCubicBeziers(curve,fit,ConfiguredApproximationAngle());
      if(segments==null||segments.Length==0)throw failure;
      var points=new List<Point3d>();
      double adjustment=0;
      try
      {
        foreach(var segment in segments)
        {
          if(segment==null||segment.ControlVertexCount!=4)throw failure;
          var start=segment.GetControlVertex3d(0);
          if(!start.IsValid)throw failure;
          if(points.Count==0)points.Add(start);
          else adjustment=Math.Max(adjustment,start.DistanceTo(points[^1]));
          for(int index=1;index<4;index++)
          {
            var point=segment.GetControlVertex3d(index);
            if(!point.IsValid)throw failure;
            points.Add(point);
          }
        }
      }
      finally{foreach(var segment in segments)segment?.Dispose();}
      var end=curve.IsClosed?curve.PointAtStart:curve.PointAtEnd;
      adjustment=Math.Max(adjustment,Math.Max(points[0].DistanceTo(curve.PointAtStart),points[^1].DistanceTo(end)));
      if(adjustment>fit)throw failure;
      points[0]=curve.PointAtStart;points[^1]=end;
      // Align seams exactly. A Bezier moves by at most the largest displacement of its controls.
      return (points,fit+adjustment);
    }

    private static void ApplySplineConversion(XElement curve,bool native,double thinError)
    {
      curve.SetAttributeValue("nativeSpline",native);
      curve.SetAttributeValue("thinError",Number(Math.Max(0,thinError-((double?)curve.Attribute("approximationError")??0))));
    }

    private static string ConfiguredTableLabelFont()
    {
      string family=Config(nameof(TableLabelFontFamily),TableLabelFontFamily).Trim();
      return family.Length==0?TableLabelFontFamily:family;
    }

    private static XElement WorkspaceMaterialUsageSettings(PatternSmithTargetVersion target,bool tablePreviews)
    {
      var display=NestWorkflow.ReadTableDisplayInches();
      var sections=NestWorkflow.TableSectionsInches();
      return new XElement("WorkspaceMaterialUsage",new XAttribute("fontFamily",ConfiguredTableLabelFont()),
        new XAttribute("minimumLabelHeight",Number(Math.Max(0,Config(nameof(MinimumTableLabelTextHeightInches),MinimumTableLabelTextHeightInches)))),
        new XAttribute("gap",Number(Math.Max(0,Config(nameof(WorkspaceGapInches),WorkspaceGapInches)))),
        new XAttribute("headerGap",Number(Math.Max(0,Config(nameof(OriginalWorkspaceHeaderGapInches),OriginalWorkspaceHeaderGapInches)))),
        new XAttribute("tablePreviews",tablePreviews),
        new XAttribute("tableDisplayWidth",Number(display.Width)),
        new XAttribute("tableDisplayLength",Number(display.Length)),
        new XAttribute("sectionStart",Number(sections.Start)),
        new XAttribute("sectionSpacing",Number(sections.Spacing)),
        new XAttribute("compactFractions",target!=PatternSmithTargetVersion.PatternSmith10And11),
        new XAttribute("yardDecimals",PatternSmithUsagePrecision.Clamp(Config(nameof(MaterialUsageYardsDecimals),MaterialUsageYardsDecimals))),
        new XAttribute("tableAllowance",Number(NestWorkflow.TableAllowanceForUnits(UnitSystem.Inches))),
        new XAttribute("legacyTableFontSizing",target==PatternSmithTargetVersion.PatternSmith10Only),
        new XAttribute("sharedStrokeText",target==PatternSmithTargetVersion.PatternSmith10And11));
    }

    private static XElement SerializeText(RhinoDoc doc,TextEntity text,Transform transform,Tool tool,double tolerance)
      =>SerializeTextCore(doc,text,transform,tool,tolerance,null);

    private static XElement SerializeTextCore(RhinoDoc doc,TextEntity text,Transform transform,Tool tool,double tolerance,string? fontFamily)
    {
      double displayHeight=text.TextHeight*AnnotationTextTransform.ResolveDisplayDimensionScale(doc,text,doc.Views.ActiveView?.ActiveViewport);
      Point3d center=text.Plane.Origin;
      if(text.TextHorizontalAlignment!=TextHorizontalAlignment.Center||text.TextVerticalAlignment!=TextVerticalAlignment.Middle)
      {
        var box=AnnotationTextTransform.TextBounds(text);
        if(!box.IsValid)throw new InvalidOperationException("Could not resolve a prepared text layout.");
        center=text.Plane.PointAt(box.Center.X,box.Center.Y);
      }
      var origin=transform*text.Plane.Origin;var x=transform*text.Plane.PointAt(1,0)-origin;
      var y=transform*text.Plane.PointAt(0,1)-origin;center=transform*center;
      if(Math.Abs(origin.Z)>tolerance||Math.Abs(x.Z)>tolerance||Math.Abs(y.Z)>tolerance)
        throw new InvalidOperationException("Prepared text is not in the export plane.");
      if(x.SquareLength<=0||y.SquareLength<=0)throw new InvalidOperationException("Prepared text has an invalid transform.");
      double textTolerance=Config(nameof(TextTransformRelativeTolerance),TextTransformRelativeTolerance);
      if(Math.Abs(x.Length-y.Length)>textTolerance*Math.Max(x.Length,y.Length)||
        Math.Abs(x*y)>textTolerance*x.Length*y.Length)
        throw new InvalidOperationException("Nonuniformly scaled or skewed text cannot be exported as native PatternSmith text.");
      bool mirrorY=Vector3d.CrossProduct(x,y).Z<0;
      string content=fontFamily==null?NestTableMeasurements.PlainFractions(text.PlainText).ToUpperInvariant().Replace('\u201c','"').Replace('\u201d','"'):text.PlainText;
      var entity=new XElement("Text",new XAttribute("x",Number(center.X)),new XAttribute("y",Number(center.Y)),
        new XAttribute("rotation",Number(Math.Atan2(x.Y,x.X))),new XAttribute("height",Number(displayHeight*x.Length)),
        new XAttribute("characterRotation","0"),new XAttribute("mirrorY",mirrorY?"true":"false"),content);
      if(fontFamily!=null)entity.SetAttributeValue("fontFamily",fontFamily);
      return WithTool(entity,tool);
    }

    private static Tool ResolveTool(RhinoDoc doc,ObjectAttributes attributes,Color color)
    {
      string layer=attributes.LayerIndex>=0&&attributes.LayerIndex<doc.Layers.Count?doc.Layers[attributes.LayerIndex].Name.Trim():string.Empty;
      string path=attributes.LayerIndex>=0&&attributes.LayerIndex<doc.Layers.Count?doc.Layers[attributes.LayerIndex].FullPath:layer;
      var resolved=DefaultToolForLayer(layer,color);
      return resolved with {SourceLayer=path};
    }

    private static Tool DefaultToolForLayer(string layer,Color color)
    {
      switch(layer.ToUpperInvariant())
      {
        case "CUT":case "CUT1":return new("Cut",PrimaryToolIndex);
        case "CUT2":return new("Cut",PrimaryToolIndex+1);
        case "PLOT":case "MARK":return new("Mark",PrimaryToolIndex);
        case "REF":case "REFERENCE":return new("Reference",PrimaryToolIndex);
        case "PUNCH":return new("Punch",PrimaryToolIndex);
        case "DRILL":return new("Drill",PrimaryToolIndex);
        case "CREASE":return new("Crease",PrimaryToolIndex);
        case "PRINT":return new("Print",PrimaryToolIndex);
      }
      if(color.R==255&&color.G==0&&color.B==0)return new("Cut",PrimaryToolIndex);
      if(color.R==255&&color.G==0&&color.B==255)return new("Cut",PrimaryToolIndex+1);
      if(color.R==0&&color.G==255&&color.B==0)return new("Mark",PrimaryToolIndex);
      if(color.R==255&&color.G==255&&color.B==0)return new("Reference",PrimaryToolIndex);
      return new("Unmapped",PrimaryToolIndex);
    }

    private static Color ObjectColor(RhinoDoc doc,ObjectAttributes attributes,Color? parent)
    {
      if(attributes.ColorSource==ObjectColorSource.ColorFromObject)return attributes.ObjectColor;
      if(attributes.ColorSource==ObjectColorSource.ColorFromParent&&parent.HasValue)return parent.Value;
      return attributes.LayerIndex>=0&&attributes.LayerIndex<doc.Layers.Count?doc.Layers[attributes.LayerIndex].Color:attributes.ObjectColor;
    }
    private static XElement P(Point3d point)=>new("P",new XAttribute("x",Number(point.X)),new XAttribute("y",Number(point.Y)));
    private static void SetToolAttributes(XElement entity,string process,int index)
    {entity.SetAttributeValue("tool",process);entity.SetAttributeValue("index",index);}
    private static XElement WithTool(XElement entity,Tool tool)
    {SetToolAttributes(entity,tool.Process,tool.Index);if(tool.SourceLayer!=null)entity.SetAttributeValue("sourceLayer",tool.SourceLayer);return entity;}
    private static void ValidateToolMappings(XElement root)
    {
      foreach(var entity in root.Elements("Table").Elements("Pattern").Descendants().Where(entity=>entity.Parent?.Name=="Pattern"
        && entity.Name!="EffectSet" || entity.Attribute("tool")!=null))
        if(!ToolProcesses.Contains((string?)entity.Attribute("tool"),StringComparer.Ordinal)||!int.TryParse((string?)entity.Attribute("index"),out int index)||index<0||index>MaximumToolIndex)
          throw new InvalidOperationException("Choose a PatternSmith tool for layer '"+((string?)entity.Attribute("sourceLayer")??"unknown")+"'.");
    }

    private sealed class ExportMappingDialog:Eto.Forms.Dialog<bool>
    {
      private sealed class MaterialMappingRow(string name,XElement[] tables,CatalogMaterial? material,bool needsReview,string previousMapping)
      {
        internal string Name {get;}=name;
        internal XElement[] Tables {get;}=tables;
        internal CatalogMaterial? Material {get;set;}=material;
        internal bool NeedsReview {get;set;}=needsReview;
        internal string PreviousMapping {get;set;}=previousMapping;
        internal string CustomId {get;set;}=string.Empty;
        internal Eto.Forms.GridItem Item {get;}=new();
      }
      private sealed record CatalogFolder(string Path);
      private sealed class ProjectMaterialChoice { }
      private readonly XElement _request;
      private readonly RhinoDoc? _document;
      private CatalogResult _catalog;
      private readonly JsonObject _saved;
      private readonly Dictionary<string,JsonNode?> _selectionPreferences=new(StringComparer.OrdinalIgnoreCase);
      private readonly List<MaterialMappingRow> _materials=[];
      private readonly Eto.Forms.GridView _materialGrid=new(){AllowMultipleSelection=false,AllowEmptySelection=false,ShowHeader=true};
      private readonly Eto.Forms.TreeGridView _catalogTree=new(){AllowMultipleSelection=false,AllowEmptySelection=true,ShowHeader=true};
      private Eto.Forms.TreeGridItem? _displayedCatalogChoice;
      private readonly Eto.Forms.SearchBox _materialSearch=new(){PlaceholderText="Search library"};
      private readonly Eto.Forms.Label _materialSummary=new(){Wrap=Eto.Forms.WrapMode.Word};
      private readonly Eto.Forms.ImageView _materialSummarySwatch=new(){Visible=false};
      private readonly Eto.Drawing.Icon _folderIcon=Eto.Drawing.SystemIcons.Get(Eto.Drawing.SystemIconType.CloseDirectory,Eto.Drawing.SystemIconSize.Small);
      private readonly Dictionary<CatalogMaterial,Eto.Forms.TreeGridItem> _materialNodes=[];
      private readonly Dictionary<string,Eto.Forms.TreeGridItem> _folderNodes=new(StringComparer.OrdinalIgnoreCase);
      private Eto.Forms.TreeGridItem _treeRoot=new(),_projectMaterialNode=new();
      private bool _syncingMaterials,_treeInitialized;
      private readonly JsonObject _customColors;
      private readonly JsonObject _materialBaselines=new();
      private readonly IReadOnlyDictionary<string,string> _customIds;
      private readonly PreparationControls _preparation;
      private readonly FillControl[] _fills=[];
      private readonly ProjectPlotControls? _plotOptions;
      internal IReadOnlyDictionary<string,bool>? ProjectPlotOverrides=>_plotOptions?.Overrides;
      internal PreparationConfiguration Preparation=>_preparation.Values;
      private sealed class LayerToolMapping(string layer,XElement[] entities,ToolPicker picker,Eto.Forms.Control label)
      {
        internal readonly string Layer=layer;
        internal readonly XElement[] Entities=entities;
        internal readonly ToolPicker Picker=picker;
        internal readonly Eto.Forms.TableLayout View=LayerMapRow(label,picker.Choice,picker.Details);
        internal readonly Dictionary<string,string?> CutterSelections=new(StringComparer.OrdinalIgnoreCase);
        internal ConfiguredTool? Selected=>Picker.Selected;
      }
      private readonly List<LayerToolMapping> _tools=[];
      private readonly Dictionary<int,Eto.Drawing.Bitmap> _swatches=[];
      private readonly ToolConfiguration _configuredTools;
      private ConfiguredCutter? _activeCutter;
      private IReadOnlyList<ConfiguredTool> ActiveTools=>_activeCutter?.Tools??_configuredTools.Tools;
      private readonly Eto.Forms.DropDown _cutterPicker=new(){ToolTip="Show tools compatible with this configured cutter. This does not change PatternSmith's selected machine."};
      private readonly Eto.Forms.Label _emptyLayerMap=new(){Text="No layers to map."};
      private Eto.Forms.Control? _layerMapHeader;
      private readonly Eto.Forms.TabControl _mappingTabs=new();
      private readonly IReadOnlyDictionary<Guid,ExportTable>? _sourceTables;
      private PreviewDisplay.ObjectHighlighter? _plotTableHighlighter;
      private readonly Eto.Forms.ComboBox _outputPath=new(){ReadOnly=false,AutoComplete=false,ToolTip="Destination .project file. Enter a filename, choose a successful recent export, or browse; source geometry is unchanged."};
      private readonly Eto.Forms.Button _browse=new(){Text="Browse..."};
      private readonly Eto.Forms.DropDown _targetVersion=new(){DataStore=new[]{"PatternSmith 10 + 11","PatternSmith 11","PatternSmith 10 only"},
        ToolTip="PatternSmith 10 + 11: editable stroke text for files opened in both versions.\nPatternSmith 11: regular fonts sized for PS11; they appear oversized in PS10.\nPatternSmith 10 only: regular fonts sized for PS10; they appear tiny in PS11."};
      private readonly Eto.Forms.Label _catalogSource=new();
      private readonly Eto.Forms.Button _reconnect=new(){Text="Reconnect",ToolTip="Reload the PatternSmith material library without closing this window. Failed connections leave existing choices unchanged."};
      private readonly System.Diagnostics.Stopwatch _catalogRetryClock=System.Diagnostics.Stopwatch.StartNew();
      private Task<CatalogResult>? _catalogTask;
      private CancellationTokenSource? _catalogCancel;
      private bool _catalogManualReconnect,_catalogReconnectNeeded;
      internal string OutputPath=>NormalizeProjectPath(_outputPath.Text);
      private PatternSmithTargetVersion TargetVersion=>_targetVersion.SelectedIndex<0?DefaultTargetVersion:(PatternSmithTargetVersion)_targetVersion.SelectedIndex;
      private readonly Eto.Forms.DropDown _curves=new(){DataStore=new[]{"NativeSpline","Bezier"}};
      private readonly Eto.Forms.NumericStepper _curveError=new(){MinValue=0,MaxValue=double.MaxValue,DecimalPlaces=CurveErrorDecimalPlaces,Increment=CurveErrorIncrementInches,Width=MappingWidthColumnWidth,
        ToolTip="PatternSmith Thin maximum error in inches. Zero disables thinning; Bezier output is not thinned."};
      private readonly Eto.Forms.Label _status=new();
      private readonly Eto.Forms.ProgressBar _progress=new(){MinValue=0,MaxValue=100};
      private readonly Eto.Forms.Button _export=new(){Text="Export"},_cancel=new(){Text="Cancel"};
      private readonly Eto.Forms.UITimer _progressTimer=new();
      private readonly System.Diagnostics.Stopwatch _exportClock=new();
      private readonly ExportTimeEstimate _timing=new();
      private CancellationTokenSource? _exportCancel;
      private string _stage="Ready to export";
      private string _statusMessage="Ready to export";
      private bool _busy,_choosingDestination;
      private Guid[] _unsupportedSources=[];
      private Dictionary<Guid,GeometryBase> _unsupportedGeometry=[];
      private PreviewDisplay.ObjectHighlighter? _unsupportedHighlighter;
      private readonly Eto.Forms.UITimer _conversionTimer=new();
      private readonly System.Diagnostics.Stopwatch _conversionChanged=new(),_conversionClock=new();
      private readonly List<Task> _conversionTasks=[];
      private readonly bool _persistentConversionCache;
      private readonly string _conversionCacheRoot;
      private CancellationTokenSource? _conversionCancel;
      private Task? _conversionTask;
      private string? _conversionFingerprint;
      private string _conversionStage="Preparing curves";
      private int _conversionGeneration,_conversionPercent;
      private bool _conversionPending,_preparingConversion,_conversionNotified,_conversionClosed,_waitingForConversion;
      private bool _conversionOwnsStatus=true;
      private XDocument? _preparedRequest;
      private string? _preparedFingerprint;
      private string? _preparedSourceFingerprint;
      private string? _nativeProject;
      private XDocument? _nativeProjectRequest;
      private sealed class NativeProjectJob(XDocument request,string path,CancellationTokenSource cancellation)
      {
        internal readonly XDocument Request=request;
        internal readonly string Path=path;
        internal readonly CancellationTokenSource Cancellation=cancellation;
        internal Task Work=Task.CompletedTask;
        internal int BoxFallbackCount;
        internal int EdgeNotchMoveCount;
      }
      private NativeProjectJob? _nativeJob;
      private string? _nativeMappingFingerprint;
      private readonly System.Diagnostics.Stopwatch _nativeChanged=new();
      private bool _nativePending;
      private Exception? _preparationError;
      private readonly System.Diagnostics.Stopwatch _responsiveClock=System.Diagnostics.Stopwatch.StartNew();
      private readonly Eto.Forms.Panel _findings=new(){Visible=false};
      private readonly Eto.Forms.CheckBox _previewDelete=new(){Text="Preview Delete",Enabled=false,ToolTip="Toggle the geometry that would remain after Delete. Originals and the export decision are unchanged; turn Highlight off for an unobstructed result."};
      private readonly Eto.Forms.CheckBox _highlightFindings=new(){Text="Highlight",ToolTip="Show or hide cleanup finding markers, including markers over a deletion preview."};
      private vExportDXF.ExportCleanupFeedback? _cleanupReview;
      private bool _changingFindingDisplay;
      private readonly Eto.Forms.Label _findingCounts=new(),_findingNotice=new(){Wrap=Eto.Forms.WrapMode.Word};
      private readonly Eto.Forms.Button _deleteFindings=new(){Text="Delete",ToolTip="Remove findings from temporary export copies only. Originals remain unchanged."},_ignoreFindings=new(){Text="Ignore"};
      private readonly Eto.Forms.Button _proceedMixedFaces=new(){Text="Proceed",Visible=false,ToolTip="Export this table with its mixed cutting-side instructions. Do not mirror or move its parts."};
      private readonly Eto.Forms.Button _retryBox=new(){Text="Retry with Box",Visible=false,ToolTip="Use Box only for failed nesting perimeters in this export. Keep all cutting paths and placed copies unchanged."};
      private bool _useBoxForAttempt;
      private bool _mixedFacesApproved;
      private bool _waitingForFindings,_findingAnswered;
      private vCleanup.ExportCleanupAction? _findingDecision,_nextCleanupAction;
      private bool _progressTimerDisposed;
      internal Func<ExportMappingDialog,ExportDestination?,Result>? ExecuteExport {get;set;}
      internal Func<ExportMappingDialog,CancellationToken,Action<int,string>,XDocument>? PrepareConversion {get;set;}
      internal Func<string>? PreparationSourceFingerprint {get;set;}
      internal Func<CancellationToken,CatalogResult> ReadCatalog {get;set;}=LoadMaterialCatalog;
      internal CancellationToken ExportToken=>_exportCancel?.Token??CancellationToken.None;
      internal void SetTimingWorkload(XElement request)=>_timing.SetNativeWorkload(request);
      internal void ReportProgress(int percent,string stage)
      {
        _stage=stage;_progress.Value=Math.Clamp(percent,0,100);
        string Duration(TimeSpan value)=>(int)value.TotalMinutes+":"+value.Seconds.ToString("00",CultureInfo.InvariantCulture);
        _timing.Observe(percent,stage,_exportClock.Elapsed.TotalSeconds);
        SetStatusMessage(stage+Environment.NewLine+"Elapsed "+Duration(_exportClock.Elapsed)+" | Remaining "+_timing.Remaining(_exportClock.Elapsed.TotalSeconds));
      }
      private readonly bool _clipboard;
      internal ExportMappingDialog(XElement request,CatalogResult catalog,IReadOnlyDictionary<string,string>? customIds=null,string? outputPath=null,ToolConfiguration? configuredTools=null,RhinoDoc? doc=null,bool clipboard=false,IReadOnlyDictionary<Guid,ExportTable>? sourceTables=null)
      {
        _clipboard=clipboard;
        _sourceTables=sourceTables;
        _request=request;_catalog=catalog;_document=doc;_catalogReconnectNeeded=!catalog.Identity.StartsWith("server:",StringComparison.Ordinal);
        _persistentConversionCache=Config(nameof(CacheSplineConversions),CacheSplineConversions);
        _conversionCacheRoot=_persistentConversionCache
          ?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),RuntimeFolderName,BuilderFolderName,SplineCacheFolderName)
          :Path.Combine(Path.GetTempPath(),RuntimeFolderName,BuilderFolderName,"SplineSession",Guid.NewGuid().ToString("N"));
        _preparation=new(doc,_curves,_curveError,clipboard);
        _catalogSource.Text="Materials: "+catalog.Source;_reconnect.Click+=(_,_)=>ReconnectCatalog();
        _configuredTools=configuredTools??ReadConfiguredTools();
        _activeCutter=SelectedCutter(_configuredTools);
        _saved=ToolsOptionStore.Read("vExportPatternSmith",section=>ToolsOptionStore.Clone(section) as JsonObject??new());
        _targetVersion.SelectedIndex=(int)ReadTargetVersion(_saved);
        StyleDisabledDropdown(_targetVersion);
        StyleDisabledDropdown(_cutterPicker);
        StyleDisabledDropdown(_outputPath);
        _highlightFindings.Checked=ToolsOptionStore.TryGetBool(_saved,"highlight_findings",out bool showFindings)?showFindings:Config(nameof(DefaultHighlightFindings),DefaultHighlightFindings);
        _outputPath.DataStore=RecentOutputPaths(_saved);
        _outputPath.Text=outputPath??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),DefaultFileStem+".project");
        _browse.Click+=(_,_)=>BrowseDestination();
        _customIds=customIds??PatternSmithMaterialIdentity.Allocate(AssignedMaterialTables(request).Attributes("material").Select(attribute=>attribute.Value),
          catalog.ReservedIds.Concat(catalog.Materials.Select(material=>material.Id)),new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase));
        _customColors=ToolsOptionStore.Clone(_saved["custom_colors"]) as JsonObject??new();
        var globalMaterials=MaterialLibrary.LoadMaterialPresets().ToDictionary(material=>material.Name,StringComparer.OrdinalIgnoreCase);
        Title=clipboard?"Copy to PatternSmith":"PatternSmith Export";Padding=MappingSpacing;Resizable=true;
        if(clipboard)_export.Text="Copy";
        ClientSize=new Eto.Drawing.Size(Math.Max(400,Config(nameof(MappingDialogWidth),MappingDialogWidth)),Math.Max(280,Config(nameof(MappingDialogHeight),MappingDialogHeight)));
        _curves.SelectedIndex=ReadCurveMode()=="Bezier"?1:0;
        _curveError.Value=ReadCurveError();_curveError.Enabled=_curves.SelectedIndex==0;_curves.SelectedIndexChanged+=(_,_)=>_curveError.Enabled=_curves.SelectedIndex==0;
        _materialGrid.Height=Math.Max(1,Config(nameof(MappingOverviewHeight),MappingOverviewHeight));
        _materialGrid.Columns.Add(new Eto.Forms.GridColumn {HeaderText="Rhino material -> PS material",DataCell=new Eto.Forms.TextBoxCell(0),
          Width=Config(nameof(MappingNameColumnWidth),MappingNameColumnWidth)*2+Config(nameof(MappingGroupColumnWidth),MappingGroupColumnWidth),Resizable=true,Expand=true});
        _materialGrid.Columns.Add(new Eto.Forms.GridColumn {HeaderText="ID",DataCell=new Eto.Forms.TextBoxCell(1),Width=Config(nameof(MappingIdColumnWidth),MappingIdColumnWidth),Resizable=true});
        _materialGrid.ToolTip="Select a Rhino material to reveal its current library mapping. Choose a material leaf below to change that row.";
        foreach(var group in AssignedMaterialTables(request).GroupBy(table=>(string)table.Attribute("material")!,StringComparer.OrdinalIgnoreCase))
        {
          string name=group.Key;
          var presetLink=globalMaterials.GetValueOrDefault(name)?.PatternSmith;
          var saved=InitialMaterialPreference(_saved,name,presetLink);
          _materialBaselines[name]=MaterialLibrary.PatternSmithJson(presetLink);
          _selectionPreferences[name]=ToolsOptionStore.Clone(saved);
          var matched=MatchMaterial(name,saved,catalog);
          string previous=saved is JsonObject old?string.Join(" / ",new[]{old["group"]?.GetValue<string>(),old["name"]?.GetValue<string>(),old["id"]?.GetValue<string>()}.Where(value=>!string.IsNullOrEmpty(value))):saved?.ToString()??"";
          var row=new MaterialMappingRow(name,group.ToArray(),matched,MaterialNeedsReview(name,saved,matched,catalog),previous);
          row.CustomId=_customIds[name];
          row.Item.Tag=row;UpdateMappingValues(row);_materials.Add(row);
        }
        _materialGrid.DataStore=_materials.Select(row=>row.Item).ToArray();
        _catalogTree.Columns.Add(new Eto.Forms.GridColumn {HeaderText="Library folders / materials",DataCell=new Eto.Forms.ImageTextCell(0,1),Width=Config(nameof(MappingNameColumnWidth),MappingNameColumnWidth),Resizable=true,Expand=true});
        _catalogTree.Columns.Add(new Eto.Forms.GridColumn {HeaderText="Width (in)",DataCell=new Eto.Forms.TextBoxCell(2),Width=Config(nameof(MappingWidthColumnWidth),MappingWidthColumnWidth),Resizable=true});
        _catalogTree.Columns.Add(new Eto.Forms.GridColumn {HeaderText="ID",DataCell=new Eto.Forms.TextBoxCell(3),Width=Config(nameof(MappingIdColumnWidth),MappingIdColumnWidth),Resizable=true});
        _catalogTree.ToolTip="Folders preserve the library hierarchy. Selecting a material assigns it to the selected Rhino material; selecting a folder does not change the mapping.";
        MaterialLibrary.PatternSmithReference? Reference(CatalogMaterial? material)=>material==null?null:new(material.Id,material.Name,material.Group,_catalog.Identity);
        MaterialAppearance.Grid(_materialGrid,0,item=>item is Eto.Forms.GridItem {Tag:MaterialMappingRow row}?Reference(row.Material):null,
          item=>item is Eto.Forms.GridItem {Tag:MaterialMappingRow row}?MappingSwatch(row):null);
        MaterialAppearance.Grid(_catalogTree,0,item=>item is Eto.Forms.TreeGridItem {Tag:CatalogMaterial material}?Reference(material):null);
        _materialGrid.SelectionChanged+=(_,_)=>CurrentMaterialChanged();
        _catalogTree.SelectedItemChanged+=(_,_)=>CatalogMaterialChanged();
        _materialSearch.TextChanged+=(_,_)=>BuildCatalogTree();
        BuildCatalogTree();if(_materials.Count>0)_materialGrid.SelectedRow=0;CurrentMaterialChanged();
        Shown+=(_,_)=>CurrentMaterialChanged();
        var materials=new Eto.Forms.TableLayout {Padding=MappingSpacing,Spacing=new Eto.Drawing.Size(MappingSpacing,MappingSpacing),Rows={
          new Eto.Forms.TableRow(new Eto.Forms.TableCell(_materialGrid,true)),
          new Eto.Forms.TableRow(new Eto.Forms.TableCell(new Eto.Forms.TableLayout {Spacing=new Eto.Drawing.Size(MappingSpacing,0),
            Rows={new Eto.Forms.TableRow(_materialSummarySwatch,new Eto.Forms.TableCell(_materialSummary,true))}},true)),
          new Eto.Forms.TableRow(new Eto.Forms.TableCell(_materialSearch,true)),
          new Eto.Forms.TableRow(new Eto.Forms.TableCell(_catalogTree,true)){ScaleHeight=true}}};
        foreach(var group in MappedLayerGroups(request))
        {
          var (available,selected)=LayerChoices(group.Key,group.First());
          var picker=new ToolPicker(available,selected,Swatch);
          var color=uint.TryParse((string?)group.First().Attribute("layerColor"),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var argb)?Eto.Drawing.Color.FromArgb(unchecked((int)argb)):Eto.Drawing.Colors.Gray;
          var layerImage=Swatch(color);
          var layer=new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Horizontal,Spacing=MappingSpacing/2,Width=MappingNameColumnWidth,Items={new Eto.Forms.ImageView {Image=layerImage},new Eto.Forms.Label {Text=group.Key,ToolTip=group.Key,Wrap=Eto.Forms.WrapMode.Word,Width=Math.Max(1,MappingNameColumnWidth-layerImage.Width-MappingSpacing/2)}}};
          _tools.Add(new LayerToolMapping(group.Key,group.ToArray(),picker,layer));
        }
        var tabs=_mappingTabs;
        tabs.Pages.Add(new Eto.Forms.TabPage {Text="Materials map",Content=materials});
        tabs.Pages.Add(new Eto.Forms.TabPage {Text="Layers map",Content=CreateLayerMapView()});
        tabs.Pages.Add(new Eto.Forms.TabPage {Text="Preparation",Content=_preparation});
        if(!clipboard)
        {
          _fills=[new("Pattern",PatternFillKey,_saved),new("Quota",QuotaFillKey,_saved,quota:true),new("Copy",CopyFillKey,_saved)];
          var fillLayout=new Eto.Forms.TableLayout {Padding=MappingSpacing,Spacing=new Eto.Drawing.Size(MappingSpacing,MappingSpacing)};
          foreach(var fill in _fills)fillLayout.Rows.Add(fill.Row());
          fillLayout.Rows.Add(new Eto.Forms.TableRow {ScaleHeight=true});
          tabs.Pages.Add(new Eto.Forms.TabPage {Text="Appearance",Content=new Eto.Forms.Scrollable {Content=fillLayout,ExpandContentWidth=true}});
          _plotOptions=new ProjectPlotControls(_saved,request,doc,_sourceTables);
          tabs.Pages.Add(new Eto.Forms.TabPage {Text="Plot / Cut",Content=_plotOptions});
          _plotOptions.TableHighlightChanged+=UpdatePlotTableHighlight;
          tabs.SelectedIndexChanged+=(_,_)=>UpdatePlotTableHighlight();
        }
        _preparation.RemoveGrainChanged+=(_,_)=>UpdateToolAvailability();UpdateToolAvailability();
        _status.Wrap=Eto.Forms.WrapMode.Word;SetStatusMessage(_stage);
        _status.Load+=(_,_)=>{if(_status.ControlObject is System.Windows.FrameworkElement native)native.MinHeight=Math.Max(1,Config(nameof(ProgressStatusHeight),ProgressStatusHeight));};
        _progressTimer.Interval=Math.Max(1,Config(nameof(ProgressTickMilliseconds),ProgressTickMilliseconds))/1000d;
        _progressTimer.Elapsed+=(_,_)=>{if(_busy)ReportProgress(_progress.Value,_stage);};
        _export.Click+=(_,_)=>ApplyMappings();_cancel.Click+=(_,_)=>{if(_busy){_exportCancel?.Cancel();_conversionCancel?.Cancel();_cancel.Enabled=false;ReportProgress(_progress.Value,"Cancelling export...");}else Close(false);};
        _retryBox.Click+=(_,_)=>ApplyMappings(useBox:true);
        DefaultButton=_export;AbortButton=_cancel;
        _deleteFindings.Click+=(_,_)=>
        {
          if(_busy&&!_waitingForFindings)return;
          if(_waitingForFindings){_findingDecision=vCleanup.ExportCleanupAction.Delete;_findingAnswered=true;}
          else{_nextCleanupAction=vCleanup.ExportCleanupAction.Delete;_preparedRequest=null;_preparedFingerprint=null;_conversionFingerprint=null;CheckConversion(true);}
        };
        _ignoreFindings.Click+=(_,_)=>
        {
          if(_waitingForFindings){_findingDecision=vCleanup.ExportCleanupAction.Ignore;_findingAnswered=true;}
          else DismissFindingControls(_statusMessage);
        };
        _previewDelete.CheckedChanged+=(_,_)=>UpdateFindingDisplay();_highlightFindings.CheckedChanged+=(_,_)=>UpdateFindingDisplay();
        _proceedMixedFaces.Click+=(_,_)=>_mixedFacesApproved=true;
        _findings.Content=new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Horizontal,Spacing=MappingSpacing,VerticalContentAlignment=Eto.Forms.VerticalAlignment.Center,Items={_previewDelete,_highlightFindings,_deleteFindings,_ignoreFindings}};
        Closing+=(_,e)=>{if(_busy){e.Cancel=true;_exportCancel?.Cancel();}};
        Closed+=(_,_)=>{if(_conversionClosed)return;_conversionClosed=true;ReleaseCleanupReview();StopCatalogReconnect();ClearUnsupportedHighlights();ClearPlotTableHighlight();StopConversion();_conversionTimer.Stop();_conversionTimer.Dispose();ReleaseConversionCache();ReleaseNativeProject();_progressTimer.Stop();_progressTimer.Dispose();_progressTimerDisposed=true;foreach(var row in _tools)row.Picker.Release();foreach(var swatch in _swatches.Values)swatch.Dispose();_swatches.Clear();};
        _conversionTimer.Interval=Math.Max(1,Config(nameof(ProgressTickMilliseconds),ProgressTickMilliseconds))/1000d;
        _conversionTimer.Elapsed+=(_,_)=>{CheckCatalogReconnect();CheckConversion();};
        Shown+=(_,_)=>{_conversionTimer.Start();if(PrepareConversion!=null)Eto.Forms.Application.Instance.AsyncInvoke(()=>CheckConversion(true));};
        ExecuteState=busy=>
        {
          foreach(var page in tabs.Pages)SetScrollablePaneEditable(page.Content,!busy);
          _outputPath.Enabled=_browse.Enabled=_targetVersion.Enabled=_findings.Enabled=_materialSearch.Enabled=!busy;
          _reconnect.Enabled=!busy&&_catalogTask==null;
          _curves.Enabled=!busy;_curveError.Enabled=!busy&&_curves.SelectedIndex==0;
          _export.Enabled=_retryBox.Enabled=!busy;_cancel.Enabled=true;
          if(busy)_catalogTree.Enabled=true;else CurrentMaterialChanged();
          UpdateToolAvailability();
        };
        Content=new Eto.Forms.TableLayout {Spacing=new Eto.Drawing.Size(MappingSpacing,MappingSpacing),Rows={
          new Eto.Forms.TableRow(clipboard
            ?new Eto.Forms.TableLayout {Spacing=new Eto.Drawing.Size(MappingSpacing,0),Rows={new Eto.Forms.TableRow(new Eto.Forms.TableCell(_catalogSource,true),_reconnect)}}
            :new Eto.Forms.TableLayout {Spacing=new Eto.Drawing.Size(MappingSpacing,MappingSpacing),Rows={
              new Eto.Forms.TableRow(new Eto.Forms.Label {Text="File",VerticalAlignment=Eto.Forms.VerticalAlignment.Center},
                new Eto.Forms.TableCell(new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Horizontal,Spacing=MappingSpacing,VerticalContentAlignment=Eto.Forms.VerticalAlignment.Center,
                  Items={new Eto.Forms.StackLayoutItem(_outputPath,true),_browse}},true)),
              new Eto.Forms.TableRow(new Eto.Forms.Label {Text="Export to",VerticalAlignment=Eto.Forms.VerticalAlignment.Center},
                new Eto.Forms.TableCell(new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Horizontal,Spacing=MappingSpacing,VerticalContentAlignment=Eto.Forms.VerticalAlignment.Center,
                  Items={_targetVersion,new Eto.Forms.StackLayoutItem(_catalogSource,true),_reconnect}},true))}}),
          new Eto.Forms.TableRow(new Eto.Forms.TableCell(tabs,true)){ScaleHeight=true},
          new Eto.Forms.TableRow(_progress),
          new Eto.Forms.TableRow(new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Horizontal,Spacing=MappingSpacing,VerticalContentAlignment=Eto.Forms.VerticalAlignment.Center,
            Items={new Eto.Forms.StackLayoutItem(_status,true),_findings,_proceedMixedFaces,_retryBox,_export,_cancel}})}};
      }
      private static void SetScrollablePaneEditable(Eto.Forms.Control? page,bool editable)
      {
        var pane=page as Eto.Forms.Scrollable??(page as Eto.Forms.Panel)?.Content as Eto.Forms.Scrollable;
        if(pane?.Content is {} content)content.Enabled=editable;
      }
      internal string ConversionFingerprint()
      {
        return PreparationFingerprint()+"|"+_curves.SelectedIndex+"|"+Number(_curveError.Value);
      }
      private string PreparationFingerprint()=>System.Text.Json.JsonSerializer.Serialize(Preparation);
      internal XDocument PreparedRequest()
      {
        if(_preparedRequest==null||_preparedFingerprint!=PreparationFingerprint())
          throw new InvalidOperationException("Export preparation is not ready: "+(_preparationError?.Message??"wait for preparation to finish"),_preparationError);
        var copy=new XDocument(_preparedRequest);ApplyConversionSettings(copy.Root!);
        copy.Root!.SetAttributeValue("boxPerimeterFallback",_useBoxForAttempt||_preparation.BoxPerimeterFallback?true:null);
        copy.Root.SetAttributeValue("edgeNotchMoveInches",_preparation.EdgeNotchMoveInches>0?Number(_preparation.EdgeNotchMoveInches):null);
        return copy;
      }
      internal string PrepareNativeProject(XDocument request,Action<XDocument,string,CancellationToken,Action<int,string>>? build=null)
      {
        request.Root!.Attribute("prepareSplinesOnly")?.Remove();
        CompleteNativeProject();
        if(SameNativeRequest(_nativeProjectRequest,request)&&_nativeProject!=null&&File.Exists(_nativeProject))
        {ExportToken.ThrowIfCancellationRequested();ReportProgress(99,"Prepared export ready");return _nativeProject;}
        if(!SameNativeRequest(_nativeJob?.Request,request))StartNativeProject(request,build);
        try
        {
          while(_nativeJob is {Work.IsCompleted:false})
          {ExportToken.ThrowIfCancellationRequested();RhinoApp.Wait();Thread.Sleep(Math.Max(1,Config(nameof(BuilderPollMilliseconds),BuilderPollMilliseconds)));}
          ExportToken.ThrowIfCancellationRequested();CompleteNativeProject();
          if(!SameNativeRequest(_nativeProjectRequest,request)||_nativeProject==null||!File.Exists(_nativeProject))
            throw new IOException("The prepared export file was not created.");
          return _nativeProject;
        }
        catch{ReleaseNativeProject();throw;}
      }
      private static bool SameNativeRequest(XDocument? prepared,XDocument requested)=>
        prepared!=null&&XNode.DeepEquals(prepared.Root,requested.Root);
      private string MappingFingerprint()=>System.Text.Json.JsonSerializer.Serialize(new
      {
        target=TargetVersion,boxFallback=_preparation.BoxPerimeterFallback,edgeNotchMove=_preparation.EdgeNotchMoveInches,
        fills=FillRequest()?.ToString(SaveOptions.DisableFormatting),tablePlot=_plotOptions?.TableFingerprint,
        usage=_clipboard?null:WorkspaceMaterialUsageSettings(TargetVersion,_preparation.IncludeWorkspaceTablePreviews).ToString(SaveOptions.DisableFormatting),
        materials=_materials.Select(row=>new {row.Name,row.CustomId,row.NeedsReview,catalogId=row.Material?.Id,catalogName=row.Material?.Name,settings=row.Material?.Settings.ToString(SaveOptions.DisableFormatting)}),
        cutter=_activeCutter?.Id,tools=_tools.Where(ToolIsRequired).Select(row=>new {row.Layer,process=row.Selected?.Process,index=row.Selected?.Index}),colors=_customColors.ToJsonString()
      });
      private void StartNativeProject(XDocument request,Action<XDocument,string,CancellationToken,Action<int,string>>? build=null)
      {
        ReleaseNativeProject();
        _nativeMappingFingerprint=MappingFingerprint();_nativePending=false;
        string directory=Path.Combine(Path.GetTempPath(),RuntimeFolderName,BuilderFolderName);Directory.CreateDirectory(directory);
        var copy=new XDocument(request);copy.Root!.SetAttributeValue("prepareSplinesOnly",null);
        var job=new NativeProjectJob(copy,Path.Combine(directory,Guid.NewGuid().ToString("N")+(_clipboard?".xml":".project")),new CancellationTokenSource());
        _nativeJob=job;_conversionClock.Start();_conversionStage="Preparing native project";_conversionPercent=70;
        void Progress(int percent,string stage)=>Eto.Forms.Application.Instance.AsyncInvoke(()=>
        {
          if(_conversionClosed||IsDisposed||!ReferenceEquals(_nativeJob,job))return;
          _conversionPercent=70+percent*30/100;_conversionStage=stage;
          if(_busy)ReportProgress(25+percent*3/4,stage);
        });
        job.Work=Task.Run(()=>
        {
          if(build!=null)build(new XDocument(copy),job.Path,job.Cancellation.Token,Progress);
          else BuildNativeProject(copy,job.Path,job.Cancellation.Token,Progress,background:true,reportBoxFallbacks:count=>job.BoxFallbackCount=count,
            reportEdgeNotchMoves:count=>job.EdgeNotchMoveCount=count);
          job.Cancellation.Token.ThrowIfCancellationRequested();
          if(!File.Exists(job.Path))throw new IOException("The prepared export file was not created.");
        },job.Cancellation.Token);
        _conversionTasks.Add(job.Work);
      }
      private void CompleteNativeProject()
      {
        if(_nativeJob is not {Work.IsCompleted:true} job)return;
        _nativeJob=null;
        try
        {
          job.Work.GetAwaiter().GetResult();_nativeProject=job.Path;_nativeProjectRequest=job.Request;
          _retryBox.Visible=false;
          SetOutsideCutSources([]);
          _conversionStage=_clipboard?"Ready to copy":"Export ready";_conversionPercent=100;_conversionClock.Stop();
          if(job.BoxFallbackCount>0)_conversionStage+="; Box perimeter for "+CountText.Format(job.BoxFallbackCount,"pattern");
          if(job.EdgeNotchMoveCount>0)_conversionStage+="; moved "+CountText.Format(job.EdgeNotchMoveCount,"edge notch")+" inward";
        }
        catch(OutsideCutPerimeterException error)
        {_retryBox.Visible=error.CanRetryWithBox;SetOutsideCutSources(error.Sources);DeleteNativeProject(job.Path);throw;}
        catch{DeleteNativeProject(job.Path);throw;}
        finally{job.Cancellation.Dispose();}
      }
      private void CheckNativeProject(bool immediate)
      {
        if(_preparedRequest==null||_conversionPending||_conversionTask is not {IsCompleted:true,IsCanceled:false,IsFaulted:false})return;
        string mapping=MappingFingerprint();
        if(mapping!=_nativeMappingFingerprint)
        {ReleaseNativeProject();_retryBox.Visible=false;_nativeMappingFingerprint=mapping;_nativePending=true;_nativeChanged.Restart();if(!_busy)_conversionOwnsStatus=true;}
        if(_nativePending&&(immediate||_nativeChanged.ElapsedMilliseconds>=Math.Max(0,Config(nameof(ConversionRestartDelayMilliseconds),ConversionRestartDelayMilliseconds))))
        {
          _nativePending=false;
          try
          {
            if(_materials.FirstOrDefault(row=>row.NeedsReview) is {} review)
            {_conversionStage="Export blocked: "+MaterialReviewMessage(review);_conversionPercent=0;_conversionClock.Stop();return;}
            var request=PreparedRequest();ApplyResolvedMappings(request.Root!);ValidateToolMappings(request.Root!);StartNativeProject(request);
          }
          catch(InvalidOperationException){_conversionStage="Curves ready; review material and tool mappings";}
          catch(Exception error){_conversionStage="Export preparation failed: "+error.Message;_conversionClock.Stop();Log.Write(nameof(vExportPatternSmith),"background project start failed: {0}",error);}
        }
        try{CompleteNativeProject();}
        catch(Exception error){_conversionStage="Export preparation failed: "+error.Message;_conversionClock.Stop();Log.Write(nameof(vExportPatternSmith),"background project preparation failed: {0}",error);}
      }
      internal static void DeleteNativeProject(string path)
      {
        try{if(File.Exists(path))File.Delete(path);}
        catch(Exception error){Log.Write(nameof(vExportPatternSmith),"prepared project cleanup failed: {0}",error.Message);}
      }
      private void ReleaseNativeProject()
      {
        var job=_nativeJob;_nativeJob=null;_nativeMappingFingerprint=null;_nativePending=false;
        if(job!=null)
        {
          job.Cancellation.Cancel();
          _=job.Work.ContinueWith(task=>{_=task.Exception;DeleteNativeProject(job.Path);job.Cancellation.Dispose();},TaskScheduler.Default);
        }
        string? path=_nativeProject;_nativeProject=null;_nativeProjectRequest=null;
        if(path!=null)DeleteNativeProject(path);
      }
      internal vCleanup.ExportCleanupAction TakeCleanupAction(vCleanup.ExportCleanupAction fallback)
      {var action=_nextCleanupAction??fallback;_nextCleanupAction=null;return action;}
      internal bool ApproveMixedFaces(string table)
      {
        _mixedFacesApproved=false;_proceedMixedFaces.Visible=true;_proceedMixedFaces.Enabled=true;
        SetStatusMessage("Table '"+table+"' contains both face-up and face-down parts. Proceed to keep them together, or Cancel. Face-down parts remain identified individually; no geometry is mirrored.");
        try
        {
          while(!_mixedFacesApproved){KeepPreparationResponsive();if(_conversionClosed)return false;Thread.Sleep(Math.Max(1,Config(nameof(BuilderPollMilliseconds),BuilderPollMilliseconds)));}
          return true;
        }
        finally{if(!IsDisposed)_proceedMixedFaces.Visible=false;}
      }
      internal void KeepPreparationResponsive()
      {
        if(_responsiveClock.ElapsedMilliseconds<Math.Max(1,Config(nameof(ProgressTickMilliseconds),ProgressTickMilliseconds)))return;
        _responsiveClock.Restart();RhinoApp.Wait();
        _conversionCancel?.Token.ThrowIfCancellationRequested();
        if(_conversionClosed||_conversionFingerprint!=ConversionFingerprint())throw new OperationCanceledException("Export settings changed during preparation.");
      }
      internal void ShowFindings(int overlaps,int shorts)
      {
        if(_conversionClosed||IsDisposed)return;
        if(overlaps<=0&&shorts<=0)SetCleanupFeedback(null);
        _findingCounts.Text=string.Join("; ",new[]{overlaps>0?CountText.Format(overlaps,"overlap"):null,shorts>0?CountText.Format(shorts,"short finding"):null}.Where(text=>text!=null));
        _findings.Visible=overlaps>0||shorts>0;
        if(!_findings.Visible){_findingNotice.Text=string.Empty;_deleteFindings.Enabled=true;}
        SetStatusMessage(_statusMessage);
      }
      private void DismissFindingControls(string status)
      {
        _findings.Visible=false;
        _findingNotice.Text=string.Empty;_findingNotice.Visible=false;
        SetStatusMessage(status);
      }
      internal void SetCleanupFeedback(vExportDXF.ExportCleanupFeedback? feedback)
      {
        if(_conversionClosed||IsDisposed)
        {
          if(!_clipboard)feedback?.ReleaseReview();
          return;
        }
        if(!ReferenceEquals(_cleanupReview,feedback))
        {
          ReleaseCleanupReview();
          _changingFindingDisplay=true;
          try{_previewDelete.Checked=feedback?.CanPreview==true&&Config(nameof(DefaultPreviewDelete),DefaultPreviewDelete);}
          finally{_changingFindingDisplay=false;}
        }
        _cleanupReview=feedback;_previewDelete.Enabled=feedback?.CanPreview==true;UpdateFindingDisplay();
      }

      private void ReleaseCleanupReview(bool clearHighlights=false)
      {
        var review=_cleanupReview;
        _cleanupReview=null;
        if(clearHighlights)review?.Dispose();
        else if(_clipboard)review?.SetDeletionPreview(false);
        else review?.ReleaseReview();
      }
      private void UpdateFindingDisplay()
      {
        if(_changingFindingDisplay||_conversionClosed||IsDisposed)return;
        _cleanupReview?.SetHighlightsVisible(_highlightFindings.Checked==true);
        try{_cleanupReview?.SetDeletionPreview(_previewDelete.Checked==true);}
        catch(Exception error)
        {
          if(_conversionClosed||IsDisposed)return;
          _changingFindingDisplay=true;try{_previewDelete.Checked=false;}finally{_changingFindingDisplay=false;}
          Log.Write(nameof(vExportPatternSmith),"deletion preview failed: {0}",error);
          SetStatusMessage("Deletion preview unavailable: "+error.Message);
        }
      }
      private string _ignoredObjectsMessage=string.Empty;
      private Guid[] _outsideCutSources=[];

      private void UpdatePlotTableHighlight()
      {
        if(_conversionClosed||IsDisposed||_document is not {IsHeadless:false} doc)return;
        if(_plotOptions is {} plot&&ReferenceEquals(_mappingTabs.SelectedPage?.Content,plot)&&
          _sourceTables!=null&&_sourceTables.TryGetValue(plot.HighlightedTable,out var table)&&doc.Objects.FindId(table.BorderId) is {IsDeleted:false,Visible:true})
        {
          _plotTableHighlighter??=new(doc,PreviewDisplay.WireOnlyObjectStyle){DrawOnTop=true,RedrawOnChange=true};
          _plotTableHighlighter.SetObjects([table.BorderId]);
        }
        else _plotTableHighlighter?.SetObjects([]);
      }

      private void ClearPlotTableHighlight()
      {
        _plotTableHighlighter?.Dispose();_plotTableHighlighter=null;
      }

      internal void SetUnsupportedSources(IEnumerable<Guid> sources)
      {_unsupportedSources=sources.Distinct().ToArray();RefreshUnsupportedHighlights();}
      private void SetOutsideCutSources(Guid[] sources)
      {
        if(_outsideCutSources.SequenceEqual(sources))return;
        _outsideCutSources=sources;RefreshUnsupportedHighlights();_document?.Views.Redraw();
      }
      private void RefreshUnsupportedHighlights()
      {
        if(_document==null||_conversionClosed||IsDisposed)return;
        var next=new Dictionary<Guid,GeometryBase>();
        try
        {
          foreach(var id in _unsupportedSources)
            if(_document.Objects.FindId(id) is {IsDeleted:false} obj)CollectUnsupportedHighlights(_document,obj,Transform.Identity,0,next);
          foreach(var id in _outsideCutSources)
            if(!next.ContainsKey(id)&&_document.Objects.FindId(id) is {IsDeleted:false} source&&source.Geometry.Duplicate() is {} geometry)
              next.Add(id,geometry);
          int marker=Math.Max(1,Config(nameof(UnsupportedHighlightMarkerPixels),UnsupportedHighlightMarkerPixels));
          _unsupportedHighlighter??=new(_document,UnsupportedHighlightStyle with {PointSizePixels=marker})
            {DrawOnTop=true,MinimumCurveMarkerPixels=marker,MinimumObjectMarkerPixels=marker,
              ObjectLocatorPixels=Config(nameof(UnsupportedHighlightBounds),UnsupportedHighlightBounds)?marker:0};
          _unsupportedHighlighter.SetObjects(next.Keys,next);
          foreach(var geometry in _unsupportedGeometry.Values)geometry.Dispose();
          _unsupportedGeometry=next;
        }
        catch(Exception error)
        {_unsupportedHighlighter?.Dispose();_unsupportedHighlighter=null;foreach(var geometry in next.Values)geometry.Dispose();Log.Write(nameof(vExportPatternSmith),"unsupported object highlighting failed: {0}",error);}
      }
      internal void ClearUnsupportedHighlights()
      {
        _unsupportedHighlighter?.Dispose();_unsupportedHighlighter=null;
        foreach(var geometry in _unsupportedGeometry.Values)geometry.Dispose();
        _unsupportedGeometry.Clear();_unsupportedSources=[];_outsideCutSources=[];
      }
      protected override void Dispose(bool disposing)
      {if(IsDisposed)return;if(disposing){ReleaseCleanupReview();StopCatalogReconnect();ClearUnsupportedHighlights();ClearPlotTableHighlight();}base.Dispose(disposing);}
      internal void ReportUnsupportedObjects(string message)
      {
        if(_ignoredObjectsMessage!=message&&!string.IsNullOrEmpty(message))
        {RhinoApp.WriteLine(nameof(vExportPatternSmith)+": "+message);Log.Write(nameof(vExportPatternSmith),message);}
        _ignoredObjectsMessage=message;SetStatusMessage(_statusMessage);RefreshUnsupportedHighlights();
      }
      private void SetStatusMessage(string text)
      {
        _statusMessage=text;string findings=_findings.Visible?_findingCounts.Text??string.Empty:string.Empty;
        _status.Text=string.Join(Environment.NewLine,new[]{text,_ignoredObjectsMessage,findings}.Where(line=>!string.IsNullOrEmpty(line)));
        _status.ToolTip=_status.Text+(string.IsNullOrEmpty(_findingNotice.Text)?string.Empty:Environment.NewLine+_findingNotice.Text);
      }
      internal void ApplyConversionSettings(XElement root)
      {
        root.SetAttributeValue("splineCacheDirectory",_conversionCacheRoot);
        foreach(var curve in root.Descendants("BezierGroup"))ApplySplineConversion(curve,_curves.SelectedIndex==0,_curveError.Value);
      }
      private void StopConversion()
      {
        ReleaseNativeProject();
        var cancellation=_conversionCancel;_conversionCancel=null;
        if(cancellation!=null)
        {
          cancellation.Cancel();var pending=_conversionTask;
          if(pending==null)cancellation.Dispose();
          else _=pending.ContinueWith(task=>{_ = task.Exception;cancellation.Dispose();},TaskScheduler.Default);
        }
        _conversionTask=null;
      }
      private void CheckConversion(bool immediate=false)
      {
        if(_conversionClosed||IsDisposed||PrepareConversion==null||_preparingConversion||_choosingDestination||_busy&&!immediate)return;
        string fingerprint=ConversionFingerprint();
        if(fingerprint!=_conversionFingerprint)
        {
          StopConversion();_retryBox.Visible=false;_conversionGeneration++;_conversionFingerprint=fingerprint;
          if(!_busy)_conversionOwnsStatus=true;
          _conversionPending=true;_conversionNotified=false;_conversionChanged.Restart();
        }
        if(_conversionPending&&(immediate||_conversionChanged.ElapsedMilliseconds>=Math.Max(0,Config(nameof(ConversionRestartDelayMilliseconds),ConversionRestartDelayMilliseconds))))
        {
          _conversionPending=false;
          _preparingConversion=true;_export.Enabled=false;_conversionClock.Restart();_conversionPercent=0;_conversionStage="Preparing curves";
          var cancel=new CancellationTokenSource();_conversionCancel=cancel;var token=cancel.Token;int generation=_conversionGeneration;
          void Progress(int percent,string stage)
          {
            Eto.Forms.Application.Instance.AsyncInvoke(()=>
            {
              if(_conversionClosed||IsDisposed||token.IsCancellationRequested||generation!=_conversionGeneration)return;
              _conversionPercent=percent*70/100;_conversionStage=stage;
              if(_waitingForConversion)ReportProgress(percent/4,stage);
            });
          }
          try
          {
            string preparation=PreparationFingerprint();
            string? source=PreparationSourceFingerprint?.Invoke();
            if(_preparedRequest==null||_preparedFingerprint!=preparation||source!=_preparedSourceFingerprint)
            {
              _preparedRequest=null;_preparationError=null;ShowFindings(0,0);
              var prepared=PrepareConversion(this,token,(percent,stage)=>{SetStatusMessage(stage);KeepPreparationResponsive();token.ThrowIfCancellationRequested();});
              token.ThrowIfCancellationRequested();
              if(preparation!=PreparationFingerprint())throw new OperationCanceledException("Export settings changed during preparation.");
              if(source!=PreparationSourceFingerprint?.Invoke())throw new OperationCanceledException("Export sources changed during preparation.");
              _preparedRequest=new XDocument(prepared);_preparedFingerprint=preparation;_preparedSourceFingerprint=source;
            }
            var request=PreparedRequest();
            _conversionTask=request.Descendants("BezierGroup").Any(curve=>(bool?)curve.Attribute("nativeSpline")==true)
              ?Task.Run(()=>BuildNativeProject(request,Path.Combine(Path.GetTempPath(),DefaultFileStem+".project"),token,Progress,true),token):Task.CompletedTask;
            _conversionTasks.RemoveAll(task=>{if(!task.IsCompleted)return false;_=task.Exception;return true;});
            _conversionTasks.Add(_conversionTask);
          }
          catch(Exception ex){_preparationError=ex;Log.Write(nameof(vExportPatternSmith),"background preparation deferred: {0}",ex.Message);_conversionTask=Task.FromException(ex);}
          finally{_preparingConversion=false;if(!IsDisposed)_export.Enabled=!_busy;}
        }
        if(_conversionTask is {IsCompleted:true} finished&&!_conversionNotified)
        {
          _conversionNotified=true;_conversionClock.Stop();
          try{finished.GetAwaiter().GetResult();_conversionStage="Preparation ready";_conversionPercent=100;}
          catch(Exception ex){_conversionStage="Curves will be checked at export";Log.Write(nameof(vExportPatternSmith),"background conversion deferred: {0}",ex.Message);}
        }
        CheckNativeProject(immediate);
        if(_conversionTask!=null&&!_busy&&_conversionOwnsStatus)
        {_progress.Value=Math.Clamp(_conversionPercent,0,100);SetStatusMessage(_conversionStage+" | Elapsed "+((int)_conversionClock.Elapsed.TotalMinutes)+":"+_conversionClock.Elapsed.Seconds.ToString("00",CultureInfo.InvariantCulture));}
      }
      private void WaitForConversion()
      {
        if(_preparedRequest==null&&_preparationError is OperationCanceledException)
        {_conversionFingerprint=null;_preparationError=null;}
        if(_preparedRequest!=null&&_preparedSourceFingerprint!=PreparationSourceFingerprint?.Invoke())
        {_preparedRequest=null;_preparedFingerprint=null;_conversionFingerprint=null;}
        CheckConversion(true);_waitingForConversion=true;
        try
        {
          while(_conversionTask is {IsCompleted:false}){ExportToken.ThrowIfCancellationRequested();RhinoApp.Wait();Thread.Sleep(Math.Max(1,Config(nameof(BuilderPollMilliseconds),BuilderPollMilliseconds)));}
          if(_conversionTask!=null)try{_conversionTask.GetAwaiter().GetResult();}catch(Exception ex){Log.Write(nameof(vExportPatternSmith),"conversion will be completed during export: {0}",ex.Message);}
          ExportToken.ThrowIfCancellationRequested();
        }
        finally{_waitingForConversion=false;}
      }
      private void ReleaseConversionCache()
      {
        if(_persistentConversionCache)return;
        _=Task.WhenAll(_conversionTasks).ContinueWith(task=>
        {
          _=task.Exception;
          try
          {
            string root=Path.GetFullPath(Path.Combine(Path.GetTempPath(),RuntimeFolderName,BuilderFolderName,"SplineSession"))+Path.DirectorySeparatorChar;
            string cache=Path.GetFullPath(_conversionCacheRoot);
            if(cache.StartsWith(root,StringComparison.OrdinalIgnoreCase)&&Directory.Exists(cache))Directory.Delete(cache,true);
          }
          catch(Exception ex){Log.Write(nameof(vExportPatternSmith),"session conversion cache cleanup deferred: {0}",ex.Message);}
        },TaskScheduler.Default);
      }
      private Action<bool>? ExecuteState;
      internal static CatalogMaterial? MatchMaterial(string name,JsonNode? saved,CatalogResult catalog)
      {
        if(saved is JsonObject mapping&&PatternSmithCatalog.SameIdentity(mapping["catalog"]?.GetValue<string>()??"",catalog.Identity))
          return catalog.Materials.FirstOrDefault(item=>item.Id==mapping["id"]?.GetValue<string>()&&item.Name==mapping["name"]?.GetValue<string>()&&
            item.Group.Equals(mapping["group"]?.GetValue<string>()??"",StringComparison.OrdinalIgnoreCase));
        if(saved!=null)return null;
        var exact=catalog.Materials.Where(item=>item.Name.Trim().Equals(name.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
        var preferred=exact.Where(item=>PreferredGroup(item.Group)).ToArray();if(preferred.Length==1)exact=preferred;
        return exact.Length==1?exact[0]:null;
      }
      internal static bool MaterialNeedsReview(string name,JsonNode? saved,CatalogMaterial? matched,CatalogResult catalog)
      {
        if(matched!=null||saved==null||saved is JsonValue value&&value.TryGetValue<string>(out var text)&&text.Length==0)return false;
        if(!catalog.Available||saved is not JsonObject mapping||mapping["id"] is not JsonValue idValue||
          !idValue.TryGetValue<string>(out var id)||string.IsNullOrWhiteSpace(id))return true;
        string previousName=mapping["name"] is JsonValue previous&&previous.TryGetValue<string>(out var previousText)?previousText:"";
        // An absent material becomes Custom; an offline catalog or an identity conflict does not prove absence.
        return catalog.ReservedIds.Contains(id,StringComparer.OrdinalIgnoreCase)||catalog.Materials.Any(material=>
          material.Id.Equals(id,StringComparison.OrdinalIgnoreCase)||material.Name.Trim().Equals(name.Trim(),StringComparison.OrdinalIgnoreCase)||
          previousName.Length>0&&material.Name.Trim().Equals(previousName.Trim(),StringComparison.OrdinalIgnoreCase));
      }
      private JsonNode MappingPreference(MaterialMappingRow row)=>row.Material is {} material
        ?new JsonObject {["id"]=material.Id,["name"]=material.Name,["group"]=material.Group,["catalog"]=_catalog.Identity}
        :JsonValue.Create("")!;
      internal void ReconnectCatalog()
        =>CheckCatalogReconnect(force:true);
      private void CheckCatalogReconnect(bool force=false)
      {
        if(_conversionClosed||IsDisposed||_busy||_preparingConversion)return;
        if(_catalogTask is {} pending)
        {
          if(!pending.IsCompleted)return;
          bool manual=_catalogManualReconnect;_catalogTask=null;
          try
          {
            var catalog=pending.GetAwaiter().GetResult();_catalogCancel!.Token.ThrowIfCancellationRequested();
            if(!catalog.Available)throw new IOException("The PS library is unavailable; existing material choices were retained.");
            _catalogReconnectNeeded=!catalog.Identity.StartsWith("server:",StringComparison.Ordinal);
            if(manual||!_catalog.Available||catalog.Identity.StartsWith("server:",StringComparison.Ordinal))ApplyCatalog(catalog);
            _catalogSource.ToolTip=catalog.Identity.StartsWith("server:",StringComparison.Ordinal)?"Connected to the running material-library server.":"Using the read-only library fallback; the server will be retried in the background.";
            if(manual){_conversionOwnsStatus=false;SetStatusMessage("PS library reconnected: "+CountText.Format(catalog.Materials.Count,"material")+".");}
          }
          catch(OperationCanceledException){_catalogReconnectNeeded=true;if(manual)SetStatusMessage("Library reconnection cancelled; existing choices were retained.");}
          catch(Exception ex)
          {
            _catalogReconnectNeeded=true;
            Log.Write(nameof(vExportPatternSmith),"material library reconnection failed: {0}",ex.Message);
            _catalogSource.ToolTip=ex.Message+" Automatic retries do not block this window.";
            if(manual){_conversionOwnsStatus=false;SetStatusMessage("Library reconnection failed: "+ex.Message);}
          }
          finally
          {_catalogCancel?.Dispose();_catalogCancel=null;_catalogRetryClock.Restart();_reconnect.Enabled=true;_catalogSource.Text="Materials: "+_catalog.Source;}
          return;
        }
        int interval=Math.Max(0,Config(nameof(CatalogReconnectIntervalMilliseconds),CatalogReconnectIntervalMilliseconds));
        if(!force&&(interval==0||!_catalogReconnectNeeded||_catalogRetryClock.ElapsedMilliseconds<interval))return;
        _catalogManualReconnect=force;_catalogCancel=new();var token=_catalogCancel.Token;var read=ReadCatalog;
        _reconnect.Enabled=false;_catalogSource.Text="Materials: "+_catalog.Source+" (reconnecting...)";
        _catalogTask=Task.Run(()=>read(token),token);
      }
      private void StopCatalogReconnect()
      {
        var pending=_catalogTask;var cancellation=_catalogCancel;_catalogTask=null;_catalogCancel=null;
        if(cancellation==null)return;
        cancellation.Cancel();
        if(pending==null)cancellation.Dispose();
        else _=pending.ContinueWith(task=>{_=task.Exception;cancellation.Dispose();},TaskScheduler.Default);
      }
      private void ApplyCatalog(CatalogResult catalog)
      {
          foreach(var row in _materials)if(row.Material!=null)_selectionPreferences[row.Name]=MappingPreference(row);
          var ownIds=catalog.Materials.Where(material=>_materials.Any(row=>row.Name.Equals(material.Name,StringComparison.OrdinalIgnoreCase))).Select(material=>material.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
          var customIds=PatternSmithMaterialIdentity.Allocate(_materials.Select(row=>row.Name),catalog.ReservedIds.Except(ownIds,StringComparer.OrdinalIgnoreCase),_materials.ToDictionary(row=>row.Name,row=>row.CustomId,StringComparer.OrdinalIgnoreCase));
          if(_catalog.Materials.Count==0)_treeInitialized=false;
          _catalog=catalog;_catalogSource.Text="Materials: "+catalog.Source;
          foreach(var row in _materials)
          {
            var preference=_selectionPreferences.GetValueOrDefault(row.Name);row.Material=MatchMaterial(row.Name,preference,catalog);
            row.NeedsReview=MaterialNeedsReview(row.Name,preference,row.Material,catalog);row.CustomId=customIds[row.Name];
            if(preference is JsonObject old)row.PreviousMapping=string.Join(" / ",new[]{old["group"]?.GetValue<string>(),old["name"]?.GetValue<string>(),old["id"]?.GetValue<string>()}.Where(value=>!string.IsNullOrEmpty(value)));
            UpdateMappingValues(row);
          }
          for(int index=0;index<_materials.Count;index++)_materialGrid.ReloadData(index);
          BuildCatalogTree();CurrentMaterialChanged();
          Log.Write(nameof(vExportPatternSmith),"material library reconnected source={0} materials={1}",catalog.Source,catalog.Materials.Count);
      }
      private Eto.Drawing.Bitmap Swatch(Eto.Drawing.Color color)
      {int key=color.ToArgb();if(!_swatches.TryGetValue(key,out var image))_swatches[key]=image=LayerSelector.CreateColorSwatch(color);return image;}
      private bool ToolIsRequired(LayerToolMapping row)=>
        !Preparation.Export.RemoveGrain||!row.Entities.All(entity=>(bool?)entity.Attribute("grainOnly")==true);
      private (IReadOnlyList<ConfiguredTool> Tools,ConfiguredTool? Selected) LayerChoices(string layer,XElement entity)=>
        LayerChoices(_saved,_configuredTools,ActiveTools,layer,entity);
      internal static (IReadOnlyList<ConfiguredTool> Tools,ConfiguredTool? Selected) LayerChoices(JsonObject mappings,
        ToolConfiguration configured,IReadOnlyList<ConfiguredTool> available,string layer,XElement entity)
      {
        var saved=(mappings["layers"] as JsonObject)?[layer] as JsonObject;
        string process=saved?["process"]?.GetValue<string>()??(string)entity.Attribute("tool")!;
        int index=saved?["index"]?.GetValue<int>()??(int)entity.Attribute("index")!;
        string? id=saved?["tool_id"]?.GetValue<string>();
        if(configured.Tools.Count==0)
        {
          var defaults=ToolProcesses.Select(role=>new ConfiguredTool("",ToolProcessName(role),role,PrimaryToolIndex)).ToList();
          if(ToolProcesses.Contains(process,StringComparer.Ordinal)&&index>PrimaryToolIndex&&index<=MaximumToolIndex)
            defaults.Add(new("",ToolProcessName(process)+" "+(index+1).ToString(CultureInfo.InvariantCulture),process,index));
          available=defaults;
        }
        else if(!string.IsNullOrEmpty(id))
          return (available,available.FirstOrDefault(tool=>tool.Id.Equals(id,StringComparison.OrdinalIgnoreCase)));
        return (available,available.FirstOrDefault(tool=>tool.Process==process&&tool.Index==index));
      }
      private void SelectCutter()
      {
        int index=_cutterPicker.SelectedIndex;
        if(_busy||index<0||index>=_configuredTools.Cutters.Count)return;
        var cutter=_configuredTools.Cutters[index];var previous=_activeCutter;
        if(cutter==previous)return;
        _activeCutter=cutter;
        foreach(var row in _tools)
        {
          var current=row.Selected;
          if(previous!=null)row.CutterSelections[previous.Id]=current?.Key;
          var (available,initial)=LayerChoices(row.Layer,row.Entities[0]);
          var selected=row.CutterSelections.TryGetValue(cutter.Id,out var saved)
            ?available.FirstOrDefault(tool=>tool.Key==saved)
            :current!=null?available.FirstOrDefault(tool=>tool.Key==current.Key):initial;
          row.Picker.SetTools(available,selected,Swatch);
        }
        UpdateToolAvailability();
      }
      private static Eto.Forms.TableLayout LayerMapRow(Eto.Forms.Control layer,Eto.Forms.Control picker,Eto.Forms.Control? details=null)=>
        new() {Spacing=new Eto.Drawing.Size(MappingSpacing,0),Padding=new Eto.Drawing.Padding(0,0,0,MappingSpacing),
          Rows={new Eto.Forms.TableRow(layer,picker,new Eto.Forms.TableCell(details,true))}};
      private Eto.Forms.Control CreateLayerMapView()
      {
        var rows=new Eto.Forms.StackLayout {HorizontalContentAlignment=Eto.Forms.HorizontalAlignment.Stretch};
        _layerMapHeader=LayerMapRow(new Eto.Forms.Label {Text="Rhino layer",Width=MappingNameColumnWidth},
          new Eto.Forms.Label {Text="PatternSmith tool",Width=Config(nameof(MappingNameColumnWidth),MappingNameColumnWidth)});
        rows.Items.Add(_layerMapHeader);
        foreach(var row in _tools.OrderBy(row=>row.Layer,StringComparer.CurrentCultureIgnoreCase))rows.Items.Add(row.View);
        rows.Items.Add(_emptyLayerMap);
        var content=new Eto.Forms.StackLayout {Spacing=MappingSpacing,Padding=MappingSpacing,
          HorizontalContentAlignment=Eto.Forms.HorizontalAlignment.Stretch};
        if(_configuredTools.Warning.Length>0)content.Items.Add(new Eto.Forms.Label {Text=_configuredTools.Warning,Wrap=Eto.Forms.WrapMode.Word});
        if(_configuredTools.Cutters.Count>1)
        {
          _cutterPicker.DataStore=_configuredTools.Cutters.Select(cutter=>cutter.Name).ToArray();
          _cutterPicker.SelectedIndex=Array.FindIndex(_configuredTools.Cutters.ToArray(),cutter=>cutter==_activeCutter);
          _cutterPicker.SelectedIndexChanged+=(_,_)=>SelectCutter();
          content.Items.Add(new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Horizontal,Spacing=MappingSpacing,
            VerticalContentAlignment=Eto.Forms.VerticalAlignment.Center,Items={new Eto.Forms.Label {Text="Cutter"},_cutterPicker}});
        }
        else if(_configuredTools.Plotter.Length>0)content.Items.Add(new Eto.Forms.Label {Text="Cutter: "+_configuredTools.Plotter});
        content.Items.Add(rows);
        Log.Write(nameof(vExportPatternSmith),"layer map rows={0} active={1}",_tools.Count,_tools.Count(ToolIsRequired));
        return new Eto.Forms.Scrollable {Content=content,ExpandContentWidth=true};
      }
      private void UpdateToolAvailability()
      {
        bool any=false;
        // Collapse the whole row without reparenting its native picker.
        foreach(var row in _tools)
        {
          bool required=ToolIsRequired(row);
          row.Picker.Choice.Enabled=!_busy&&required;
          row.View.Visible=required;any|=required;
        }
        if(_layerMapHeader!=null)_layerMapHeader.Visible=any;
        _emptyLayerMap.Visible=!any;_cutterPicker.Enabled=!_busy;
      }
      private static void UpdateMappingValues(MaterialMappingRow row)
      {
        string target=row.NeedsReview?"Review saved mapping":row.Material is {} material
          ?(material.Group.Length>0?material.Group.Replace('\\','/').TrimEnd('/')+"/":"")+material.Name:"Custom (this project)";
        row.Item.Values=[row.Name+" -> "+target,row.Material?.Id??(row.NeedsReview?"":row.CustomId)];
      }
      private MaterialMappingRow? CurrentMaterial=>_materialGrid.SelectedItem is Eto.Forms.GridItem {Tag:MaterialMappingRow row}?row:null;
      private int? MappingSwatch(MaterialMappingRow row)=>row.NeedsReview?null:row.Material is {} material?
        MaterialAppearance.CatalogSwatch(material.Settings):CustomColor(row.Name).ToArgb();
      private Eto.Drawing.Bitmap? MaterialSwatchImage(int? argb)=>argb is {} color?Swatch(Eto.Drawing.Color.FromArgb(color)):null;
      private void BuildCatalogTree()
      {
        var expanded=_folderNodes.Where(pair=>pair.Value.Expanded).Select(pair=>pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string filter=_materialSearch.Text?.Trim()??"";
        bool Matches(string text)=>text.Contains(filter,StringComparison.OrdinalIgnoreCase);
        _syncingMaterials=true;
        try
        {
          _treeRoot=new();_materialNodes.Clear();_folderNodes.Clear();
          _projectMaterialNode=new Eto.Forms.TreeGridItem([null!,"Custom (project material)","",""]){Tag=new ProjectMaterialChoice()};
          _treeRoot.Children.Add(_projectMaterialNode);
          Eto.Forms.TreeGridItem Folder(string path)
          {
            var parent=_treeRoot;string key="";
            foreach(string name in path.Split('\\',StringSplitOptions.RemoveEmptyEntries))
            {
              key=key.Length==0?name:key+"\\"+name;
              if(!_folderNodes.TryGetValue(key,out var node))
              {
                node=new Eto.Forms.TreeGridItem([_folderIcon,name,"",""]){Tag=new CatalogFolder(key),
                  Expanded=filter.Length>0||(_treeInitialized?expanded.Contains(key):PreferredFolder(key))};
                _folderNodes.Add(key,node);parent.Children.Add(node);
              }
              parent=node;
            }
            return parent;
          }
          foreach(string path in _catalog.Groups.Concat(_catalog.Materials.Select(material=>material.Group)).Distinct(StringComparer.OrdinalIgnoreCase))
            if(filter.Length==0||Matches(path))Folder(path);
          foreach(var material in _catalog.Materials.Where(material=>filter.Length==0||Matches(material.Name)||Matches(material.Id)||Matches(material.Group)))
          {
            var node=new Eto.Forms.TreeGridItem([MaterialSwatchImage(MaterialAppearance.CatalogSwatch(material.Settings))!,material.Name,material.Width?.ToString("0.###",CultureInfo.CurrentCulture)??"",material.Id]){Tag=material};
            Folder(material.Group).Children.Add(node);_materialNodes.Add(material,node);
          }
          foreach(var node in _folderNodes.Values.Append(_treeRoot))
          {
            var children=node.Children.Cast<Eto.Forms.TreeGridItem>().OrderBy(child=>child.Tag is ProjectMaterialChoice?0:child.Tag is CatalogFolder?1:2)
              .ThenByDescending(child=>child.Tag is CatalogFolder folder&&PreferredFolder(folder.Path))
              .ThenBy(child=>child.GetValue(1)?.ToString(),StringComparer.CurrentCultureIgnoreCase).ThenBy(child=>child.GetValue(3)?.ToString(),StringComparer.Ordinal).ToArray();
            node.Children.Clear();foreach(var child in children)node.Children.Add(child);
          }
          _catalogTree.DataStore=_treeRoot;_treeInitialized=true;
        }
        finally{_syncingMaterials=false;}
        CurrentMaterialChanged();
      }
      private static bool PreferredFolder(string path)
      {
        string preferred=Config(nameof(PreferredMaterialGroup),PreferredMaterialGroup).Trim().Trim('\\');
        return PreferredGroup(path)||preferred.StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase);
      }
      private void CurrentMaterialChanged()
      {
        if(_syncingMaterials)return;
        _syncingMaterials=true;
        try
        {
          var row=CurrentMaterial;_catalogTree.Enabled=_busy||row!=null;
          _materialSummarySwatch.Image=MaterialSwatchImage(row==null?null:MappingSwatch(row));
          _materialSummarySwatch.Visible=_materialSummarySwatch.Image!=null;
          _projectMaterialNode.SetValue(0,MaterialSwatchImage(row!=null&&!row.NeedsReview&&row.Material==null?MappingSwatch(row):null));
          _materialSummary.Text=row==null?"":row.Name+" -> "+(row.NeedsReview?"Review previous mapping: "+row.PreviousMapping:row.Material is {} material?
            material.Name+" ["+material.Id+"]"+(material.Group.Length>0?" / "+material.Group:""):"Custom material in this project");
          _materialSummary.ToolTip=_materialSummary.Text;
          Eto.Forms.TreeGridItem? selected=row==null||row.NeedsReview?null:row.Material==null?_projectMaterialNode:_materialNodes.GetValueOrDefault(row.Material);
          if(selected!=null)
          {
            bool changed=false;
            for(var parent=selected.Parent as Eto.Forms.TreeGridItem;parent!=null;parent=parent.Parent as Eto.Forms.TreeGridItem)
              if(!parent.Expanded){parent.Expanded=true;changed=true;}
            if(changed)_catalogTree.ReloadData();
          }
          _displayedCatalogChoice=selected;
          if(!ReferenceEquals(_catalogTree.SelectedItem,selected))_catalogTree.SelectedItem=selected;
          if(selected!=null&&Visible&&_mappingTabs.SelectedIndex==0)
          {
            var pending=new Stack<Eto.Forms.TreeGridItem>(_treeRoot.Children.Cast<Eto.Forms.TreeGridItem>().Reverse());int index=0;
            while(pending.TryPop(out var node))
            {if(ReferenceEquals(node,selected)){_catalogTree.ScrollToRow(index);break;}index++;if(node.Expanded)foreach(var child in node.Children.Cast<Eto.Forms.TreeGridItem>().Reverse())pending.Push(child);}
          }
        }
        finally{_syncingMaterials=false;}
      }
      private void CatalogMaterialChanged()
      {
        if(_busy||_syncingMaterials||CurrentMaterial is not {} row||_catalogTree.SelectedItem is not Eto.Forms.TreeGridItem node||ReferenceEquals(node,_displayedCatalogChoice))return;
        if(node.Tag is not (CatalogMaterial or ProjectMaterialChoice))return;
        row.Material=node.Tag as CatalogMaterial;row.NeedsReview=false;UpdateMappingValues(row);
        _selectionPreferences[row.Name]=MappingPreference(row);
        _materialGrid.ReloadData(_materials.IndexOf(row));CurrentMaterialChanged();
      }
      private string MaterialReviewMessage(MaterialMappingRow row)
      {
        string previous=string.IsNullOrWhiteSpace(row.PreviousMapping)?"saved PS mapping":"saved PS mapping '"+row.PreviousMapping+"'";
        return "Review material '"+row.Name+"'. "+(!_catalog.Available
          ?"The PS library is unavailable, so the "+previous+" cannot be verified. Click Reconnect, or select Custom (project material)."
          :"The "+previous+" cannot be verified in this library. Choose a material below, or select Custom (project material).");
      }
      private void ShowExportBlock(string message)
      {
        _conversionOwnsStatus=false;_progress.Indeterminate=false;_progress.Value=0;
        SetStatusMessage("Export blocked: "+message);_export.ToolTip=_status.Text;
        Log.Write(nameof(vExportPatternSmith),"export blocked: {0}",message);
      }
      private void ApplyMappings(bool useBox=false)
      {
        if(_busy||_choosingDestination||useBox&&(!_retryBox.Visible||_clipboard))return;
        ExportDestination? destination=null;
        if(!_clipboard)
        {
          _choosingDestination=true;
          try
          {
            string path=OutputPath;
            _outputPath.Text=path;
            destination=ResolveDestination(path,AskExistingFile);
            if(destination==null)return;
          }
          catch(Exception ex) when(ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
          {ShowExportBlock(ex.Message);if(Visible)_outputPath.Focus();return;}
          finally{_choosingDestination=false;}
        }
        _conversionOwnsStatus=false;
        if(_materials.FirstOrDefault(row=>row.NeedsReview) is {} review)
        {
          _mappingTabs.SelectedIndex=0;_materialGrid.SelectedRow=_materials.IndexOf(review);CurrentMaterialChanged();
          if(Visible){_materialGrid.ScrollToRow(_materials.IndexOf(review));_materialGrid.Focus();}ShowExportBlock(MaterialReviewMessage(review));return;
        }
        var missingTool=_tools.FirstOrDefault(tool=>ToolIsRequired(tool)&&tool.Selected==null);
        if(missingTool!=null)
        {
          _mappingTabs.SelectedIndex=1;if(Visible)missingTool.Picker.Choice.Focus();
          ShowExportBlock("Choose a tool for exported layer '"+missingTool.Layer+"' in Layers map.");return;
        }
        _export.ToolTip=null;
        var materialIds=new JsonObject();var layers=new JsonObject();
        foreach(var row in _materials)
        {
          CatalogMaterial? material=row.Material;
          materialIds[row.Name]=material==null?JsonValue.Create(""):new JsonObject { ["id"]=material.Id,["name"]=material.Name,["group"]=material.Group,["catalog"]=_catalog.Identity };
          foreach(var table in row.Tables)ApplyMaterialMapping(table,row);
        }
        foreach(var row in _tools.Where(ToolIsRequired))
        {
          var selected=row.Selected!;string process=selected.Process;int index=selected.Index;
          layers[row.Layer]=new JsonObject { ["process"]=process,["index"]=index };
          if(selected.Id.Length>0)
          {((JsonObject)layers[row.Layer]!)["tool_id"]=selected.Id;((JsonObject)layers[row.Layer]!)["tool_name"]=selected.Name;}
          foreach(var entity in row.Entities)SetToolAttributes(entity,process,index);
        }
        string mode=_curves.SelectedIndex==1?"Bezier":"NativeSpline";
        ApplyTargetVersion(_request);
        ApplyFillOptions(_request);
        foreach(var curve in _request.Descendants("BezierGroup"))ApplySplineConversion(curve,mode=="NativeSpline",_curveError.Value);
        if(!ToolsOptionStore.Update("vExportPatternSmith",section=>
        {
          if(section["materials"] is not JsonObject savedMaterials)section["materials"]=savedMaterials=new();
          foreach(var row in _materials)savedMaterials[row.Name]=ToolsOptionStore.Clone(materialIds[row.Name]);
          if(section["material_baselines"] is not JsonObject baselines)section["material_baselines"]=baselines=new();
          foreach(var pair in _materialBaselines)baselines[pair.Key]=ToolsOptionStore.Clone(pair.Value);
          if(section["layers"] is not JsonObject savedLayers)section["layers"]=savedLayers=new();
          foreach(var pair in layers)savedLayers[pair.Key]=ToolsOptionStore.Clone(pair.Value);
          if(section["custom_colors"] is not JsonObject colors)section["custom_colors"]=colors=new();
          foreach(var pair in _customColors)colors[pair.Key]=ToolsOptionStore.Clone(pair.Value);
          section["curve_mode"]=mode;
          section["curve_error"]=_curveError.Value;
          if(!_clipboard)section[TargetVersionKey]=TargetVersion.ToString();
          foreach(var fill in _fills)fill.Save(section);
          _plotOptions?.Save(section);
          section["highlight_findings"]=_highlightFindings.Checked==true;
          _preparation.Save(section);
        })){ShowExportBlock("Could not save mappings: "+ToolsOptionStore.LastError);return;}
        MaterialAppearance.RefreshCustomColors();
        if(ExecuteExport==null){Close(true);return;}
        using var cancellation=new CancellationTokenSource();_exportCancel=cancellation;_busy=true;_useBoxForAttempt=useBox;ExecuteState?.Invoke(true);_exportClock.Restart();
        _timing.Reset((int?)_request.Attribute("sourceCount")??_request.Elements("Table").Elements("Pattern").Count(),Preparation.Export.Optimize);_progressTimer.Start();
        try
        {
          ReportProgress(0,"Preparing export");
          WaitForConversion();
          if(ExecuteExport(this,destination)==Rhino.Commands.Result.Success)
          {
            if(!_clipboard)ReleaseCleanupReview(clearHighlights:true);
            _busy=false;ReportProgress(100,_clipboard?"Copied":"Export complete");Close(true);
          }
          else ReportProgress(0,"Export cancelled; no destination was replaced");
        }
        catch(OperationCanceledException){ReportProgress(0,"Export cancelled; no destination was replaced");}
        catch(Exception ex){Log.Write(nameof(vExportPatternSmith),"export failed: {0}",ex);ReportProgress(0,"Export failed: "+ex.Message);}
        finally{if(!_progressTimerDisposed)_progressTimer.Stop();_exportClock.Stop();_busy=false;_useBoxForAttempt=false;_exportCancel=null;if(!IsDisposed)ExecuteState?.Invoke(false);}
      }
      internal void ApplyResolvedMappings(XElement root)
      {
        foreach(var table in AssignedMaterialTables(root))
        {
          string name=(string)table.Attribute("material")!;
          var row=_materials.SingleOrDefault(item=>item.Name.Equals(name,StringComparison.OrdinalIgnoreCase))
            ??throw new InvalidOperationException("Review the material mapping for '"+name+"'.");
          ApplyMaterialMapping(table,row);
        }
        ApplyLayerTools(root,Preparation.Export.NotchSplitLayer,(layer,_)=>_tools.FirstOrDefault(tool=>tool.Layer.Equals(layer,StringComparison.OrdinalIgnoreCase))?.Selected);
        var diamondLabelTool=_configuredTools.DiamondLabelTool;
        ApplyDiamondLabelTool(root,diamondLabelTool);
        ApplyConversionSettings(root);
        ApplyTargetVersion(root);
        ApplyFillOptions(root);
        _plotOptions?.ApplyTables(root);
        root.Element("WorkspaceMaterialUsage")?.Remove();
        if(!_clipboard)root.Add(WorkspaceMaterialUsageSettings(TargetVersion,_preparation.IncludeWorkspaceTablePreviews));
        root.Element("PreviewTools")?.Remove();
        var previewTools=diamondLabelTool!=null&&!ActiveTools.Contains(diamondLabelTool)?ActiveTools.Append(diamondLabelTool):ActiveTools;
        root.Add(new XElement("PreviewTools",previewTools.Where(tool=>tool.Color.HasValue).Select(tool=>
          new XElement("Tool",new XAttribute("process",tool.Process),new XAttribute("index",tool.Index),
            new XAttribute("color","#"+unchecked((uint)tool.Color!.Value.ToArgb()).ToString("X8",CultureInfo.InvariantCulture))))));
      }
      private void ApplyTargetVersion(XElement root)=>
        ApplyOutputFormat(root,_clipboard,TargetVersion);
      private XElement? FillRequest()=>_fills.Length==0?null:new XElement("Fills",_fills.Select(fill=>fill.Request()));
      private void ApplyFillOptions(XElement root)
      {
        root.Element("Fills")?.Remove();
        if(FillRequest() is {} fills)root.Add(fills);
      }

      private void ApplyMaterialMapping(XElement table,MaterialMappingRow row)
      {
        if(row.Material is {} material){ApplyCatalogMaterial(table,material,_clipboard);return;}
        table.SetAttributeValue("materialId",row.CustomId);table.SetAttributeValue("material",row.Name);
        if(_clipboard)table.SetAttributeValue("clipboardCatalogId",null);
        ApplyCustomColor(table,row.Name);
      }

      internal vCleanup.ExportCleanupAction? ReviewFindings(int overlaps,int shortFindings,string? deletionNotice)
      {
        if(overlaps<=0&&shortFindings<=0)return vCleanup.ExportCleanupAction.Ignore;
        string priorStatus=_statusMessage;
        ShowFindings(overlaps,shortFindings);_findingNotice.Text=deletionNotice??string.Empty;_findingNotice.Visible=deletionNotice!=null;
        SetStatusMessage(deletionNotice??"Review export findings");
        _findings.Enabled=true;_deleteFindings.Enabled=deletionNotice==null;_ignoreFindings.Enabled=true;_findingDecision=null;_findingAnswered=false;_waitingForFindings=true;
        _exportClock.Stop();
        try
        {
          while(!_findingAnswered){KeepPreparationResponsive();if(_conversionClosed)return null;Thread.Sleep(Math.Max(1,Config(nameof(BuilderPollMilliseconds),BuilderPollMilliseconds)));}
          return _findingDecision;
        }
        finally
        {
          _waitingForFindings=false;
          if(!IsDisposed)
          {
            _previewDelete.Checked=false;_cleanupReview?.SetDeletionPreview(false);_findings.Enabled=!_busy;
            // Ignore answers this review. Do not leave a second, idle Ignore button for the same findings.
            if(_findingAnswered&&_findingDecision==vCleanup.ExportCleanupAction.Ignore)DismissFindingControls(priorStatus);
          }
          if(_busy)_exportClock.Start();
        }
      }
      internal double MergeSpacingInches {get;private set;}=ToolsOptionStore.Read(nameof(vExportPatternSmith),section=>
        ToolsOptionStore.TryGetDouble(section,"mergeGapInches",out var value)&&double.IsFinite(value)&&value>=0?value:Math.Max(0,Config(nameof(MergeGapInches),MergeGapInches)));
      private ExistingFileAction AskExistingFile(string path)
      {
        _exportClock.Stop();
        try
        {
          using var dialog=new Eto.Forms.Dialog<ExistingFileAction> {Title="Existing PatternSmith project",Padding=MappingSpacing,Resizable=false};
          var overwrite=new Eto.Forms.Button {Text="Overwrite"};var merge=new Eto.Forms.Button {Text="Merge"};var cancel=new Eto.Forms.Button {Text="Cancel"};
          var spacing=new Eto.Forms.NumericStepper {MinValue=0,MaxValue=double.MaxValue,DecimalPlaces=MergeGapDecimalPlaces,Value=MergeSpacingInches,Width=MappingWidthColumnWidth,
            ToolTip="Workspace gap in inches. New patterns are added on the right; existing objects and nested placements do not move."};
          dialog.Content=new Eto.Forms.TableLayout {Spacing=new Eto.Drawing.Size(MappingSpacing,MappingSpacing),Rows={
            new Eto.Forms.TableRow(new Eto.Forms.Label {Text=Path.GetFileName(path)}),
            new Eto.Forms.TableRow(new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Horizontal,Spacing=MappingSpacing,Items={new Eto.Forms.Label {Text="Merge gap (in)"},spacing}}),
            new Eto.Forms.TableRow(new Eto.Forms.StackLayout {Orientation=Eto.Forms.Orientation.Horizontal,Spacing=MappingSpacing,Items={overwrite,merge,cancel}})}};
          dialog.DefaultButton=cancel;dialog.AbortButton=cancel;
          overwrite.Click+=(_,_)=>dialog.Close(ExistingFileAction.Overwrite);merge.Click+=(_,_)=>dialog.Close(ExistingFileAction.Merge);cancel.Click+=(_,_)=>dialog.Close(ExistingFileAction.Cancel);
          var action=dialog.ShowModal(this);
          if(action==ExistingFileAction.Merge)
          {
            MergeSpacingInches=spacing.Value;
            if(!ToolsOptionStore.Update(nameof(vExportPatternSmith),section=>section["mergeGapInches"]=MergeSpacingInches))
              Log.Write(nameof(vExportPatternSmith),"could not save merge spacing: {0}",ToolsOptionStore.LastError);
          }
          return action;
        }
        finally{if(_busy)_exportClock.Start();}
      }
      internal bool BrowseDestination(Func<string,string?>? choose=null)
      {
        _exportClock.Stop();
        try
        {
          string? path;
          if(choose!=null)path=choose(_outputPath.Text);
          else
          {
            using var save=new Eto.Forms.SaveFileDialog {Title="Export PatternSmith project",FileName=_outputPath.Text,Filters={new Eto.Forms.FileFilter("PatternSmith project",".project")}};
            path=save.ShowDialog(this)==Eto.Forms.DialogResult.Ok?save.FileName:null;
          }
          if(path==null)return false;
          _outputPath.Text=NormalizeProjectPath(path);return true;
        }
        finally{if(_busy)_exportClock.Start();}
      }
      internal void RememberSuccessfulOutput(string destination)
      {
        if(_document!=null)RememberSessionOutput(_document,destination);
        try
        {
          if(!ToolsOptionStore.Update("vExportPatternSmith",section=>RememberOutputPath(section,destination)))
            Log.Write(nameof(vExportPatternSmith),"export succeeded, but filename history could not be saved: {0}",ToolsOptionStore.LastError);
        }
        catch(Exception ex){Log.Write(nameof(vExportPatternSmith),"export succeeded, but filename history could not be saved: {0}",ex);}
      }
      private Color CustomColor(string name)
      {
        string? saved=_customColors[name] is JsonValue value&&value.TryGetValue<string>(out var text)?text:null;
        if(MaterialAppearance.ColorFromHex(saved) is {} argb)return Color.FromArgb(argb);
        var random=new Eto.Drawing.ColorHSL((float)(Random.Shared.NextDouble()*360),
          (float)Math.Clamp(Config(nameof(CustomMaterialSaturation),CustomMaterialSaturation),0,1),
          (float)Math.Clamp(Config(nameof(CustomMaterialLightness),CustomMaterialLightness),0,1),1).ToColor();
        var color=Color.FromArgb(random.ToArgb());_customColors[name]="#"+unchecked((uint)color.ToArgb()).ToString("X8",CultureInfo.InvariantCulture);
        return color;
      }
      private void ApplyCustomColor(XElement table,string name)
      {
        var color=CustomColor(name);
        table.SetAttributeValue("materialHue",Number(color.GetHue()/360.0));table.SetAttributeValue("materialSaturation",Number(color.GetSaturation()));
        table.SetAttributeValue("materialLightness",Number(color.GetBrightness()));table.SetAttributeValue("materialAlpha",Number(color.A/255.0));
      }
    }

    private static PatternSmithTargetVersion ReadTargetVersion(JsonObject? section)
    {
      if(ToolsOptionStore.TryGetString(section,TargetVersionKey,out var name))
      {
        if(name.Equals("PatternSmith10",StringComparison.OrdinalIgnoreCase))return PatternSmithTargetVersion.PatternSmith10And11;
        if(Enum.TryParse<PatternSmithTargetVersion>(name,true,out var saved)&&Enum.IsDefined(saved))return saved;
      }
      var fallback=Config(nameof(LegacyTableLabelFontSizing),LegacyTableLabelFontSizing)?PatternSmithTargetVersion.PatternSmith10And11:DefaultTargetVersion;
      return Config(nameof(DefaultTargetVersion),fallback);
    }
    private static string ReadCurveMode()=>ToolsOptionStore.Read("vExportPatternSmith",section=>ToolsOptionStore.TryGetString(section,"curve_mode",out var value)?value:Config(nameof(DefaultCurveMode),DefaultCurveMode));
    private static double ReadCurveError()=>ToolsOptionStore.Read("vExportPatternSmith",section=>ToolsOptionStore.TryGetDouble(section,"curve_error",out double value)&&double.IsFinite(value)&&value>=0?value:Math.Max(0,Config(nameof(DefaultCurveErrorInches),DefaultCurveErrorInches)));

    private static CatalogResult ReadCatalogWithUi(CancellationToken cancellationToken=default)
    {
      using var cancel=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
      EventHandler escape=(_,_)=>cancel.Cancel();RhinoApp.EscapeKeyPressed+=escape;
      try
      {
        return WaitForCatalogWithUi(Task.Run(()=>LoadMaterialCatalog(cancel.Token),cancel.Token));
      }
      finally{RhinoApp.EscapeKeyPressed-=escape;}
    }

    private static CatalogResult WaitForCatalogWithUi(Task<CatalogResult> pending)
    {
      while(!pending.IsCompleted){RhinoApp.Wait();Thread.Sleep(Math.Max(1,Config(nameof(BuilderPollMilliseconds),BuilderPollMilliseconds)));}
      return pending.GetAwaiter().GetResult();
    }

    private static CatalogResult LoadMaterialCatalog(CancellationToken cancellationToken)=>PatternSmithCatalog.Load(cancellationToken);

    private static string Number(double value)
    {if(!double.IsFinite(value))throw new InvalidOperationException("A prepared coordinate is not finite.");return value.ToString("R",CultureInfo.InvariantCulture);}
  }
}

namespace vTools.Commands
{
  using System;
  using System.Linq;
  using System.IO.Compression;
  using System.Xml;
  using PlotContract = PatternSmithProjectPlotContract;

public sealed partial class vExportPatternSmith
{
  private sealed class OutsideCutPerimeterException(string message,Guid[] sources,bool canRetryWithBox) : InvalidOperationException(message)
  {
    internal Guid[] Sources {get;}=sources;
    internal bool CanRetryWithBox {get;}=canRetryWithBox;
  }

  private static void BuildNativeProject(System.Xml.Linq.XDocument request, string outputPath,CancellationToken cancellationToken=default,
    Action<int,string>? report=null,bool prepareOnly=false,bool background=false,Action<int>? reportBoxFallbacks=null,Action<int>? reportEdgeNotchMoves=null)
  {
    cancellationToken.ThrowIfCancellationRequested();report?.Invoke(0,"Starting native PatternSmith writer");
    // Prepared native jobs share this full-export snapshot with the UI's read-only cache comparison.
    if(prepareOnly)request.Root!.SetAttributeValue("prepareSplinesOnly",true);
    else request.Root!.Attribute("prepareSplinesOnly")?.Remove();
    string libraryDirectory = FindPatternSmithLibrary();
    string runtimeRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), RuntimeFolderName, BuilderFolderName);
    string runtime = System.IO.Path.Combine(runtimeRoot, Guid.NewGuid().ToString("N"));
    string nativeOutput=System.IO.Path.Combine(runtime,NativeOutputFileName);
    string destination = System.IO.Path.GetFullPath(outputPath);
    string directory = System.IO.Path.GetDirectoryName(destination) ?? throw new System.IO.IOException("The export path has no directory.");
    if (!System.IO.Directory.Exists(directory)) throw new System.IO.DirectoryNotFoundException(directory);
    System.IO.Directory.CreateDirectory(runtime);
    bool cancelled = false;
    System.Diagnostics.Process? process=null;
    EventHandler escape = (_, _) => cancelled = true;
    if(!prepareOnly&&!background)Rhino.RhinoApp.EscapeKeyPressed += escape;
    try
    {
      string helper = System.IO.Path.Combine(runtime, "PatternSmithBuilder.exe");
      using (var resource = typeof(vExportPatternSmith).Assembly.GetManifestResourceStream(NativeBuilderResourceName)
          ?? throw new InvalidOperationException("The PatternSmith exporter resource is missing; rebuild vTools."))
      using (var file = new System.IO.FileStream(helper, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
        resource.CopyTo(file);
      string input = System.IO.Path.Combine(runtime, "request.xml");
      request.Save(input);
      var start = new System.Diagnostics.ProcessStartInfo(helper)
      {
        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = runtime,
        RedirectStandardOutput = true, RedirectStandardError = true,
      };
      start.ArgumentList.Add(libraryDirectory);
      start.ArgumentList.Add(input);
      start.ArgumentList.Add(nativeOutput);
      process = System.Diagnostics.Process.Start(start)
        ?? throw new InvalidOperationException("Could not start the PatternSmith project builder.");
      var updates=new System.Collections.Concurrent.ConcurrentQueue<string>();
      var stdout = ReadNativeOutput(process.StandardOutput,updates);
      var stderr = process.StandardError.ReadToEndAsync();
      var watch = System.Diagnostics.Stopwatch.StartNew();
      while (!process.WaitForExit(Math.Max(1,Config(nameof(BuilderPollMilliseconds),BuilderPollMilliseconds))))
      {
        if(!prepareOnly&&!background)Rhino.RhinoApp.Wait();
        while(updates.TryDequeue(out var update))
        {
          var fields=update.Split(new[]{'|'},3);
          if(fields.Length==3&&int.TryParse(fields[1],System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out int percent))report?.Invoke(Math.Clamp(percent,0,100)*96/100,fields[2]);
        }
        if (!cancelled&&!cancellationToken.IsCancellationRequested && watch.ElapsedMilliseconds < Math.Max(1,Config(nameof(BuilderTimeoutMilliseconds),BuilderTimeoutMilliseconds))) continue;
        try { process.Kill(); process.WaitForExit(); } catch (InvalidOperationException) { }
        Log.Write(nameof(vExportPatternSmith),"native writer interrupted: output={0}; diagnostics={1}",stdout.GetAwaiter().GetResult(),stderr.GetAwaiter().GetResult());
        if (cancelled||cancellationToken.IsCancellationRequested) throw new OperationCanceledException("PatternSmith export cancelled.");
        throw new TimeoutException("PatternSmith project building timed out; the destination was not replaced.");
      }
      string output = stdout.GetAwaiter().GetResult(), error = stderr.GetAwaiter().GetResult();
      if(cancelled)cancellationToken=new CancellationToken(true);
      cancellationToken.ThrowIfCancellationRequested();
      if (!string.IsNullOrWhiteSpace(output)) Log.Write(nameof(vExportPatternSmith), "native builder: {0}", output.Trim());
      if(!prepareOnly&&process.ExitCode==0)
      {
        const string edgeNotchMovePrefix="EDGE NOTCH MOVE|";
        var moves=output.Split('\n').Where(line=>line.StartsWith(edgeNotchMovePrefix,StringComparison.Ordinal))
          .Select(line=>line[edgeNotchMovePrefix.Length..].TrimEnd('\r').Split('|',3))
          .Where(fields=>fields.Length==3).ToArray();
        if(moves.Length>0)
        {
          reportEdgeNotchMoves?.Invoke(moves.Sum(fields=>int.Parse(fields[0],System.Globalization.CultureInfo.InvariantCulture)));
          string message="vExportPatternSmith: moved edge notches inward in the export only: "+
            string.Join("; ",moves.Select(fields=>fields[2]+" ("+fields[0]+" at "+fields[1]+" in)"))+".";
          if(background)Eto.Forms.Application.Instance.AsyncInvoke(()=>{if(!cancellationToken.IsCancellationRequested)Rhino.RhinoApp.WriteLine(message);});
          else Rhino.RhinoApp.WriteLine(message);
        }
      }
      const string splineSectionsPrefix="SPLINE SECTIONS|";
      var splineSections=output.Split('\n').Where(line=>line.StartsWith(splineSectionsPrefix,StringComparison.Ordinal))
        .Select(line=>line[splineSectionsPrefix.Length..].TrimEnd('\r')).ToArray();
      if(!prepareOnly&&process.ExitCode==0&&splineSections.Length>0)
      {
        string message="vExportPatternSmith: used verified native spline sections for "+string.Join(", ",splineSections)+".";
        if(background)Eto.Forms.Application.Instance.AsyncInvoke(()=>{if(!cancellationToken.IsCancellationRequested)Rhino.RhinoApp.WriteLine(message);});
        else Rhino.RhinoApp.WriteLine(message);
      }
      foreach(string note in output.Split('\n').Where(line=>line.StartsWith("OUTSIDE LABEL|",StringComparison.Ordinal)))
      {
        var fields=note.TrimEnd('\r').Split('|');if(fields.Length<2)continue;
        string message="vExportPatternSmith: "+fields[1]+" has text outside its cut outline; labels retained. PatternSmith may reserve rectangular nesting clearance.";
        if(background)Eto.Forms.Application.Instance.AsyncInvoke(()=>{if(!cancellationToken.IsCancellationRequested)Rhino.RhinoApp.WriteLine(message);});
        else Rhino.RhinoApp.WriteLine(message);
      }
      foreach(string note in output.Split('\n').Where(line=>line.StartsWith("INSIDE PLOT|",StringComparison.Ordinal)))
      {
        var fields=note.TrimEnd('\r').Split('|');if(fields.Length<3)continue;
        string message="vExportPatternSmith: "+fields[1]+" has verified plot curves inside or on its cut outline. Existing placements are unchanged; PatternSmith may use a rectangular footprint when re-nesting.";
        if(background)Eto.Forms.Application.Instance.AsyncInvoke(()=>{if(!cancellationToken.IsCancellationRequested)Rhino.RhinoApp.WriteLine(message);});
        else Rhino.RhinoApp.WriteLine(message);
      }
      int flatEffectPatterns=output.Split('\n').Count(line=>line.StartsWith("NATIVE EFFECT FALLBACK|",StringComparison.Ordinal));
      if(flatEffectPatterns>0)
      {
        string message="vExportPatternSmith: kept prepared seam or notch curves in "+CountText.Format(flatEffectPatterns,"pattern")+
          " because the editable effects could not reproduce the export geometry.";
        if(background)Eto.Forms.Application.Instance.AsyncInvoke(()=>{if(!cancellationToken.IsCancellationRequested)Rhino.RhinoApp.WriteLine(message);});
        else Rhino.RhinoApp.WriteLine(message);
      }
      if (!string.IsNullOrWhiteSpace(error)) Log.Write(nameof(vExportPatternSmith), "native builder diagnostics: {0}", error.Trim());
      if (process.ExitCode != 0)
      {
        const string outsideCutPrefix="OUTSIDE CUT OBJECT|";
        var sources=output.Split('\n').Where(line=>line.StartsWith(outsideCutPrefix,StringComparison.Ordinal))
          .Select(line=>Guid.TryParseExact(line[outsideCutPrefix.Length..].Trim(),"N",out var id)?id:Guid.Empty)
          .Where(id=>id!=Guid.Empty).Distinct().ToArray();
        bool canRetryWithBox=output.Split('\n').Any(line=>line.TrimEnd('\r')=="BOX PERIMETER AVAILABLE");
        if(sources.Length>0||canRetryWithBox)
        {
          var failure=error.Split('\n').Select(line=>line.Trim()).FirstOrDefault(line=>line.StartsWith("System.IO.InvalidDataException: ",StringComparison.Ordinal));
          throw new OutsideCutPerimeterException((failure?["System.IO.InvalidDataException: ".Length..]??"PatternSmith found geometry outside the cut perimeter.")+
            (sources.Length>0?" Review the highlighted Rhino objects.":""),sources,canRetryWithBox);
        }
        throw new InvalidOperationException("PatternSmith project building failed: " + (string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim()));
      }
      if(prepareOnly){report?.Invoke(100,"Curves ready");return;}
      const string boxPrefix="BOX PERIMETER FALLBACK|";
      var boxed=output.Split('\n').Where(line=>line.StartsWith(boxPrefix,StringComparison.Ordinal))
        .Select(line=>line[boxPrefix.Length..].TrimEnd('\r').Split('|')[0]).ToArray();
      if(boxed.Length>0)
      {
        reportBoxFallbacks?.Invoke(boxed.Length);
        string message="vExportPatternSmith: Box nesting perimeter used for "+string.Join(", ",boxed)+". Prepared cutting paths and placed copies are unchanged.";
        if(background)Eto.Forms.Application.Instance.AsyncInvoke(()=>{if(!cancellationToken.IsCancellationRequested)Rhino.RhinoApp.WriteLine(message);});
        else Rhino.RhinoApp.WriteLine(message);
      }
      report?.Invoke(98,"Verifying exported project");if(!background)Rhino.RhinoApp.Wait();cancellationToken.ThrowIfCancellationRequested();
      if((bool?)request.Root.Attribute("clipboardPatterns")==true)
        PatternSmithClipboard.ReadPreparedPayload(nativeOutput);
      else
      using (var archive = System.IO.Compression.ZipFile.OpenRead(nativeOutput))
      {
        var entry = archive.GetEntry("project.xml") ?? throw new System.IO.InvalidDataException("The generated project has no project.xml.");
        using var stream = entry.Open();
        var project = System.Xml.Linq.XDocument.Load(stream);
        if (project.Root?.Name != System.Xml.Linq.XName.Get("PresentationProject", "http://autometrix.com/xml"))
          throw new System.IO.InvalidDataException("The generated file is not a PatternSmith project.");
      }
      PublishNativeProject(nativeOutput,destination,cancellationToken,()=>cancelled,pumpMessages:!background,notifyFileWatcher:false);report?.Invoke(100,"Export complete");
      Log.Write(nameof(vExportPatternSmith), "exported native project path={0}", destination);
    }
    finally
    {
      if(process!=null)
      {
        try{if(!process.HasExited){process.Kill();process.WaitForExit();}}catch(InvalidOperationException){}
        process.Dispose();
      }
      if(!prepareOnly&&!background)Rhino.RhinoApp.EscapeKeyPressed -= escape;
      try
      {
        string checkedRoot = System.IO.Path.GetFullPath(runtimeRoot).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        string checkedRuntime = System.IO.Path.GetFullPath(runtime);
        if (checkedRuntime.StartsWith(checkedRoot, StringComparison.OrdinalIgnoreCase) && System.IO.Directory.Exists(checkedRuntime))
          System.IO.Directory.Delete(checkedRuntime, recursive: true);
      }
      catch (Exception ex) { Log.Write(nameof(vExportPatternSmith), "temporary builder cleanup failed: {0}", ex.Message); }
    }
  }
  private static void PublishNativeProject(string source,string outputPath,CancellationToken cancellationToken,Func<bool>? cancelled=null,bool pumpMessages=true,bool notifyFileWatcher=true,bool overwrite=true,IReadOnlyDictionary<string,bool>? plotOverrides=null,bool preserveProjectExtensions=false,string? expectedDestinationHash=null)
  {
    cancellationToken.ThrowIfCancellationRequested();
    string destination=System.IO.Path.GetFullPath(outputPath);
    string directory=System.IO.Path.GetDirectoryName(destination)??throw new System.IO.IOException("The export path has no directory.");
    string temporary=System.IO.Path.Combine(directory,"."+System.IO.Path.GetFileNameWithoutExtension(destination)+".vTools-"+Guid.NewGuid().ToString("N")+".project");
    try
    {
      var extensions=preserveProjectExtensions?ReadProjectExtensions(destination):null;
      var attributes=extensions==null?new Dictionary<string,string>(StringComparer.Ordinal):new(extensions,StringComparer.Ordinal);
      if(plotOverrides!=null)foreach(var option in plotOverrides)attributes[option.Key]=XmlConvert.ToString(option.Value);
      if(attributes.Count>0)WriteProjectRootAttributes(source,temporary,attributes,cancellationToken);
      else System.IO.File.Copy(source,temporary,overwrite:false);
      if(pumpMessages)Rhino.RhinoApp.Wait();if(cancelled?.Invoke()==true)throw new OperationCanceledException();cancellationToken.ThrowIfCancellationRequested();
      if(expectedDestinationHash!=null&&ProjectFileHash(destination)!=expectedDestinationHash)
        throw new IOException("The existing project changed while merging. Export again to avoid replacing newer changes.");
      if(extensions!=null&&!SameProjectExtensions(extensions,ReadProjectExtensions(destination)))
        throw new IOException("The project's saved extension settings changed while exporting. Export again to keep the new settings.");
      try{System.IO.File.Move(temporary,destination,overwrite:overwrite);}
      catch(IOException error) when(!overwrite&&System.IO.File.Exists(destination))
      {throw new IOException("A project appeared at this filename during export. Click Export again to choose Overwrite or Merge.",error);}
      if(notifyFileWatcher)
      {
        // PS handles the replacement as a rename, not a content change. Touch only after its rename handler can re-arm the watcher.
        var settle=System.Diagnostics.Stopwatch.StartNew();int delay=Math.Max(0,Config(nameof(PublishTouchDelayMilliseconds),PublishTouchDelayMilliseconds));
        while(settle.ElapsedMilliseconds<delay)
        {if(pumpMessages)Rhino.RhinoApp.Wait();Thread.Sleep((int)Math.Min(Math.Max(1,Config(nameof(BuilderPollMilliseconds),BuilderPollMilliseconds)),Math.Max(1,delay-settle.ElapsedMilliseconds)));}
        try{System.IO.File.SetLastWriteTimeUtc(destination,DateTime.UtcNow);}
        catch(Exception error){Log.Write(nameof(vExportPatternSmith),"project saved, but reload notification failed: {0}",error.Message);}
      }
    }
    finally
    {
      try{if(System.IO.File.Exists(temporary))System.IO.File.Delete(temporary);}
      catch(Exception error){Log.Write(nameof(vExportPatternSmith),"temporary output cleanup failed: {0}",error.Message);}
    }
  }
  private static bool IsProjectRoot(XmlReader reader)=>reader.MoveToContent()==XmlNodeType.Element&&
    reader.LocalName=="PresentationProject"&&reader.NamespaceURI==PlotContract.ProjectNamespace;

  private static bool SameProjectExtensions(Dictionary<string,string> before,Dictionary<string,string> after)=>
    before.Count==after.Count&&before.All(pair=>after.TryGetValue(pair.Key,out var value)&&pair.Value==value);

  private static Dictionary<string,string> ReadProjectExtensions(string path)
  {
    var extensions=new Dictionary<string,string>(StringComparer.Ordinal);
    if(!System.IO.File.Exists(path))return extensions;
    using var file=System.IO.File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
    using var archive=new ZipArchive(file,ZipArchiveMode.Read);
    var entries=archive.Entries.Where(entry=>entry.FullName==PlotContract.ProjectEntry).ToArray();
    if(entries.Length!=1)throw new InvalidDataException("Cannot retain existing project settings: the file has no unique PatternSmith project XML.");
    using var stream=entries[0].Open();
    using var reader=XmlReader.Create(stream,new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null});
    if(!IsProjectRoot(reader))throw new InvalidDataException("Cannot retain existing project settings: the project XML has an invalid root.");
    // Fixer stores project-level extensions as unqualified attributes. Table attributes carry IDs from the replaced geometry.
    while(reader.MoveToNextAttribute())
    {
      string name=reader.LocalName;
      bool tableAttribute=name.StartsWith("table",StringComparison.Ordinal)&&name.Length>5&&char.IsUpper(name[5]);
      if(reader.NamespaceURI.Length==0&&!PlotContract.Keys.Contains(name,StringComparer.Ordinal)&&!tableAttribute)
        extensions.Add(name,reader.Value);
    }
    return extensions;
  }

  private static void WriteProjectRootAttributes(string source,string stagedProject,IReadOnlyDictionary<string,string> attributes,CancellationToken cancellationToken)
  {
    using var original=ZipFile.OpenRead(source);
    if(original.Entries.Count(entry=>entry.FullName==PlotContract.ProjectEntry)!=1)
      throw new InvalidDataException("The export has no unique PatternSmith project XML.");
    using var staged=System.IO.File.Open(stagedProject,FileMode.CreateNew,FileAccess.Write);
    using var archive=new ZipArchive(staged,ZipArchiveMode.Create);
    foreach(var entry in original.Entries)
    {
      cancellationToken.ThrowIfCancellationRequested();
      if(entry.FullName==PlotContract.ObsoleteEntry)continue;
      var copy=archive.CreateEntry(entry.FullName,CompressionLevel.Optimal);
      copy.LastWriteTime=entry.LastWriteTime;copy.ExternalAttributes=entry.ExternalAttributes;
      using var input=entry.Open();using var output=copy.Open();
      if(entry.FullName!=PlotContract.ProjectEntry){input.CopyTo(output);continue;}
      // Read just one XML subtree at a time; large projects need no second in-memory geometry model.
      using var reader=XmlReader.Create(input,new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null});
      if(!IsProjectRoot(reader))
        throw new InvalidDataException("The export has an invalid PatternSmith project root.");
      using var writer=XmlWriter.Create(output);
      writer.WriteStartElement(reader.Prefix,reader.LocalName,reader.NamespaceURI);
      while(reader.MoveToNextAttribute())
        if(reader.NamespaceURI.Length!=0||!attributes.ContainsKey(reader.LocalName))
          writer.WriteAttributeString(reader.Prefix,reader.LocalName,reader.NamespaceURI,reader.Value);
      foreach(var attribute in attributes)writer.WriteAttributeString(attribute.Key,attribute.Value);
      reader.MoveToElement();
      if(!reader.IsEmptyElement)
      {
        reader.Read();
        while(!(reader.NodeType==XmlNodeType.EndElement&&reader.Depth==0))
        {
          cancellationToken.ThrowIfCancellationRequested();
          if(reader.EOF)throw new InvalidDataException("The export has incomplete PatternSmith project XML.");
          writer.WriteNode(reader,defattr:false);
        }
      }
      writer.WriteEndElement();
      while(reader.Read()) { }
    }
  }
  private static async Task<string> ReadNativeOutput(System.IO.StreamReader reader,System.Collections.Concurrent.ConcurrentQueue<string> updates)
  {
    var output=new System.Text.StringBuilder();string? line;
    while((line=await reader.ReadLineAsync().ConfigureAwait(false))!=null)
    {output.AppendLine(line);if(line.StartsWith("PROGRESS|",StringComparison.Ordinal))updates.Enqueue(line);}
    return output.ToString();
  }

  internal static string FindPatternSmithLibrary()
  {
    var roots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
      .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);
    foreach (string root in roots)
    {
      string vendor = System.IO.Path.Combine(root, "Autometrix");
      if (!System.IO.Directory.Exists(vendor)) continue;
      foreach (string candidate in System.IO.Directory.EnumerateDirectories(vendor, "PatternSmith*"))
      {
        string core = System.IO.Path.Combine(candidate, "Autometrix.Core.dll");
        if (!System.IO.File.Exists(core)) continue;
        try
        {
          if (System.Reflection.AssemblyName.GetAssemblyName(core).Version?.ToString() == SupportedPatternSmithVersion &&
              System.IO.File.Exists(System.IO.Path.Combine(candidate, "Autometrix.Conversion.dll"))) return candidate;
        }
        catch (System.IO.IOException) { }
        catch (BadImageFormatException) { }
      }
    }
    throw new InvalidOperationException("Direct project export requires installed PatternSmith " + SupportedPatternSmithVersion + ".");
  }
}

}

#endif

namespace vTools.Commands
{
  internal enum PatternSmithFillSource {Off,Material,Custom}

  internal static class PatternSmithTableInformationContract
  {
    internal const bool DefaultPreviews=true; // true adds reference-only previews to populated tables' labels; false keeps only text and its frame.
    internal const string NameSuffix=" information"; // Suffix distinguishing generated table annotations from the real patterns.
    internal const string PreviewLayer="vTools Table Preview"; // Dedicated Reference-only layer containing the preview panel and its sampled copy paths.
    internal const string NestIdMember="VToolsTableInformationNestId"; // Serialized native nest GUID; keeps labels attached even when display names repeat.
    internal const string PartLabelMember="VToolsPreviewPartLabel"; // Authored main label for a copy preview; an empty value records that the part has none.
  }

  internal static class PatternSmithEdgeNotchMove
  {
    internal const double StepInches=.001; // Positive inch increments for finding a passing move.
    internal const double MaximumInches=.100; // Hard upper limit in inches, also bounding the number of native perimeter trials.
  }

  internal static class PatternSmithUsagePrecision
  {
    private const int MinimumDecimals=0; // Whole units are the coarsest accepted display precision.
    private const int MaximumDecimals=3; // Thousandths of a unit are the finest accepted display precision.
    internal const int DefaultYards=global::vTools.NestTableMeasurements.YardDecimals; // Default displayed precision is a tenth of a yard.

    internal static int Clamp(double decimals)
    {
      return (int)System.Math.Max(MinimumDecimals,System.Math.Min(MaximumDecimals,decimals));
    }
  }

  internal static class PatternSmithProjectPlotContract
  {
    internal const string ProjectEntry="project.xml"; // Native archive member whose root holds the plot overrides.
    internal const string ProjectNamespace="http://autometrix.com/xml"; // Native PresentationProject root namespace; the override attributes are unqualified.
    internal const string ObsoleteEntry="patternsmith-fixer/plot-options.json"; // Obsolete archive entry to discard without opening.
    internal const string Reordering="enableReordering",CommonLines="removeCommonLines",MaterialEdge="omitMaterialEdge",
      PerimetersLast="cutPerimetersLast",Notches="cutNotchesWithInternals",Reversal="allowElementReversal"; // Exact case-sensitive Fixer root attribute names; missing inherits.
    internal static readonly string[] Keys={Reordering,CommonLines,MaterialEdge,PerimetersLast,Notches,Reversal}; // Stable display and Rhino metadata order.
    internal static string TableAttribute(string key)
    {
      return "table"+System.Char.ToUpperInvariant(key[0])+key.Substring(1);
    }
  }

  internal static class PatternSmithPartContract
  {
    internal const string StateMember="VToolsPartState"; // Opaque JSON data-contract extension on a native Pattern, preserved on save.
    internal const string ConstraintNamespace="http://autometrix.com/xml/nesting"; // Native namespace of the companion constraint record.
    internal const string CollectionNamespace="http://schemas.datacontract.org/2004/07/System.Collections.ObjectModel"; // WPF clipboard read-only collection wrappers.
    internal const string MaterialEnforcedKey="PatternSmith.materialEnforced"; // true preserves native Strict material, false preserves Loose for assigned standalone parts.
    internal const double FreeRotationStep=0.001; // Native rotation step in radians used by PatternSmith to represent unrestricted rotation.
  }

  internal static class PatternSmithMaterialIdentity
  {
    // Project-only IDs, separate from the friendly material name.
    private const string Prefix="c"; // Native project-only business-ID namespace; no friendly name is repeated.
    private const int Capacity=10000; // Maximum distinct custom materials in one project; identifiers start at c1 with no zero padding.
    internal static System.Collections.Generic.Dictionary<string,string> Allocate(System.Collections.Generic.IEnumerable<string> names,System.Collections.Generic.IEnumerable<string> reserved,
      System.Collections.Generic.IDictionary<string,string> saved)
    {
      var used=new System.Collections.Generic.HashSet<string>(reserved,System.StringComparer.OrdinalIgnoreCase);
      var result=new System.Collections.Generic.Dictionary<string,string>(System.StringComparer.OrdinalIgnoreCase);
      var requested=names.Distinct(System.StringComparer.OrdinalIgnoreCase).ToArray();
      foreach(var pair in saved)
      {
        if(requested.Contains(pair.Key,System.StringComparer.OrdinalIgnoreCase)&&System.Text.RegularExpressions.Regex.IsMatch(pair.Value,"^c[1-9][0-9]*$")&&used.Add(pair.Value))result[pair.Key]=pair.Value;
      }
      int next=1;
      foreach(string name in requested)
      {
        if(result.ContainsKey(name))continue;
        bool allocated=false;
        while(next<=Capacity)
        {
          string id=Prefix+(next++).ToString(System.Globalization.CultureInfo.InvariantCulture);
          if(!used.Add(id))continue;result[name]=id;allocated=true;break;
        }
        if(!allocated)throw new System.InvalidOperationException("The project has too many Custom material IDs.");
      }
      return result;
    }
  }
}
