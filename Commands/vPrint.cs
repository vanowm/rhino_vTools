using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using System.Globalization;
using System.Linq;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Font = System.Drawing.Font;
using Forms = System.Windows.Forms;
using Matrix = System.Drawing.Drawing2D.Matrix;
using ObjectAttributes = Rhino.DocObjects.ObjectAttributes;
using PageSettings = System.Drawing.Printing.PageSettings;
using Point = System.Drawing.Point;

namespace vTools.Commands;

public sealed class vPrint : vToolsCommand
{
  // Print defaults. Layout distances are in hundredths of a physical inch unless noted.
  private const float PaperUnitsPerInch = 100; // Windows paper dimensions and margins use hundredths of an inch.
  private const double MillimetersPerInch = 25.4; // Rhino plot weights are specified in millimeters regardless of the document units.
  private const decimal DefaultSpacingInches = 0.06m; // Initial horizontal and vertical label separation, in inches on paper.
  private const decimal MaximumSpacingInches = 3m; // Largest accepted label separation, in inches on paper.
  private const decimal SpacingIncrementInches = 0.02m; // Label spacing spinner step, in inches on paper.
  private const bool DefaultSideways = true; // True allows individual labels to turn when needed; false keeps all labels horizontal.
  private const bool DefaultShowNotchLabels = true; // True prints notch numbers and leaders; false prints the same layout without either.
  private const int SelectionQuietMilliseconds = 120; // Wait this long after the last Rhino selection event before recapturing parts.
  private const decimal DefaultSeamGapInches = 0.22m; // Target opening between adjacent straight edges, in paper inches; zero leaves the arrangement untouched.
  private const decimal MaximumSeamGapInches = 0.5m; // Largest allowable local opening, in paper inches.
  private const int DefaultPageMargin = 25; // Initial minimum paper margin, in hundredths of an inch.
  private const int FallbackPaperWidth = 850, FallbackPaperHeight = 1100; // US Letter dimensions when no printer is configured.
  private const string FallbackPaperName = "Letter"; // Paper picker name when no driver supplies a default.
  private const PageOrientation DefaultPageOrientation = PageOrientation.Auto; // Fit the selected geometry; Portrait and Landscape override the fit.
  private const decimal MaximumPageMarginInches = 100m; // Entry limit per edge in inches; margins must still fit the selected sheet.
  private const decimal PageMarginStepInches = 0.05m; // Margin spinner increment in inches.
  private const int PrinterPickerWidth = 212, PaperPickerWidth = 146, OrientationPickerWidth = 94; // Fixed field widths at default DPI.
  private const float PreferredLabelPoints = 11, MinimumLabelPoints = 7; // Paper font sizes in points; compact only when useful.
  private const float FontPointsPerInch = 72; // Typographic points per inch.
  private const float LabelInset = 3; // Small ink clearance around a printed seam label, in hundredths of an inch.
  private const float LabelSearchStep = 6; // Distance between trial label positions near a seam, in hundredths of an inch.
  private const int LabelSearchRadius = 16; // Search radius in steps for labels connected to their notches by a leader.
  private const float StrokeWidth = 1.0f; // Printed outline width, in hundredths of an inch.
  private const float BoundaryStrokeWidth = 2.2f; // Bold cut-perimeter weight in hundredths of an inch; details stay at the regular stroke width.
  private const double PerimeterSewReachInches = 2; // Largest expected allowance offset when recognizing a sew line alongside the cut perimeter.
  private const double PerimeterSewTangentCosine = 0.87; // Sew and cut tangents must align within roughly 30 degrees, in either direction.
  private const int PerimeterSewSamples = 9; // Interior stations tested along a sew candidate; one may miss near a turn.
  private const string SplitSewLineName = "PartSplitSewLine"; // Authored vPartSplit sew line; omitted only if it follows the perimeter.
  private const string SewLayerName = "Sew"; // Conventional sew layer leaf; proximity to the perimeter is still required.
  private const string PlotLayerName = "Plot"; // Case-insensitive layer leaf whose interior curves retain their Rhino display colors.
  private const float PointRadius = 1.5f; // Printed point mark radius, in hundredths of an inch.
  private const float PaperContentInset = 2; // Extra ink clearance from the printable area, in hundredths of an inch.
  private const float LabelGutter = 36; // Total reserve across either paper axis for callouts at the outside of the assembly.
  private const float LeaderWidth = 0.7f; // Printed leader width, in hundredths of an inch, lighter than the part outline.
  private const float PrintedNotchTolerance = LeaderWidth; // Same-caption targets within one printed leader width read as one point.
  private const float LeaderDashLength = 3 * LeaderWidth, LeaderDashGap = LeaderWidth; // Physical dash and gap lengths matching the preview's dashed leader.
  private const float LeaderTextClearance = 1.5f; // Leader clearance from letter bounds, in hundredths of an inch.
  private const float LeaderTipRadius = 1.2f; // Filled dot radius at a notch station, in hundredths of an inch.
  private const float LocalLabelReach = 25; // Maximum distance for a label that identifies its edge without a leader, in hundredths of an inch.
  private const float PaperFacingReach = 62; // Outside edges this close to the printable margin get an extra leaderless trial along the part edge.
  private const int PaperEdgeSlideSteps = 3; // Maximum six-hundredth-inch steps away from a notch along its own edge.
  private const int ReflowEdgeSlideSteps = 2; // Local recovery may slide this many normal search steps along the same edge.
  private const int ReflowNeighborLimit = 4; // Maximum nearby blocking captions reconsidered per missing label.
  private const int ReflowAttemptLimit = 24; // Maximum two-label rearrangements per layout recovery pass.
  private const float EdgeLabelClearance = 12; // Maximum distance from the actual notch to a leaderless label's ink box.
  private const float SharedLabelSlide = 6; // Small extra along-edge allowance for a number in the gap between two verified mates.
  private const float SharedGapClearance = 17; // Maximum paper distance to each notch for a label between two facing edges.
  private const float SharedLabelInset = 2.0f; // Ink-to-outline clearance for a caption centered in a shared gap.
  private const float TightMarginLabelInset = 1.25f; // Minimum caption-to-part clearance at a tight paper margin.
  private const float TightMarginPageInset = 0.25f; // Extra clearance for tightly wrapped labels inside the already-inset paper area.
  private const float SharedFacingDot = -0.5f; // Facing normals can differ up to 60 degrees from exact opposition in a shared gap.
  private const float EdgeMouthReach = 7; // Maximum inset for treating a physical notch as belonging to the adjacent outer edge.
  private const float CornerLabelReach = 24; // Maximum paper distance from a notch station to a shared corner.
  private const float CornerLabelNudge = 12; // Preferred distance to move label ink along its edge, in hundredths of an inch.
  private const float CornerTurnSin = 0.35f; // Minimum sine of the turn between two edges to treat them as a corner.
  private const float ShortLeaderReach = 43; // Try individual callouts this close to each edge before routing a shared label.
  private const float MaxSharedLeaderLength = 80; // Skip wraparound shared leaders longer than this on either edge, in hundredths of an inch.
  private const float CloseNotchSpan = 46; // Search radius and station span for bent short leaders, in hundredths of an inch.
  private const float TightNotchSpan = 20; // Prefer inside captions when the mating stations are within this paper distance.
  private const float PairSearchReach = 56; // Maximum distance per leader for a shared callout across an open gap, in hundredths of an inch.
  private const float InkSearchStep = 1; // Fine-grid spacing in hundredths of an inch around the ends of narrow strips.
  private const float SharedMidpointReach = 18; // Maximum shift from the midpoint for a balanced callout between the parts, in hundredths of an inch.
  private const float ClosePairLeaderReach = 42; // Limit each leader of a nearby shared label to a short route.
  private const float CloseLeaderExitReach = 22; // Maximum leader run inside the caption's own part before crossing to its mate.
  private const float CloseLabelSearchStep = 3; // Finer paper-space grid for exterior captions and tight gaps.
  private const int CloseRouteTrials = 64; // Maximum clear caption locations per orientation for a shared short route.
  private const float StraightEdgeProbe = 8; // Check this far along both sides of the station before opening a gap, in hundredths of an inch.
  private const float StraightEdgeSlack = 0.6f; // Maximum deviation from the straight-edge probe, in hundredths of an inch.
  private const float FacingEdgeDot = -0.92f; // Minimum opposition between seam normals (approximately 23 degrees from antiparallel).
  private const float OpeningStationReach = 35; // Maximum misalignment along a seam eligible for opening, in hundredths of an inch.
  private const float OpeningOverlapSlack = 2; // Consider slight source-edge overlap; the proposed print layout must still pass collision checks.
  private const double MinimumSheetScaleRatio = 0.96; // Keep at least 96% of the original body-fit scale when reserving space for the seam gap.
  private const float InkEpsilon = 0.02f; // Numerical clearance used for paper-space edge comparisons, in hundredths of an inch.
  private const float CurveCorner = 8; // Maximum rounding radius for a leader's bends, in hundredths of an inch.
  private const int CurveCornerSamples = 5; // Number of straight strokes used to draw and validate each rounded bend.
  private const int LeaderSplineSamples = 20; // Paper-space segments used to draw and check a cubic leader.
  private const float LeaderSplineHandle = 20; // Maximum control-handle length for a spline leader, in hundredths of an inch.
  private const int MaxRouteTrials = 30; // Maximum unobstructed caption locations tried per routing pass and orientation.
  private const float RecoveryGridStep = 18; // Approximate spacing of whole-sheet fallback candidates, in hundredths of an inch.
  private const int RecoveryRouteTrials = 60; // Maximum clear caption locations tested for a hard-to-place fallback leader.
  private const float LeaderSeparation = 3; // Minimum preferred separation for parallel leader runs, in hundredths of an inch.
  private const float LeaderEdgeClearance = 6; // Minimum separation from edges that run nearly parallel to a leader, in hundredths of an inch.
  private const float LeaderEdgeRun = 7; // Ignore shorter grazing runs, in hundredths of an inch.
  private const float LeaderEdgeOverrun = 15; // Check this far beyond a straight edge so a leader does not look like its continuation.
  private const float LeaderParallelSin = 0.26f; // Sine of the largest angle counted as parallel (approximately 15 degrees).
  private static readonly Color BoundaryInk = Color.Black; // Solid black for bold part perimeters in preview and print.
  private static readonly Color PartInk = Color.FromArgb(38, 55, 71); // Dark navy RGB for detail lines, titles and part names.
  private static readonly Color NumberInk = Color.FromArgb(190, 21, 59); // Red RGB for notch identifiers, including wrapped and rotated labels.
  private static readonly Color LeaderInk = Color.FromArgb(0, 120, 189); // Blue RGB for leader lines and their endpoint dots.
  private const float TitleFrameFill = 0.94f; // Maximum fraction of a title frame available to its glyphs.
  private const int PreviewPadding = 18; // Screen pixels of clearance around the preview sheet.
  private const float PreviewFitZoom = 1; // Fit-to-window scale; zoom cannot shrink below the fitted sheet.
  private const float PreviewMaxZoom = 8; // Maximum magnification relative to the fitted sheet.
  private const double PreviewWheelZoomStep = 1.2; // Scale multiplier per standard wheel detent.
  private const int PreviewWheelDetent = 120; // Windows wheel delta units per detent.
  private const Forms.MouseButtons PreviewPanButton = Forms.MouseButtons.Middle; // Hold the wheel button to pan a zoomed sheet.
  private const int UnplacedCaptionStatusLimit = 4; // Maximum distinct unplaced identifiers listed in the status bar.
  private static readonly Size DefaultPreviewSize = new(900, 700); // First-open client size, in WinForms pixels at the default DPI.
  private static readonly Size MinimumPreviewSize = new(660, 420); // Minimum outer window size, in WinForms pixels at the default DPI.
  private static readonly Size PreviewProgressSize = new(128, 12); // Status-bar activity indicator size at the default DPI.
  private const string WindowBoundsKey = "windowBounds"; // Saved normal outer bounds: X,Y,width,height in screen pixels.
  private const string PrintLayoutName = "vPrint sheet"; // Name of the temporary page sent through Rhino's print engine.
  private const float PrintGlyphFlatness = 0.1f; // Maximum chord error for native page label outlines, in hundredths of an inch.
  private const float FillFallbackWeight = 0.35f; // Thin contour weight in hundredths of an inch when the print engine rejects a filled mark.
  private const double DefaultPrintDpi = 300; // Output resolution when the selected driver does not report a positive DPI.
  private const string NotchLabelName = "NotchLabel"; // Object name used by vNotches for visible text labels.
  private const string PartLabelName = "PartLabel"; // Object name used by vPart for its centered identifier.
  private static readonly System.Drawing.Point[] LabelOffsets = Enumerable.Range(-LabelSearchRadius, 2 * LabelSearchRadius + 1)
    .SelectMany(y => Enumerable.Range(-LabelSearchRadius, 2 * LabelSearchRadius + 1).Select(x => new System.Drawing.Point(x, y)))
    .Where(point => point.X * point.X + point.Y * point.Y <= LabelSearchRadius * LabelSearchRadius)
    .OrderBy(point => point.X * point.X + point.Y * point.Y).ToArray(); // Nearest offsets first around a matching notch station.

  public override string EnglishName => "vPrint";
  private static PartsPrintPreview? _activePreview;

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    if (_activePreview is {IsDisposed:false} existing)
    {
      if (existing.DocumentSerial == doc.RuntimeSerialNumber)
      {
        existing.BringForward();
        return Result.Success;
      }
      existing.Close();
      if (!existing.IsDisposed) return Result.Cancel;
    }
    PartsPrintPreview? preview = null;
    try
    {
      preview = new PartsPrintPreview(doc);
      _activePreview = preview;
      preview.FormClosed += (_, _) => { if (ReferenceEquals(_activePreview, preview)) _activePreview = null; };
      preview.Show();
      return Result.Success;
    }
    catch (Exception error)
    {
      _activePreview = null;
      preview?.Dispose();
      Log.Write(EnglishName, "Print preview failed: {0}", error);
      RhinoApp.WriteLine("vPrint: could not open the print preview. " + error.Message);
      return Result.Failure;
    }
  }

  private static Guid[] SelectedPrintObjects(RhinoDoc doc) => doc.Objects.GetSelectedObjects(false, false)
    .Where(obj => obj.Visible && !obj.IsDeleted && PlanarPartSelection.Supported(obj.Geometry) && !NestTableMetadata.IsDecoration(doc, obj))
    .Select(obj => obj.Id).Distinct().Order().ToArray();

  private static bool TryCaptureSelection(RhinoDoc doc, Guid[] ids, out PartDrawing[] captured, out string message)
  {
    captured = [];
    message = "";
    if (ids.Length == 0) return true;
    double tolerance = Math.Max(doc.ModelAbsoluteTolerance, RhinoMath.ZeroTolerance);
    var parts = PlanarPartSelection.Capture(doc, ids, tolerance, requirePlanarDetails:false);
    if (parts.Count == 0)
      parts = PlanarPartSelection.CaptureGroup(doc, ids, tolerance);
    if (parts.Count == 0)
    {
      message = "Select complete parts with closed planar outlines.";
      return false;
    }

    try
    {
      var reference = doc.Views.ActiveView?.ActiveViewport.ConstructionPlane() ?? Plane.WorldXY;
      if (!TryPrintFrame(parts, reference, doc.ModelAngleToleranceRadians, out var frame))
      {
        message = "Select parts with parallel outlines to keep their original orientation.";
        return false;
      }
      var candidates = parts.Select(part => (Part: part, Center: part.Outline.GetBoundingBox(frame).Center))
        .OrderByDescending(entry => entry.Center.Y).ThenBy(entry => entry.Center.X)
        .Select(entry => CaptureDrawing(doc, entry.Part, frame, tolerance, doc.ModelAngleToleranceRadians)).ToArray();
      if (candidates.Any(part => part.Ink.Length == 0 && part.Points.Length == 0))
      {
        message = "A selected part has no printable geometry.";
        return false;
      }
      int omitted = candidates.Sum(part => part.OmittedDetails);
      if (omitted > 0) RhinoApp.WriteLine($"vPrint: omitted {CountText.Format(omitted, "unsupported or unreadable detail")}.");
      captured = candidates;
      return true;
    }
    catch (Exception error)
    {
      Log.Write(nameof(vPrint), "Print geometry capture failed: {0}", error);
      message = "Could not prepare the print preview. " + error.Message;
      return false;
    }
    finally { foreach (var part in parts) part.Dispose(); }
  }

  private sealed record Figure(PointF[] Points, bool Closed);
  private sealed record Ink(Figure[] Figures, bool Fill, bool Bold = false, Color? DetailColor = null);
  private enum LabelSide { Left, Top, Right, Bottom }
  private sealed record Caption(string Text, string Match, PointF Anchor, LabelSide Side, bool Authored,
    Guid MatchSet = default, string? Source = null, PointF Tangent = default, Guid CopiedMember = default);
  private readonly record struct CaptionLink(Guid Set, Guid CopiedMember);
  private sealed record PartDrawing(Point2d Origin, double Width, double Height, PointF[] Outline, Ink[] Ink, PointF[] Points, Caption[] Labels, int OmittedDetails, bool Title = false);

  private static bool TryPrintFrame(IReadOnlyList<PlanarPartSelection.Part> parts, Plane reference, double angleTolerance, out Plane frame)
  {
    var first = parts[0].Plane;
    frame = first.ZAxis.IsParallelTo(Vector3d.ZAxis, angleTolerance) != 0 ? Plane.WorldXY
      : PlanarPartSelection.AlignedPlane(first, reference);
    if (!frame.IsValid) return false;
    var normal = frame.ZAxis;
    return parts.All(part => part.Plane.ZAxis.IsParallelTo(normal, angleTolerance) != 0);
  }

  private static PartDrawing CaptureDrawing(RhinoDoc doc, PlanarPartSelection.Part part, Plane frame, double tolerance, double angleTolerance)
  {
    var inks = new List<Ink>();
    var points = new List<PointF>();
    var labels = new Dictionary<string, Caption>(StringComparer.OrdinalIgnoreCase);
    var items = part.Items.ToDictionary(item => item.Id);
    var savedNotches = part.Items.Where(item => IsNotchStroke(item))
      .Select(item => (Item: item, SavedId: ReadId(item.Attributes, MatchingNotches.Prefix + "notch_id")))
      .Where(entry => entry.SavedId != Guid.Empty).ToLookup(entry => entry.SavedId, entry => entry.Item);
    int omitted = 0;
    bool isTitle = false;
    // Shift the origin for precision, but use the same axes for every part.
    var local = new Plane(part.Plane.Origin, frame.XAxis, frame.YAxis);
    var toPlane = Transform.PlaneToPlane(local, Plane.WorldXY);
    var bounds = part.Outline.GetBoundingBox(local);
    double sewReach = PerimeterSewReachInches * RhinoMath.UnitScale(UnitSystem.Inches, doc.ModelUnitSystem);
    PointF Map(Point3d point)
    {
      point = toPlane * point;
      return new((float)point.X, (float)-point.Y);
    }
    bool Append(Curve curve, List<Figure> figures)
    {
      if (!curve.TryGetPolyline(out var polyline))
      {
        using var approximation = curve.ToPolyline(tolerance, angleTolerance, 0, 0);
        if (approximation == null || !approximation.TryGetPolyline(out polyline)) return false;
      }
      if (polyline.Count < 2) return false;
      figures.Add(new(polyline.Select(Map).ToArray(), curve.IsClosed));
      return true;
    }

    foreach (var item in part.Items)
    {
      var attributes = item.Attributes;
      bool notchLabel = string.Equals(attributes.Name, NotchLabelName, StringComparison.OrdinalIgnoreCase) ||
        (item.Geometry is TextEntity or TextDot && MatchingNotches.HasMetadata(attributes));
      var actualLabel = notchLabel ? item.Geometry switch {TextEntity text => text.PlainText, TextDot dot => dot.Text, _ => ""} : null;
      string? storedLabel = attributes.GetUserString(MatchingNotches.Prefix + "label_value") ??
        attributes.GetUserString(MatchingNotches.Prefix + "label_text");
      var enabled = attributes.GetUserString(MatchingNotches.Prefix + "label_enabled");
      bool authored = !string.IsNullOrWhiteSpace(actualLabel);
      if (authored || (enabled == "1" || string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase)) && !string.IsNullOrWhiteSpace(storedLabel))
      {
        string prefix = attributes.GetUserString(MatchingNotches.Prefix + "label_prefix") ?? "";
        string value = SingleLine(authored ? actualLabel! : prefix + LabelSequences.FormatDisplayLabel(storedLabel!));
        var notch = notchLabel ? CaptionStroke(item) ?? item : item;
        string? components = notch.Attributes.GetUserString(MatchingNotches.Prefix + "component_set");
        string key = components ?? notch.Id.ToString();
        if (value.Length > 0 && (!labels.TryGetValue(key, out var earlier) || !earlier.Authored && authored))
        {
          if (TryCaptionStation(doc, notch, items, part.Outline, out var mark, out var tangent, out var edge))
          {
            var anchor = Map(mark);
            string match = string.IsNullOrWhiteSpace(storedLabel) ? value : SingleLine(prefix + LabelSequences.FormatDisplayLabel(storedLabel));
            var link = CaptionIdentity(notch.Id, ReadId(notch.Attributes, MatchingNotches.MatchSetKey),
              ReadId(notch.Attributes, MatchingNotches.MatchMemberKey), ReadId(notch.Attributes, MatchingNotches.Prefix + "notch_id"),
              IsNotchStroke(notch));
            labels[key] = new(value, match, anchor, ClosestEdge(anchor, bounds), authored, link.Set, edge,
              Subtract(Map(mark + tangent), anchor), link.CopiedMember);
          }
        }
      }
      if (notchLabel) continue;

      var figures = new List<Figure>();
      switch (item.Geometry)
      {
        case Curve curve:
          if (NestWorkflow.IsGrainMarker(doc, attributes)) break;
          bool notchStroke = IsNotchStroke(item);
          bool cutting = NestWorkflow.IsCuttingPartLayer(doc, attributes);
          bool titleFrame = doc.Objects.FindId(item.Id) is {} original && vTitle.IsTitleFrame(original);
          bool boundary = !notchStroke && !titleFrame && (cutting && curve.IsClosed || PlanarPartSelection.Coincident(curve, part.Outline, tolerance));
          var layerName = doc.Layers[attributes.LayerIndex]?.Name;
          bool sew = !notchStroke && !cutting && (vSeam.IsFinishedSeamSource(attributes) ||
            string.Equals(attributes.Name, SplitSewLineName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(layerName, SewLayerName, StringComparison.OrdinalIgnoreCase));
          if (sew && !boundary && FollowsPerimeter(curve, part.Outline, sewReach, tolerance)) break;
          bool plotDetail = !boundary && !titleFrame && string.Equals(layerName, PlotLayerName, StringComparison.OrdinalIgnoreCase);
          if (Append(curve, figures)) inks.Add(new(figures.ToArray(), false, boundary, plotDetail ? item.Color : null));
          else omitted++;
          break;
        case TextEntity text:
          text.ParentDimensionStyle = doc.DimStyles.FindId(text.DimensionStyleId) ?? doc.DimStyles.Current;
          text.DimensionScale = AnnotationTextTransform.ResolveDisplayDimensionScale(doc, text, doc.Views.ActiveView?.ActiveViewport);
          var outlines = text.Explode() ?? [];
          try
          {
            bool title = attributes.GetUserString(vTitle.TitleFlagKey) == vTitle.TitleFlagValue;
            isTitle |= title;
            if (title || string.Equals(attributes.Name, PartLabelName, StringComparison.OrdinalIgnoreCase))
              CenterTextInk(doc, part, text, outlines, title);
            foreach (var outline in outlines) Append(outline, figures);
            if (figures.Count > 0) inks.Add(new(figures.ToArray(), true)); else omitted++;
          }
          finally { foreach (var outline in outlines) outline.Dispose(); }
          break;
        case Rhino.Geometry.Point point:
          points.Add(Map(point.Location));
          break;
        default:
          omitted++;
          break;
      }
    }

    var drawnPoints = inks.SelectMany(ink => ink.Figures).SelectMany(figure => figure.Points).Concat(points).ToArray();
    float left = Math.Min((float)bounds.Min.X, drawnPoints.Select(p => p.X).DefaultIfEmpty((float)bounds.Min.X).Min());
    float top = Math.Min((float)-bounds.Max.Y, drawnPoints.Select(p => p.Y).DefaultIfEmpty((float)-bounds.Max.Y).Min());
    float right = Math.Max((float)bounds.Max.X, drawnPoints.Select(p => p.X).DefaultIfEmpty((float)bounds.Max.X).Max());
    float bottom = Math.Max((float)-bounds.Min.Y, drawnPoints.Select(p => p.Y).DefaultIfEmpty((float)-bounds.Min.Y).Max());
    PointF Local(PointF p) => new(p.X - left, p.Y - top);
    foreach (var ink in inks)
      foreach (var figure in ink.Figures)
        for (int i = 0; i < figure.Points.Length; i++) figure.Points[i] = Local(figure.Points[i]);
    frame.ClosestParameter(local.Origin, out double originX, out double originY);
    var perimeter = new List<Figure>();
    Append(part.Outline, perimeter);
    return new(new(originX + left, -originY + top), Math.Max(tolerance, right - left), Math.Max(tolerance, bottom - top),
      perimeter.SelectMany(figure => figure.Points).Select(Local).ToArray(), inks.ToArray(), points.Select(Local).ToArray(),
      labels.Values.Select(label => label with {Anchor = Local(label.Anchor)}).ToArray(), omitted, isTitle);

    PlanarPartSelection.Item? CaptionStroke(PlanarPartSelection.Item label)
    {
      var id = ReadId(label.Attributes, MatchingNotches.Prefix + "notch_id");
      if (items.TryGetValue(id, out var current) && IsNotchStroke(current)) return current;
      var set = ReadId(label.Attributes, MatchingNotches.MatchSetKey);
      var station = MatchingNotches.StationKey(label.Attributes);
      if (id == Guid.Empty || station == null) return null;
      // Old copies can retain their saved IDs in both the label and stroke. Require a unique local match.
      var matches = savedNotches[id].Where(stroke => ReadId(stroke.Attributes, MatchingNotches.MatchSetKey) == set &&
        MatchingNotches.StationKey(stroke.Attributes) == station).Take(2).ToArray();
      return matches.Length == 1 ? matches[0] : null;
    }
  }

  private static bool FollowsPerimeter(Curve sew, Curve cut, double reach, double tolerance)
  {
    if (!double.IsFinite(reach) || reach <= tolerance) return false;
    int offPerimeter = 0;
    for (int sample = 1; sample <= PerimeterSewSamples; sample++)
    {
      if (sew.NormalizedLengthParameter((double)sample / (PerimeterSewSamples + 1), out double t))
      {
        var point = sew.PointAt(t);
        if (cut.ClosestPoint(point, out double u) && point.DistanceTo(cut.PointAt(u)) <= reach &&
            Math.Abs(sew.TangentAt(t) * cut.TangentAt(u)) >= PerimeterSewTangentCosine) continue;
      }
      if (++offPerimeter > 1) return false;
    }
    return true;
  }

  private static bool IsNotchStroke(PlanarPartSelection.Item item) => item.Geometry is Curve &&
    (item.Attributes.GetUserString(MatchingNotches.Prefix + "object_role") == "notch" || MatchingNotches.HasMetadata(item.Attributes));

  private static Guid ReadId(ObjectAttributes attributes, string key) =>
    Guid.TryParse(attributes.GetUserString(key), out var result) ? result : Guid.Empty;

  private static CaptionLink CaptionIdentity(Guid actual, Guid set, Guid member, Guid notch, bool physical)
  {
    if (set == Guid.Empty || member == actual) return new(set, Guid.Empty);
    if (physical && member != Guid.Empty && member == notch) return new(set, member);
    return new(actual, Guid.Empty);
  }

  private static bool TryCaptionStation(RhinoDoc doc, PlanarPartSelection.Item notch,
    IReadOnlyDictionary<Guid, PlanarPartSelection.Item> items, Curve outline, out Point3d mark, out Vector3d tangent,
    out string? edge)
  {
    var attributes = notch.Attributes;
    mark = Point3d.Unset;
    tangent = Vector3d.Zero;
    edge = null;
    var references = MatchingNotches.ReferenceIds(attributes);
    if (references.Length > 0 && references.All(id => items.TryGetValue(id, out var source) && source.Geometry is Curve) &&
        MatchingNotches.TryResolve(doc, attributes, out var current, out double station))
    {
      using var source = current!;
      if (source.LengthParameter(station, out double t))
      {
        mark = source.PointAt(t);
        tangent = source.TangentAt(t);
        if (!source.IsClosed) edge = MatchingNotches.ReferencePathKey(attributes);
      }
    }

    if (notch.Geometry is Curve geometry)
    {
      // Prefer the current, visible notch mouth to a legacy world-space snapshot or label insertion point.
      var start = geometry.PointAtStart; var end = geometry.PointAtEnd;
      string type = MatchingNotches.ProfileType(MatchingNotches.CanonicalType(attributes.GetUserString(MatchingNotches.Prefix + "notch_type")));
      double OutlineDistance(Point3d point) =>
        outline.ClosestPoint(point, out double parameter) ? outline.PointAt(parameter).DistanceTo(point) : double.PositiveInfinity;
      mark = type is "V" or "U" ? (start + end) * 0.5 :
        mark.IsValid ? (mark.DistanceTo(end) < mark.DistanceTo(start) ? end : start) :
        OutlineDistance(end) < OutlineDistance(start) ? end : start;
    }
    return mark.IsValid;
  }

  private static LabelSide ClosestEdge(PointF point, BoundingBox bounds)
  {
    double l = Math.Abs(point.X - bounds.Min.X), r = Math.Abs(point.X - bounds.Max.X);
    double t = Math.Abs(point.Y + bounds.Max.Y), b = Math.Abs(point.Y + bounds.Min.Y);
    return Math.Min(l, r) <= Math.Min(t, b) ? l <= r ? LabelSide.Left : LabelSide.Right
      : t <= b ? LabelSide.Top : LabelSide.Bottom;
  }

  private static void CenterTextInk(RhinoDoc doc, PlanarPartSelection.Part part, TextEntity text, Curve[] curves, bool title)
  {
    var plane = text.Plane;
    if (!plane.IsValid) return;
    var ink = BoundingBox.Empty;
    foreach (var curve in curves) ink.Union(curve.GetBoundingBox(plane));
    if (!ink.IsValid || ink.Diagonal.X <= RhinoMath.ZeroTolerance || ink.Diagonal.Y <= RhinoMath.ZeroTolerance) return;
    var frame = !title ? BoundingBox.Empty : part.Items.Where(item => item.Geometry is Curve {IsClosed:true} && doc.Objects.FindId(item.Id) is {} obj && vTitle.IsTitleFrame(obj))
      .Select(item => item.Geometry.GetBoundingBox(plane))
      .Where(box => box.IsValid && box.Min.X <= 0 && box.Max.X >= 0 && box.Min.Y <= 0 && box.Max.Y >= 0)
      .OrderBy(box => box.Diagonal.X * box.Diagonal.Y).FirstOrDefault(BoundingBox.Empty);
    var center = plane.PointAt(ink.Center.X, ink.Center.Y);
    var target = frame.IsValid ? plane.PointAt(frame.Center.X, frame.Center.Y) : plane.Origin;
    double scale = frame.IsValid ? Math.Min(1, TitleFrameFill * Math.Min(frame.Diagonal.X / ink.Diagonal.X, frame.Diagonal.Y / ink.Diagonal.Y)) : 1;
    var fit = Transform.Translation(target - center) * Transform.Scale(center, scale);
    foreach (var curve in curves) curve.Transform(fit);
  }

  private static string SingleLine(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

  private enum PageOrientation { Auto, Portrait, Landscape }
  private readonly record struct Paper(float Width, float Height, RectangleF Area);
  private sealed record LayoutInput(PartDrawing[] Parts, double ModelTolerance, float GapX, float GapY, bool Sideways, float SeamGap);
  private sealed record SeamLabel(int First, int Second, Caption A, Caption B);
  private sealed record LabelPlacement(string Text, RectangleF Box, PointF[][] Leaders, bool Sideways = false, bool Compact = false,
    string? Stacked = null, bool DashedLeaders = false, SeamLabel? Match = null, PointF? InkOrigin = null);
  private sealed record Sheet(double Scale, float LabelPoints, RectangleF[] Parts, LabelPlacement[] Labels, int MissingLabels,
    string[]? MissingCaptionNames = null);
  private sealed record PrintOutline(RectangleF Bounds, PointF[] Points, bool[] Corners);
  private readonly record struct SeamStation(PointF Tip, PointF Normal, bool Straight, bool AllowsInline = false);

  private static SeamLabel[] ChooseLabels(PartDrawing[] parts, double coincidentTolerance = 0)
  {
    var stations = new List<(int Part, Caption Mark)>();
    var marks = new List<(int Station, int Part, Caption Mark)>();
    for (int part = 0; part < parts.Length; part++)
    {
      var byText = new Dictionary<string, List<int>>(StringComparer.Ordinal);
      foreach (var mark in parts[part].Labels)
      {
        if (!byText.TryGetValue(mark.Text, out var candidates)) byText.Add(mark.Text, candidates = []);
        int candidate = candidates.FindIndex(index => Distance(stations[index].Mark.Anchor, mark.Anchor) <= coincidentTolerance);
        int station = candidate < 0 ? stations.Count : candidates[candidate];
        if (candidate < 0)
        {
          candidates.Add(station);
          stations.Add((part, mark));
        }
        marks.Add((station, part, mark));
      }
    }

    // A stale copy can recover a complete pair, but never join an original or another copy of the same member.
    var pairs = new Dictionary<(int First, int Second), SeamLabel>();
    var linked = marks.Where(entry => entry.Mark.MatchSet != Guid.Empty).Select(entry => entry.Station).ToHashSet();
    foreach (var group in marks.Where(entry => entry.Mark.MatchSet != Guid.Empty || !linked.Contains(entry.Station))
      .GroupBy(entry => entry.Mark.MatchSet == Guid.Empty ? "label:" + entry.Mark.Match :
        (entry.Mark.CopiedMember == Guid.Empty ? "set:" : "copy:") + entry.Mark.MatchSet,
        StringComparer.OrdinalIgnoreCase))
    {
      var pair = group.DistinctBy(entry => (entry.Station, entry.Mark.CopiedMember)).Take(3).ToArray();
      if (pair.Length == 2 && pair[0].Part != pair[1].Part && pair[0].Mark.Text == pair[1].Mark.Text &&
          (pair[0].Mark.CopiedMember == Guid.Empty || pair[0].Mark.CopiedMember != pair[1].Mark.CopiedMember))
      {
        var first = pair[0]; var second = pair[1];
        if (first.Station > second.Station) (first, second) = (second, first);
        pairs.TryAdd((first.Station, second.Station), new(first.Part, second.Part, first.Mark, second.Mark));
      }
    }

    // Conflicting links to one physical notch are ambiguous, not two callouts for that notch.
    var mates = new int[stations.Count];
    foreach (var (first, second) in pairs.Keys) { mates[first]++; mates[second]++; }
    var paired = new bool[stations.Count];
    var resolved = new List<SeamLabel>();
    foreach (var ((first, second), label) in pairs)
    {
      if (mates[first] != 1 || mates[second] != 1) continue;
      paired[first] = paired[second] = true;
      resolved.Add(label);
    }
    return resolved.DistinctBy(label => (label.First, label.A.Source, label.A.Side, label.Second, label.B.Source, label.B.Side, label.A.Text))
      .Concat(stations.Where((_, index) => !paired[index]).Select(station => new SeamLabel(station.Part, station.Part, station.Mark, station.Mark)))
      .ToArray();
  }

  private static Font LabelFont(float points) => new(FontFamily.GenericSansSerif, points * PaperUnitsPerInch / FontPointsPerInch, FontStyle.Bold, GraphicsUnit.Pixel);

  private static StringFormat PrintLabelFormat(StringAlignment alignment = StringAlignment.Near)
  {
    // GDI+ shares the native GenericTypographic format between callers, even across threads.
    var format = (StringFormat)StringFormat.GenericTypographic.Clone();
    format.Alignment = alignment;
    return format;
  }

  private static (double Left, double Top, double Width, double Height) DrawingExtents(PartDrawing[] parts)
  {
    double left = double.PositiveInfinity, top = double.PositiveInfinity;
    double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
    foreach (var part in parts)
    {
      left = Math.Min(left, part.Origin.X);
      top = Math.Min(top, part.Origin.Y);
      right = Math.Max(right, part.Origin.X + part.Width);
      bottom = Math.Max(bottom, part.Origin.Y + part.Height);
    }
    return (left, top, right - left, bottom - top);
  }

  private static Paper ChoosePaper(PageOrientation orientation, Paper portrait, Paper landscape, PartDrawing[] parts)
  {
    if (orientation == PageOrientation.Portrait) return portrait;
    if (orientation == PageOrientation.Landscape) return landscape;
    if (parts.Length == 0) return default;

    var (_, _, width, height) = DrawingExtents(parts);
    double Scale(Paper paper) => Math.Min((paper.Area.Width - 2 * PaperContentInset) / width,
      (paper.Area.Height - 2 * PaperContentInset) / height);
    return Scale(landscape) > Scale(portrait) ? landscape : portrait;
  }

  private static Sheet? FitSheet(Graphics measure, PartDrawing[] parts, RectangleF area, float gapX, float gapY, bool sideways, float seamGap,
    double modelTolerance = 0, CancellationToken cancellation = default)
  {
    area.Inflate(-PaperContentInset, -PaperContentInset);
    if (parts.Length == 0 || area.Width <= 0 || area.Height <= 0 || cancellation.IsCancellationRequested) return null;
    var (left, top, modelWidth, modelHeight) = DrawingExtents(parts);
    bool hasCaptions = parts.Any(part => part.Labels.Length != 0);
    double Scale(float reserve) => Math.Min((area.Width - reserve) / modelWidth, (area.Height - reserve) / modelHeight);
    double scale = hasCaptions ? Math.Max(Scale(Math.Max(LabelGutter, seamGap)), Scale(0) * MinimumSheetScaleRatio) : Scale(0);
    if (!double.IsFinite(scale) || scale <= 0) return null;
    RectangleF[] Bodies()
    {
      float x = area.Left + (float)(area.Width - modelWidth * scale) / 2;
      float y = area.Top + (float)(area.Height - modelHeight * scale) / 2;
      return parts.Select(part => new RectangleF(x + (float)((part.Origin.X - left) * scale), y + (float)((part.Origin.Y - top) * scale),
        (float)(part.Width * scale), (float)(part.Height * scale))).ToArray();
    }

    // Collapse fragments at the same printed station on one part before counting possible mates.
    var labels = ChooseLabels(parts, Math.Max(modelTolerance, PrintedNotchTolerance / scale));
    var bodies = Bodies();
    if (seamGap > 0) OpenStraightSeams(parts, bodies, labels, area, scale, seamGap);
    labels = MergePrintedStations(labels, bodies, scale);
    var outlines = parts.Select((part, i) => MakeOutline(part, bodies[i], scale)).ToArray();
    using var compactFont = LabelFont(MinimumLabelPoints);
    using var format = PrintLabelFormat();
    var compactSizes = MeasureLabels(compactFont);
    var inkBounds = new Dictionary<string, RectangleF>(StringComparer.Ordinal);
    RectangleF CompactInkBounds(string text)
    {
      if (inkBounds.TryGetValue(text, out var bounds)) return bounds;
      using var glyphs = new GraphicsPath();
      glyphs.AddString(text, compactFont.FontFamily, (int)compactFont.Style, compactFont.Size, PointF.Empty, format);
      return inkBounds[text] = glyphs.PointCount == 0 ? RectangleF.Empty : glyphs.GetBounds();
    }
    Dictionary<SeamLabel, SizeF> MeasureLabels(Font font)
    {
      float height = (float)Math.Ceiling(font.GetHeight(measure));
      return labels.ToDictionary(label => label, label => new SizeF(
        measure.MeasureString(label.A.Text, font, int.MaxValue, format).Width + LabelInset, height));
    }
    Sheet? best = null;
    for (float fontPoints = PreferredLabelPoints; fontPoints >= MinimumLabelPoints; fontPoints--)
    {
      if (cancellation.IsCancellationRequested) return null;
      var placed = Place(fontPoints, labels, allowSideways:true, recover:false, out int missing);
      var sheet = new Sheet(scale, fontPoints, bodies, placed, missing);
      int leaders = placed.Sum(label => label.Leaders.Length);
      if (missing == 0 && placed.Length == labels.Length && leaders == 0) { best = sheet; break; }
      // With equal coverage, keep a shared caption ahead of two separate leaderless copies.
      if (best == null || missing < best.MissingLabels ||
          missing == best.MissingLabels && (placed.Length < best.Labels.Length ||
          placed.Length == best.Labels.Length && leaders < best.Labels.Sum(label => label.Leaders.Length)))
        best = sheet;
    }
    if (best == null || cancellation.IsCancellationRequested) return null;
    if (sideways)
    {
      if (best.MissingLabels == 0) return best;
      var recovered = Place(best.LabelPoints, labels, allowSideways:true, recover:true, out int remaining);
      return WithMissingNames(best with {Labels = recovered, MissingLabels = remaining});
    }

    // Keep the same sheet and already-horizontal matches unless a nearby unplaced label needs room.
    var ordered = best.Labels.GroupBy(label => label.Match!).ToArray();
    var unchanged = ordered.Where(group => group.All(label => !label.Sideways)).Select(group => group.Key).ToHashSet();
    var refit = labels.Where(label => !unchanged.Contains(label)).ToArray();
    if (refit.Length == 0) return WithMissingNames(best);
    var sharedRoutes = ordered.Where(group => group.Any(label => label.Leaders.Length > 1)).Select(group => group.Key).ToHashSet();
    var kept = best.Labels.Where(label => unchanged.Contains(label.Match!)).ToArray();
    var horizontal = Place(best.LabelPoints, refit, allowSideways:false, recover:true, out int unplaced, kept, sharedRoutes);
    return WithMissingNames(best with {Labels = horizontal, MissingLabels = unplaced});

    Sheet WithMissingNames(Sheet sheet)
    {
      if (sheet.MissingLabels == 0) return sheet;
      var placed = sheet.Labels.Select(label => label.Match).ToHashSet();
      var names = labels.Where(label => !placed.Contains(label)).Select(label => label.A.Text).Distinct()
        .Take(UnplacedCaptionStatusLimit + 1).ToArray();
      return sheet with {MissingCaptionNames = names};
    }

    LabelPlacement[] Place(float fontPoints, SeamLabel[] target, bool allowSideways, bool recover, out int missing,
      LabelPlacement[]? kept = null, IReadOnlySet<SeamLabel>? sharedRoutes = null)
    {
      using var font = LabelFont(fontPoints);
      bool canCompact = allowSideways && fontPoints > MinimumLabelPoints;
      var sizes = fontPoints == MinimumLabelPoints ? compactSizes : MeasureLabels(font);
      return PlaceSeamLabels(parts, bodies, outlines, target, sizes, area, scale, gapX, gapY, allowSideways, out missing, CompactInkBounds,
        canCompact ? compactSizes : null, allowSideways ? null : MeasureStackedLabels(measure, font, target), recover, cancellation, kept, sharedRoutes);
    }
  }

  private static SeamLabel[] MergePrintedStations(SeamLabel[] labels, RectangleF[] bodies, double scale)
  {
    if (labels.Length < 2) return labels;
    var stations = new List<(int Owner, Caption Mark, PointF Tip)>();
    var byText = new Dictionary<string, List<int>>(StringComparer.Ordinal);
    var entries = labels.Select(label =>
    {
      int a = Station(label.First, label.A);
      int b = label.First == label.Second ? a : Station(label.Second, label.B);
      return (Label: label, A: a, B: b);
    }).ToArray();

    var claimed = new bool[stations.Count];
    var kept = new HashSet<SeamLabel>();
    // Keep two-ended callouts first; if another pair shares one of those points, its other end still prints.
    foreach (var (label, a, b) in entries.Where(entry => entry.Label.First != entry.Label.Second).OrderBy(entry => entry.A == entry.B))
    {
      if (claimed[a] || claimed[b]) continue;
      kept.Add(label);
      claimed[a] = claimed[b] = true;
    }
    foreach (var (label, a, _) in entries.Where(entry => entry.Label.First == entry.Label.Second))
    {
      if (claimed[a]) continue;
      kept.Add(label);
      claimed[a] = true;
    }
    if (kept.Count == labels.Length) return labels;
    return labels.Where(kept.Contains).Concat(stations.Where((_, index) => !claimed[index])
      .Select(station => new SeamLabel(station.Owner, station.Owner, station.Mark, station.Mark))).ToArray();

    int Station(int owner, Caption mark)
    {
      var tip = Project(bodies[owner], scale, mark.Anchor);
      if (!byText.TryGetValue(mark.Text, out var candidates)) byText.Add(mark.Text, candidates = []);
      foreach (int candidate in candidates)
        if (Distance(tip, stations[candidate].Tip) <= PrintedNotchTolerance) return candidate;
      int id = stations.Count;
      candidates.Add(id);
      stations.Add((owner, mark, tip));
      return id;
    }
  }

  private static Dictionary<SeamLabel, (string Text, SizeF Size)> MeasureStackedLabels(Graphics measure, Font font, SeamLabel[] labels)
  {
    var stacked = new Dictionary<SeamLabel, (string, SizeF)>();
    float lineHeight = (float)Math.Ceiling(font.GetHeight(measure));
    using var format = PrintLabelFormat();
    float Width(string text) => measure.MeasureString(text, font, int.MaxValue, format).Width + LabelInset;
    foreach (var label in labels)
    {
      string text = label.A.Text;
      float bestWidth = Width(text);
      for (int i = 1; i < text.Length - 1; i++)
      {
        if (!char.IsWhiteSpace(text[i]) || char.IsWhiteSpace(text[i - 1])) continue;
        string first = text[..i], second = text[(i + 1)..].TrimStart();
        if (second.Length == 0) continue;
        float width = Math.Max(Width(first), Width(second));
        if (width >= bestWidth) continue;
        stacked[label] = (first + "\n" + second, new(width, 2 * lineHeight));
        bestWidth = width;
      }
    }
    return stacked;
  }

  private static void OpenStraightSeams(PartDrawing[] parts, RectangleF[] bodies, SeamLabel[] labels, RectangleF area, double scale, float gap)
  {
    var original = (RectangleF[])bodies.Clone();
    var outlines = parts.Select((part, i) => MakeOutline(part, bodies[i], scale)).ToArray();
    foreach (var label in labels.DistinctBy(label => (label.First, label.Second, label.A.Side, label.B.Side)))
    {
      int i = label.First, j = label.Second;
      if (i == j || parts[i].Title || parts[j].Title) continue;
      var a = CaptionStation(label.A, bodies[i], outlines[i], scale, probe:true);
      var b = CaptionStation(label.B, bodies[j], outlines[j], scale, probe:true);
      if (!a.AllowsInline || !b.AllowsInline || !a.Straight || !b.Straight || Dot(a.Normal, b.Normal) > FacingEdgeDot) continue;
      var delta = Subtract(b.Tip, a.Tip);
      float clearance = Dot(delta, a.Normal);
      if (clearance < -OpeningOverlapSlack || clearance >= gap - InkEpsilon || Math.Abs(Cross(a.Normal, delta)) > OpeningStationReach) continue;
      var push = Multiply(a.Normal, gap - clearance);
      foreach (float firstShare in new[] { 0.5f, 1f, 0f })
      {
        var firstBox = bodies[i]; var secondBox = bodies[j];
        var firstShift = Multiply(push, -firstShare); var secondShift = Multiply(push, 1 - firstShare);
        firstBox.Offset(firstShift); secondBox.Offset(secondShift);
        if (!area.Contains(firstBox) || !area.Contains(secondBox) ||
            Distance(firstBox.Location, original[i].Location) > gap + InkEpsilon ||
            Distance(secondBox.Location, original[j].Location) > gap + InkEpsilon) continue;
        var firstShape = MakeOutline(parts[i], firstBox, scale);
        var secondShape = MakeOutline(parts[j], secondBox, scale);
        if (PartsOverlap(firstShape, secondShape)) continue;
        bool blocked = false;
        for (int k = 0; k < bodies.Length && !blocked; k++)
          if (k != i && k != j)
            blocked = firstShare > 0 && PartsOverlap(firstShape, outlines[k]) ||
              firstShare < 1 && PartsOverlap(secondShape, outlines[k]);
        if (blocked) continue;
        bodies[i] = firstBox; bodies[j] = secondBox;
        outlines[i] = firstShape; outlines[j] = secondShape;
        break;
      }
    }
  }

  private static LabelPlacement[] PlaceSeamLabels(PartDrawing[] parts, RectangleF[] bodies, PrintOutline[] outlines, SeamLabel[] labels,
    Dictionary<SeamLabel, SizeF> sizes, RectangleF area, double scale, float gapX, float gapY, bool sideways, out int missing, Func<string, RectangleF> compactInkBounds,
    Dictionary<SeamLabel, SizeF>? compactSizes = null, Dictionary<SeamLabel, (string Text, SizeF Size)>? stackedSizes = null,
    bool recoverMissing = false, CancellationToken cancellation = default, LabelPlacement[]? kept = null,
    IReadOnlySet<SeamLabel>? sharedRoutes = null)
  {
    var positions = new List<LabelPlacement>(kept ?? []);
    var pending = labels.Select(label => (Label: label,
      A: CaptionStation(label.A, bodies[label.First], outlines[label.First], scale),
      B: CaptionStation(label.B, bodies[label.Second], outlines[label.Second], scale)))
      .OrderBy(entry => Math.Min(NarrowSide(entry.Label.First), NarrowSide(entry.Label.Second))).ToList();
    float NarrowSide(int owner) => Math.Min(bodies[owner].Width, bodies[owner].Height);
    var cornerAnchors = CornerLabelAnchors(outlines, pending.SelectMany(entry => entry.Label.First == entry.Label.Second
      ? new[] { (entry.Label.First, entry.A) } : new[] { (entry.Label.First, entry.A), (entry.Label.Second, entry.B) }));
    foreach (var entry in pending.ToArray())
    {
      var (label, a, b) = entry;
      if (label.First != label.Second && TryShared(label, a, b, rotate:false)) pending.Remove(entry);
    }
    // Reserve the gap for longer directly connected pairs before nearby corner labels can occupy it.
    foreach (var entry in pending.OrderByDescending(e => e.Label.First != e.Label.Second &&
      Distance(e.A.Tip, e.B.Tip) > CloseNotchSpan).ToArray())
    {
      if (cancellation.IsCancellationRequested) break;
      var (label, a, b) = entry;
      if (TryShortPair(label, a, b) || sharedRoutes?.Contains(label) == true &&
          (TryRouted(label, a, b, avoidCrowding:false, close:true) || TryRouted(label, a, b, avoidCrowding:false)))
        pending.Remove(entry);
    }
    foreach (var entry in pending.ToArray())
    {
      var (label, a, b) = entry;
      if (TryInlinePair(label, a, b, horizontalOnly:true)) pending.Remove(entry);
    }
    if (sideways)
      foreach (var entry in pending.ToArray())
      {
        var (label, a, b) = entry;
        if (label.First != label.Second && Distance(a.Tip, b.Tip) <= CloseNotchSpan && TryShared(label, a, b, rotate:true))
          pending.Remove(entry);
      }
    foreach (var entry in pending.ToArray())
    {
      var (label, a, b) = entry;
      if (TryInlinePair(label, a, b)) pending.Remove(entry);
    }
    foreach (var entry in pending.ToArray())
    {
      var (label, a, b) = entry;
      float span = Distance(a.Tip, b.Tip);
      if (label.First != label.Second && span > InkEpsilon && span <= TightNotchSpan &&
          (TryRouted(label, a, b, avoidCrowding:true, close:true, host:label.First) ||
           TryRouted(label, a, b, avoidCrowding:true, close:true, host:label.Second) ||
           TryRouted(label, a, b, avoidCrowding:false, close:true, host:label.First) ||
           TryRouted(label, a, b, avoidCrowding:false, close:true, host:label.Second))) pending.Remove(entry);
    }
    foreach (bool avoidCrowding in new[] { true, false })
      foreach (var entry in pending.ToArray())
      {
        var (label, a, b) = entry;
        if (label.First != label.Second && Distance(a.Tip, b.Tip) <= CloseNotchSpan &&
            TryRouted(label, a, b, avoidCrowding, close:true)) pending.Remove(entry);
      }
    foreach (var entry in pending.ToArray())
    {
      var (label, a, b) = entry;
      if (label.First != label.Second && (TryShared(label, a, b, rotate:false) || sideways && TryShared(label, a, b, rotate:true)))
        pending.Remove(entry);
    }
    foreach (bool avoidCrowding in new[] { true, false })
      foreach (var entry in pending.ToArray())
      {
        var (label, a, b) = entry;
        if (TryLocalPair(label, a, b, ShortLeaderReach, avoidCrowding) || TryRouted(label, a, b, avoidCrowding))
          pending.Remove(entry);
      }
    foreach (var entry in pending.ToArray())
      {
        var (label, a, b) = entry;
        if (TryLocalPair(label, a, b, LabelSearchRadius * LabelSearchStep, avoidCrowding:false))
          pending.Remove(entry);
      }
    if (recoverMissing)
    {
      int reflowAttempts = ReflowAttemptLimit;
      foreach (var entry in pending.ToArray())
      {
        if (cancellation.IsCancellationRequested) break;
        var (label, a, b) = entry;
        if (TryInlinePair(label, a, b, allowEdgeSlide:true) || TryReflow(label, a, b, ref reflowAttempts)) pending.Remove(entry);
      }
      foreach (var entry in pending.ToArray())
      {
        if (cancellation.IsCancellationRequested) break;
        var (label, a, b) = entry;
        bool same = IsSingleStation(label, a, b);
        LabelPlacement? First() => Inline(label, label.First, a, preferInside:true) ?? RecoverCallout(label, a, label.First);
        LabelPlacement? Second() => Inline(label, label.Second, b, preferInside:true) ?? RecoverCallout(label, b, label.Second);
        if (TryPair(First, Second, same) || label.First != label.Second && TryPair(Second, First, same)) pending.Remove(entry);
      }
    }
    missing = pending.Count;
    return positions.ToArray();

    bool TryReflow(SeamLabel label, SeamStation a, SeamStation b, ref int attempts)
    {
      if (attempts <= 0 || positions.Count == 0) return false;
      float DistanceToBox(PointF tip, RectangleF box) =>
        Distance(tip, new PointF(Math.Clamp(tip.X, box.Left, box.Right), Math.Clamp(tip.Y, box.Top, box.Bottom)));
      var neighbors = positions.Where(placed => placed.Match != null && placed.Match != label)
        .Select(placed => (Match: placed.Match!, Distance: Math.Min(DistanceToBox(a.Tip, placed.Box), DistanceToBox(b.Tip, placed.Box))))
        .Where(entry => entry.Distance <= ShortLeaderReach).OrderBy(entry => entry.Distance)
        .DistinctBy(entry => entry.Match).Take(ReflowNeighborLimit).ToArray();
      if (neighbors.Length == 0) return false;

      var original = positions.ToArray();
      foreach (var (neighbor, _) in neighbors)
      {
        if (attempts <= 0 || cancellation.IsCancellationRequested) break;
        attempts--;
        var first = CaptionStation(neighbor.A, bodies[neighbor.First], outlines[neighbor.First], scale);
        var second = CaptionStation(neighbor.B, bodies[neighbor.Second], outlines[neighbor.Second], scale);
        positions.RemoveAll(placed => placed.Match == neighbor);
        if (TryNearby(label, a, b) && TryNearby(neighbor, first, second)) return true;
        positions.Clear();
        positions.AddRange(original);
      }
      return false;

      bool TryNearby(SeamLabel match, SeamStation first, SeamStation second) =>
        match.First != match.Second && (TryShared(match, first, second, rotate:false) || TryShortPair(match, first, second) ||
          sideways && TryShared(match, first, second, rotate:true)) ||
        TryInlinePair(match, first, second, allowEdgeSlide:true) || TryLocalPair(match, first, second, ShortLeaderReach, avoidCrowding:true);
    }

    IEnumerable<(PointF Center, RectangleF Box, bool Rotated)> Candidates(SeamLabel label, PointF anchor, float reach,
      bool usePaperEdge = false, float step = LabelSearchStep, bool? rotatedOnly = null, SizeF? compactSize = null,
      float paperInset = LabelInset)
    {
      var size = compactSize ?? sizes[label];
      for (int orientation = 0; orientation < (sideways ? 2 : 1); orientation++)
      {
        if (rotatedOnly.HasValue && rotatedOnly.Value != (orientation != 0)) continue;
        float width = orientation == 0 ? size.Width : size.Height, height = orientation == 0 ? size.Height : size.Width;
        var seen = usePaperEdge ? new HashSet<PointF>() : null;
        foreach (var offset in LabelOffsets)
        {
          if ((offset.X * offset.X + offset.Y * offset.Y) * (step * step) > reach * reach) break;
          var center = new PointF(anchor.X + offset.X * step, anchor.Y + offset.Y * step);
          if (usePaperEdge)
          {
            float insetX = width / 2 + paperInset + InkEpsilon, insetY = height / 2 + paperInset + InkEpsilon;
            if (2 * insetX >= area.Width || 2 * insetY >= area.Height) continue;
            center = new(Math.Clamp(center.X, area.Left + insetX, area.Right - insetX),
              Math.Clamp(center.Y, area.Top + insetY, area.Bottom - insetY));
            if (!seen!.Add(center) || Distance(center, anchor) > reach) continue;
          }
          yield return (center, new(center.X - width / 2, center.Y - height / 2, width, height), orientation != 0);
        }
      }
    }

    bool Clear(RectangleF rect, PointF center, int inside = -1, float bodyInset = LabelInset, float? pageInset = null)
    {
      var padded = RectangleF.Inflate(rect, bodyInset, bodyInset);
      var paperBox = pageInset is {} inset ? RectangleF.Inflate(rect, inset, inset) : padded;
      if (!area.Contains(paperBox) || inside >= 0 && !ContainsPoint(outlines[inside], center)) return false;
      var labelGap = RectangleF.Inflate(rect, gapX, gapY);
      var noLeader = RectangleF.Inflate(rect, LeaderTextClearance, LeaderTextClearance);
      if (positions.Any(placed => labelGap.IntersectsWith(placed.Box) || placed.Leaders.Any(route => PathHitsBox(route, noLeader))))
        return false;
      for (int i = 0; i < bodies.Length; i++)
      {
        if (!padded.IntersectsWith(bodies[i])) continue;
        var box = new RectangleF((float)((padded.Left - bodies[i].Left) / scale), (float)((padded.Top - bodies[i].Top) / scale),
          (float)(padded.Width / scale), (float)(padded.Height / scale));
        if (i != inside && ContainsPoint(outlines[i], center) ||
            OutlineHitsBox(outlines[i], padded) || TouchesInk(parts[i], box)) return false;
      }
      return true;
    }

    bool TryShared(SeamLabel label, SeamStation a, SeamStation b, bool rotate)
    {
      if (!a.AllowsInline || !b.AllowsInline || Distance(a.Tip, b.Tip) > 2 * LocalLabelReach ||
          Dot(a.Normal, b.Normal) > SharedFacingDot) return false;
      if (Place(null)) return true;
      return !rotate && compactSizes != null && Place(compactSizes[label]);

      bool Place(SizeF? small)
      {
        foreach (var (center, box, rotated) in Candidates(label, Between(a.Tip, b.Tip, 0.5f), LocalLabelReach,
          usePaperEdge:true, step:CloseLabelSearchStep, rotatedOnly:rotate, compactSize:small))
        {
          if (Distance(center, a.Tip) > LocalLabelReach || Distance(center, b.Tip) > LocalLabelReach ||
              Dot(Subtract(center, a.Tip), a.Normal) < 0 || Dot(Subtract(center, b.Tip), b.Normal) < 0 ||
              !ReadsAtNotch(box, a, SharedLabelSlide, SharedGapClearance) || !ReadsAtNotch(box, b, SharedLabelSlide, SharedGapClearance) ||
              !Clear(box, center, bodyInset:SharedLabelInset)) continue;
          var nearestA = SnapToEdge(outlines[label.First], center);
          var nearestB = SnapToEdge(outlines[label.Second], center);
          if (Dot(nearestA.Normal, a.Normal) < -SharedFacingDot || Dot(nearestB.Normal, b.Normal) < -SharedFacingDot ||
              Distance(nearestA.Tip, a.Tip) > SharedLabelSlide + EdgeMouthReach || Distance(nearestB.Tip, b.Tip) > SharedLabelSlide + EdgeMouthReach) continue;
          positions.Add(new(label.A.Text, box, [], rotated, small.HasValue, Match:label));
          return true;
        }
        return false;
      }
    }

    LabelPlacement? InsideLabel(SeamLabel label, int owner, SeamStation station, bool rotate, SizeF? small)
    {
      if (!station.AllowsInline) return null;
      var anchors = cornerAnchors.TryGetValue((owner, station), out var preferred) ? new[] { preferred, station.Tip } : [station.Tip];
      foreach (var anchor in anchors)
      foreach (var (center, box, rotated) in Candidates(label, anchor, LocalLabelReach, rotatedOnly:rotate, compactSize:small))
      {
        if (Dot(Subtract(center, anchor), station.Normal) >= 0 ||
            !ReadsAtNotch(box, station with {Tip = anchor}) ||
            !Clear(box, center, owner)) continue;
        var nearest = SnapToEdge(outlines[owner], center);
        if (Dot(nearest.Normal, station.Normal) >= -FacingEdgeDot && Distance(nearest.Tip, anchor) <= EdgeMouthReach)
          return new(label.A.Text, box, [], rotated, small.HasValue, Match:label);
      }
      return null;
    }

    LabelPlacement? OutsideLabel(SeamLabel label, int owner, SeamStation station, bool rotate, SizeF? small, bool tightMargin = false)
    {
      if (!station.AllowsInline) return null;
      var tip = station.Tip; var normal = station.Normal;
      float inset = tightMargin ? TightMarginLabelInset : LabelInset;
      float paperInset = tightMargin ? TightMarginPageInset : LabelInset;
      foreach (var (center, box, rotated) in Candidates(label, tip, LocalLabelReach,
        usePaperEdge:true, step:CloseLabelSearchStep, rotatedOnly:rotate, compactSize:small, paperInset:paperInset))
      {
        if (Dot(Subtract(center, tip), normal) <= 0 || !ReadsAtNotch(box, station) || !Clear(box, center, bodyInset:inset, pageInset:paperInset)) continue;
        var nearest = SnapToEdge(outlines[owner], center);
        if (Distance(nearest.Tip, tip) > EdgeMouthReach || Dot(nearest.Normal, normal) < -FacingEdgeDot) continue;
        float ambiguity = Distance(center, nearest.Tip) + LabelInset;
        var near = new RectangleF(center.X - ambiguity, center.Y - ambiguity, 2 * ambiguity, 2 * ambiguity);
        if (outlines.Where((_, index) => index != owner).Any(outline =>
            (near.IntersectsWith(outline.Bounds) && Distance(SnapToEdge(outline, center).Tip, center) < ambiguity) ||
            PathCrossesOutline([tip, center], outline, inside:false))) continue;
        return new(label.A.Text, box, [], rotated, small.HasValue, Match:label);
      }
      return null;
    }

    LabelPlacement? Inline(SeamLabel label, int owner, SeamStation station, bool preferInside, bool horizontalOnly = false,
      bool allowEdgeSlide = false)
    {
      LabelPlacement? Place(SeamStation at, bool rotate, SizeF? small = null) => preferInside
        ? InsideLabel(label, owner, at, rotate, small) ?? OutsideLabel(label, owner, at, rotate, small)
        : OutsideLabel(label, owner, at, rotate, small) ?? InsideLabel(label, owner, at, rotate, small);
      var direct = Place(station, false) ?? (compactSizes == null ? null : Place(station, false, compactSizes[label]));
      if (direct != null) return direct;
      // Keep an already-clear sideways caption at a tight paper margin; if it cannot fit, try along the same edge before routing a leader.
      if (sideways && !horizontalOnly && Place(station, true) is {} rotated) return rotated;
      bool margin = FacesPaperMargin(area, station);
      if (!margin && !allowEdgeSlide) return null;
      if (margin && !sideways && BelowMarginLabel(label, owner, station) is {} below) return below;
      var shiftedStations = EdgeSlideStations(outlines[owner], station, margin ? PaperEdgeSlideSteps : ReflowEdgeSlideSteps).ToArray();
      foreach (var shifted in shiftedStations)
        if (Place(shifted, false) is {} horizontal) return horizontal;
      if (margin && stackedSizes != null && stackedSizes.TryGetValue(label, out var stacked))
      {
        // The normal caption box includes spare width; keep the font size and use its measured width in a tight margin.
        var narrow = new SizeF(stacked.Size.Width - LabelInset, stacked.Size.Height);
        foreach (var at in shiftedStations.Prepend(station))
        {
          var wrapped = Place(at, false, stacked.Size) ?? OutsideLabel(label, owner, at, rotate:false, narrow, tightMargin:true);
          if (wrapped != null) return wrapped with {Compact = false, Stacked = stacked.Text};
        }
      }
      return null;
    }

    LabelPlacement? BelowMarginLabel(SeamLabel label, int owner, SeamStation station)
    {
      float partBottom = outlines[owner].Bounds.Bottom;
      if (partBottom - station.Tip.Y > EdgeMouthReach || area.Bottom - partBottom > PaperFacingReach) return null;
      var size = sizes[label];
      float inset = TightMarginLabelInset + InkEpsilon;
      float top = partBottom + inset;
      if (top + size.Height + inset > area.Bottom || size.Width + 2 * inset > area.Width) return null;
      var plan = RoutingPlan();
      var triedLeft = new HashSet<float>();
      foreach (int x in LabelOffsets.TakeWhile(offset => Distance(PointF.Empty, offset) * CloseLabelSearchStep <= LocalLabelReach)
                   .Where(offset => offset.Y == 0).Select(offset => offset.X))
      {
        float left = Math.Clamp(station.Tip.X + x * CloseLabelSearchStep - size.Width / 2, area.Left + inset, area.Right - size.Width - inset);
        if (!triedLeft.Add(left)) continue;
        var box = new RectangleF(left, top, size.Width, size.Height);
        var center = new PointF(left + size.Width / 2, top + size.Height / 2);
        if (!Clear(box, center, bodyInset:TightMarginLabelInset)) continue;
        if (RouteLeader(box, station.Tip, area, plan.Boxes, outlines, -1, allowBends:true, ClearApproach,
            station.Normal, owner) is {} path)
          return new(label.A.Text, box, [path], Match:label);
      }
      return null;

      bool ClearApproach(PointF[] path)
      {
        var approach = Subtract(path[^2], path[^1]);
        return Dot(approach, station.Normal) > LeaderParallelSin * Distance(approach, PointF.Empty) &&
          RouteLength(path) <= ShortLeaderReach && !plan.Paths.Any(other => LeadersCross(path, other));
      }
    }

    bool TryInlinePair(SeamLabel label, SeamStation a, SeamStation b, bool horizontalOnly = false, bool allowEdgeSlide = false)
    {
      bool same = IsSingleStation(label, a, b);
      bool preferInside = label.First != label.Second && Distance(a.Tip, b.Tip) <= TightNotchSpan;
      LabelPlacement? First() => Inline(label, label.First, a, preferInside, horizontalOnly, allowEdgeSlide);
      LabelPlacement? Second() => Inline(label, label.Second, b, preferInside, horizontalOnly, allowEdgeSlide);
      return TryPair(First, Second, same) || label.First != label.Second && TryPair(Second, First, same);
    }

    bool TryLocalPair(SeamLabel label, SeamStation a, SeamStation b, float reach, bool avoidCrowding)
    {
      bool same = IsSingleStation(label, a, b);
      bool preferInside = label.First != label.Second && Distance(a.Tip, b.Tip) <= TightNotchSpan;
      LabelPlacement? Local(int owner, SeamStation station) =>
        Inline(label, owner, station, preferInside) ?? LocalCallout(label, station, owner, reach, avoidCrowding);
      return TryPair(() => Local(label.First, a), () => Local(label.Second, b), same) ||
        label.First != label.Second && TryPair(() => Local(label.Second, b), () => Local(label.First, a), same);
    }

    bool TryPair(Func<LabelPlacement?> firstLabel, Func<LabelPlacement?> secondLabel, bool same)
    {
      if (firstLabel() is not {} first) return false;
      positions.Add(first);
      if (same) return true;
      if (secondLabel() is {} second)
      {
        positions.Add(second);
        return true;
      }
      positions.RemoveAt(positions.Count - 1);
      return false;
    }

    (RectangleF[] Boxes, PointF[][] Paths) RoutingPlan() =>
      (positions.Select(placed => RectangleF.Inflate(placed.Box, LeaderTextClearance, LeaderTextClearance)).ToArray(),
       positions.SelectMany(placed => placed.Leaders).ToArray());

    LabelPlacement? LocalCallout(SeamLabel label, SeamStation station, int owner, float reach, bool avoidCrowding)
    {
      var plan = RoutingPlan();
      var candidates = Candidates(label, station.Tip, reach, usePaperEdge:true)
        .Select(candidate => (candidate, Inside: ContainsPoint(outlines[owner], candidate.Center) ? owner : -1))
        .Where(entry => Clear(entry.candidate.Box, entry.candidate.Center, entry.Inside))
        .GroupBy(entry => (entry.candidate.Rotated, entry.Inside))
        .OrderBy(group => group.Key.Rotated).ThenBy(group => group.Key.Inside >= 0)
        .Select(group => group.OrderBy(entry =>
          {
            var toward = Subtract(entry.candidate.Center, station.Tip);
            float across = Math.Abs(Cross(station.Normal, toward));
            return Distance(entry.candidate.Center, station.Tip) + across;
          }).Take(MaxRouteTrials).ToArray()).ToArray();
      foreach (bool bend in new[] { false, true })
        foreach (var orientation in candidates)
          foreach (var ((_, box, rotated), inside) in orientation)
          {
            bool ClearRoute(PointF[] path) => RouteLength(path) <= reach + LabelSearchStep &&
              !plan.Paths.Any(other => LeadersCross(path, other) || avoidCrowding && LeadersCrowd(path, other));
            if (RouteLeader(box, station.Tip, area, plan.Boxes, outlines, inside, bend, ClearRoute,
                  station.Normal, owner) is {} path)
              return new(label.A.Text, box, [path], rotated, Match:label);
          }
      return null;
    }

    LabelPlacement? RecoverCallout(SeamLabel label, SeamStation station, int owner)
    {
      var plan = RoutingPlan();
      var size = sizes[label];
      var candidates = Candidates(label, station.Tip, LabelSearchRadius * LabelSearchStep, usePaperEdge:true, rotatedOnly:false)
        .Select(entry => (entry.Center, entry.Box)).Concat(WholeSheetBoxes())
        .OrderBy(entry => Distance(entry.Center, station.Tip))
        .Select(entry => (entry.Center, entry.Box, Inside:ContainsPoint(outlines[owner], entry.Center) ? owner : -1))
        .Where(entry => Clear(entry.Box, entry.Center, entry.Inside)).Take(RecoveryRouteTrials).ToArray();
      foreach (var (_, box, inside) in candidates)
      {
        if (RouteLeader(box, station.Tip, area, plan.Boxes, outlines, inside, allowBends:true,
            path => !plan.Paths.Any(other => LeadersCross(path, other)), station.Normal, owner) is {} path)
          return new(label.A.Text, box, [path], Match:label);
      }

      // A marked guide may cross an outline as a last resort, but it cannot cross another leader.
      return candidates.Select(entry => (entry.Box, Path:RouteLeader(entry.Box, station.Tip, area, plan.Boxes,
          [], -1, allowBends:true, path => !plan.Paths.Any(other => LeadersCross(path, other)) &&
            !outlines.Any(outline => PathHugsOutline(path, outline)))))
        .Where(entry => entry.Path != null)
        .OrderBy(entry => outlines.Where((_, index) => index != owner).Count(outline => PathCrossesOutline(entry.Path!, outline, inside:false)))
        .ThenBy(entry => RouteLength(entry.Path!))
        .Select(entry => new LabelPlacement(label.A.Text, entry.Box, [entry.Path!], DashedLeaders:true, Match:label)).FirstOrDefault();

      IEnumerable<(PointF Center, RectangleF Box)> WholeSheetBoxes()
      {
        float halfWidth = size.Width / 2, halfHeight = size.Height / 2;
        var centers = RectangleF.Inflate(area, -halfWidth - LabelInset - InkEpsilon, -halfHeight - LabelInset - InkEpsilon);
        if (centers.Width < 0 || centers.Height < 0) yield break;
        int columns = Math.Max(1, (int)Math.Ceiling(centers.Width / RecoveryGridStep));
        int rows = Math.Max(1, (int)Math.Ceiling(centers.Height / RecoveryGridStep));
        for (int row = 0; row <= rows; row++)
          for (int column = 0; column <= columns; column++)
          {
            var center = new PointF(centers.Left + column * centers.Width / columns, centers.Top + row * centers.Height / rows);
            yield return (center, new(center.X - halfWidth, center.Y - halfHeight, size.Width, size.Height));
          }
      }
    }

    bool TryShortPair(SeamLabel label, SeamStation a, SeamStation b)
    {
      if (IsSingleStation(label, a, b)) return false;
      float span = Distance(a.Tip, b.Tip);
      if (span > 2 * PairSearchReach) return false;
      // A narrow seam reads best from inside a neighbor. In an open gap put the number between the two notches.
      if (span <= TightNotchSpan && (TryRouted(label, a, b, avoidCrowding:true, close:true, host:label.First, directOnly:true) ||
          TryRouted(label, a, b, avoidCrowding:true, close:true, host:label.Second, directOnly:true))) return true;
      if (span > TightNotchSpan && TryRouted(label, a, b, avoidCrowding:true, close:true, directOnly:true)) return true;
      if (span > CloseNotchSpan) return false;
      // A strip-end gap may fit the ink even though neither strip can hold a full line of type.
      var ink = compactInkBounds(label.A.Text);
      return ink.Width > 0 && ink.Height > 0 &&
        TryRouted(label, a, b, avoidCrowding:false, close:true, directOnly:true, tightInk:ink);
    }

    bool TryRouted(SeamLabel label, SeamStation a, SeamStation b, bool avoidCrowding, bool close = false, int host = -1,
      bool directOnly = false, RectangleF? tightInk = null)
    {
      var plan = RoutingPlan();
      var midpoint = Between(a.Tip, b.Tip, 0.5f);
      // Horizontal, straight routes are preferred; try bends and rotation only after that.
      float maxLength = directOnly && host < 0 ? PairSearchReach : close ? ClosePairLeaderReach : MaxSharedLeaderLength;
      float search = close ? CloseNotchSpan : LabelSearchRadius * LabelSearchStep;
      if (directOnly) search = host < 0 && Distance(a.Tip, b.Tip) > CloseNotchSpan ? SharedMidpointReach : LocalLabelReach;
      float step = tightInk.HasValue ? InkSearchStep : close ? CloseLabelSearchStep : LabelSearchStep;
      for (int turn = 0; turn < (sideways && !directOnly ? 2 : 1); turn++)
      {
        var candidates = Candidates(label, midpoint, search, usePaperEdge:close, step:step,
            rotatedOnly:turn != 0, compactSize:tightInk?.Size)
          .Where(candidate => Clear(candidate.Box, candidate.Center, host, directOnly ? TightMarginLabelInset : LabelInset))
          .Take(close ? CloseRouteTrials : MaxRouteTrials);
        // The early pass only needs the first clear straight pair; don't scan the rest of the grid.
        if (!directOnly) candidates = candidates.ToArray();
        foreach (bool bend in directOnly ? new[] { false } : new[] { false, true })
          foreach (var (_, box, rotated) in candidates)
          {
            bool ClearRoute(PointF[] path) => RouteLength(path) <= maxLength &&
              !plan.Paths.Any(other => LeadersCross(path, other) || avoidCrowding && LeadersCrowd(path, other));
            bool same = IsSingleStation(label, a, b);
            if (RoutePair(a, label.First, b, label.Second) || bend && label.First != label.Second && RoutePair(b, label.Second, a, label.First)) return true;

            bool RoutePair(SeamStation firstStation, int firstOwner, SeamStation secondStation, int secondOwner)
            {
              PointF[]? To(SeamStation station, int owner, Func<PointF[], bool> clear) =>
                RouteLeader(box, station.Tip, area, plan.Boxes, outlines, host == owner ? host : -1, bend,
                  clear, station.Normal, owner, host != owner ? host : -1);
              var first = To(firstStation, firstOwner, ClearRoute);
              if (first == null) return false;
              bool ClearSecond(PointF[] path) => ClearRoute(path) && !LeadersCross(first, path, sharedStart:true) &&
                (!close || !avoidCrowding || !LeadersCrowd(first, path));
              var second = same ? null : To(secondStation, secondOwner, ClearSecond);
              if (!same && second == null) return false;
              positions.Add(new(label.A.Text, box, second == null ? [first] : [first, second], rotated, Compact:tightInk.HasValue,
                Match:label, InkOrigin:tightInk is {} bounds ? new PointF(-bounds.Left, -bounds.Top) : null));
              return true;
            }
          }
      }
      return false;
    }
  }

  private static bool IsSingleStation(SeamLabel label, SeamStation a, SeamStation b) =>
    label.First == label.Second || Distance(a.Tip, b.Tip) <= PrintedNotchTolerance;

  private static PointF Project(RectangleF cell, double scale, PointF point) =>
    new(cell.Left + (float)(scale * point.X), cell.Top + (float)(scale * point.Y));
  private static PointF Between(PointF a, PointF b, float t) => new(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y));
  private static PointF Subtract(PointF a, PointF b) => new(a.X - b.X, a.Y - b.Y);
  private static PointF Multiply(PointF p, float factor) => new(p.X * factor, p.Y * factor);
  private static float Dot(PointF a, PointF b) => a.X * b.X + a.Y * b.Y;
  private static float Cross(PointF a, PointF b) => a.X * b.Y - a.Y * b.X;

  private static PointF ClosestPoint(PointF point, PointF start, PointF end)
  {
    var delta = Subtract(end, start);
    float squaredLength = Dot(delta, delta);
    return squaredLength == 0 ? start : Between(start, end, Math.Clamp(Dot(Subtract(point, start), delta) / squaredLength, 0, 1));
  }

  private static float DistanceToSegment(PointF point, PointF start, PointF end) => Distance(point, ClosestPoint(point, start, end));

  private static PrintOutline MakeOutline(PartDrawing part, RectangleF box, double scale)
  {
    var clean = new List<PointF>(part.Outline.Length);
    foreach (var point in part.Outline)
    {
      var projected = Project(box, scale, point);
      if (clean.Count == 0 || Distance(clean[^1], projected) > InkEpsilon) clean.Add(projected);
    }
    if (clean.Count > 1 && Distance(clean[0], clean[^1]) <= InkEpsilon) clean.RemoveAt(clean.Count - 1);
    if (clean.Count < 3)
      return new(box, [box.Location, new(box.Right, box.Top), new(box.Right, box.Bottom), new(box.Left, box.Bottom)],
        [true, true, true, true]);
    var points = clean.ToArray();
    float area = 0;
    for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
      area += Cross(Subtract(points[j], box.Location), Subtract(points[i], box.Location));
    if (area < 0) Array.Reverse(points);
    var corners = new bool[points.Length];
    for (int i = 0; i < points.Length; i++)
    {
      var incoming = Subtract(points[i], points[(i + points.Length - 1) % points.Length]);
      var outgoing = Subtract(points[(i + 1) % points.Length], points[i]);
      corners[i] = Math.Abs(Cross(incoming, outgoing)) >= CornerTurnSin * MathF.Sqrt(Dot(incoming, incoming) * Dot(outgoing, outgoing));
    }
    return new(box, points, corners);
  }

  private static SeamStation SnapToEdge(PrintOutline outline, PointF anchor, bool probe = false)
  {
    var tip = anchor;
    var tangent = PointF.Empty;
    float best = float.PositiveInfinity;
    var points = outline.Points;
    for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
    {
      var delta = Subtract(points[i], points[j]);
      if (Dot(delta, delta) <= InkEpsilon * InkEpsilon) continue;
      var point = ClosestPoint(anchor, points[j], points[i]);
      var diff = Subtract(anchor, point);
      float distance = Dot(diff, diff);
      if (distance >= best) continue;
      tip = point;
      tangent = Multiply(delta, 1 / MathF.Sqrt(Dot(delta, delta)));
      best = distance;
    }
    bool straight = probe && tangent != PointF.Empty;
    if (straight)
      foreach (float step in new[] { -StraightEdgeProbe, -StraightEdgeProbe / 2, StraightEdgeProbe / 2, StraightEdgeProbe })
      {
        var sample = new PointF(tip.X + step * tangent.X, tip.Y + step * tangent.Y);
        if (Distance(sample, SnapToEdge(outline, sample).Tip) > StraightEdgeSlack) { straight = false; break; }
      }
    return new(tip, new(tangent.Y, -tangent.X), straight);
  }

  private static SeamStation CaptionStation(Caption caption, RectangleF body, PrintOutline outline, double scale, bool probe = false)
  {
    var point = Project(body, scale, caption.Anchor);
    var boundary = SnapToEdge(outline, point, probe);
    float length = Distance(caption.Tangent, PointF.Empty);
    // An interior fold or a nearby parallel/adjacent edge must not stand in for the notch.
    bool clear = Distance(boundary.Tip, point) <= EdgeMouthReach && boundary.Normal != PointF.Empty &&
      (length <= InkEpsilon || Math.Abs(Dot(caption.Tangent, boundary.Normal)) <= length * LeaderParallelSin);
    return boundary with {Tip = point, AllowsInline = clear};
  }

  private static bool FacesPaperMargin(RectangleF paper, SeamStation station)
  {
    if (!station.AllowsInline) return false;
    var normal = station.Normal;
    var tip = station.Tip;
    float dx = normal.X < -InkEpsilon ? (tip.X - paper.Left) / -normal.X :
      normal.X > InkEpsilon ? (paper.Right - tip.X) / normal.X : float.PositiveInfinity;
    float dy = normal.Y < -InkEpsilon ? (tip.Y - paper.Top) / -normal.Y :
      normal.Y > InkEpsilon ? (paper.Bottom - tip.Y) / normal.Y : float.PositiveInfinity;
    return Math.Min(dx, dy) <= PaperFacingReach;
  }

  private static IEnumerable<SeamStation> EdgeSlideStations(PrintOutline outline, SeamStation station, int steps)
  {
    if (!station.AllowsInline) yield break;
    var normal = station.Normal;
    var tip = SnapToEdge(outline, station.Tip).Tip;
    var tangent = new PointF(-normal.Y, normal.X);
    bool forward = true, backward = true;
    for (int step = 1; step <= steps; step++)
    {
      if (forward && TrySlide(step * LabelSearchStep, out forward) is {} next) yield return next;
      if (backward && TrySlide(-step * LabelSearchStep, out backward) is {} previous) yield return previous;
      if (!forward && !backward) yield break;
    }

    SeamStation? TrySlide(float offset, out bool valid)
    {
      var sample = new PointF(tip.X + offset * tangent.X, tip.Y + offset * tangent.Y);
      var edge = SnapToEdge(outline, sample);
      valid = Distance(sample, edge.Tip) <= StraightEdgeSlack && Dot(edge.Normal, normal) > 0 &&
        Math.Abs(Cross(edge.Normal, normal)) < CornerTurnSin &&
        Math.Abs(Dot(Subtract(edge.Tip, tip), tangent) - offset) <= StraightEdgeSlack;
      return valid ? station with {Tip = edge.Tip, Normal = edge.Normal} : null;
    }
  }

  private static bool ReadsAtNotch(RectangleF box, SeamStation station, float alongEdgeAllowance = 0, float clearance = EdgeLabelClearance)
  {
    var closest = new PointF(Math.Clamp(station.Tip.X, box.Left, box.Right), Math.Clamp(station.Tip.Y, box.Top, box.Bottom));
    if (Distance(closest, station.Tip) > clearance) return false;
    var center = new PointF(box.Left + box.Width / 2, box.Top + box.Height / 2);
    var tangent = new PointF(-station.Normal.Y, station.Normal.X);
    float halfSpan = (Math.Abs(tangent.X) * box.Width + Math.Abs(tangent.Y) * box.Height) / 2;
    return Math.Abs(Dot(Subtract(station.Tip, center), tangent)) <= halfSpan + alongEdgeAllowance;
  }

  private static Dictionary<(int Owner, SeamStation Station), PointF> CornerLabelAnchors(PrintOutline[] outlines,
    IEnumerable<(int Owner, SeamStation Station)> marks)
  {
    var offsets = new Dictionary<(int, SeamStation), PointF>();
    foreach (var group in marks.Where(mark => mark.Station.AllowsInline).GroupBy(mark => mark.Owner))
    {
      var outline = outlines[group.Key];
      var stations = group.Select(mark => mark.Station).Distinct().ToArray();
      var candidates = new List<(SeamStation A, SeamStation B, PointF Corner, float Distance)>();
      for (int i = 0; i < stations.Length; i++)
        for (int j = i + 1; j < stations.Length; j++)
        {
          var a = stations[i]; var b = stations[j];
          if (Distance(a.Tip, b.Tip) > CornerLabelReach) continue;
          var ta = new PointF(-a.Normal.Y, a.Normal.X);
          var tb = new PointF(-b.Normal.Y, b.Normal.X);
          float turn = Cross(ta, tb);
          if (Math.Abs(turn) < CornerTurnSin) continue;
          var delta = Subtract(b.Tip, a.Tip);
          float along = Cross(delta, tb) / turn;
          var corner = Between(a.Tip, new(a.Tip.X + ta.X, a.Tip.Y + ta.Y), along);
          float da = Math.Abs(along), db = Distance(corner, b.Tip);
          if (da > CornerLabelReach || db > CornerLabelReach || Distance(corner, SnapToEdge(outline, corner).Tip) > EdgeMouthReach)
            continue;
          candidates.Add((a, b, corner, da + db));
        }
      foreach (var (a, b, corner, _) in candidates.OrderBy(pair => pair.Distance))
      {
        if (offsets.ContainsKey((group.Key, a)) || offsets.ContainsKey((group.Key, b))) continue;
        if (!TryOffset(a, corner, outline, out var first) || !TryOffset(b, corner, outline, out var second)) continue;
        offsets.Add((group.Key, a), first);
        offsets.Add((group.Key, b), second);
      }
    }
    return offsets;

    static bool TryOffset(SeamStation station, PointF corner, PrintOutline outline, out PointF anchor)
    {
      var tangent = new PointF(-station.Normal.Y, station.Normal.X);
      float signed = Dot(Subtract(station.Tip, corner), tangent);
      float preferred = signed >= 0 ? 1 : -1;
      foreach (float direction in new[] { preferred, -preferred })
      {
        if (direction != preferred && Math.Abs(signed) > InkEpsilon) break;
        var target = new PointF(station.Tip.X + tangent.X * direction * CornerLabelNudge,
          station.Tip.Y + tangent.Y * direction * CornerLabelNudge);
        bool followsEdge = true;
        for (int step = 1; step <= 4; step++)
        {
          var sample = Between(station.Tip, target, step / 4f);
          var edge = SnapToEdge(outline, sample);
          if (Distance(sample, edge.Tip) > EdgeMouthReach || Dot(edge.Normal, station.Normal) < -FacingEdgeDot)
          { followsEdge = false; break; }
        }
        if (followsEdge) { anchor = target; return true; }
      }
      anchor = default;
      return false;
    }
  }

  private static bool PathHugsOutline(PointF[] path, PrintOutline outline)
  {
    float padding = LeaderEdgeClearance + LeaderEdgeOverrun;
    var vicinity = RectangleF.Inflate(outline.Bounds, padding, padding);
    var points = outline.Points;
    float consecutive = 0;
    for (int k = 1; k < path.Length; k++)
    {
      var a = path[k - 1]; var b = path[k];
      float length = Distance(a, b);
      if (length <= InkEpsilon) continue;
      if (!LineHitsBox(a, b, vicinity)) { consecutive = 0; continue; }
      var along = Multiply(Subtract(b, a), 1 / length);
      float shared = 0;
      for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
      {
        var c = Subtract(points[j], a); var d = Subtract(points[i], a);
        float cRun = Dot(along, c), dRun = Dot(along, d);
        var edge = Subtract(d, c);
        float edgeLength = MathF.Sqrt(Dot(edge, edge));
        if (edgeLength <= InkEpsilon || Math.Abs(Cross(along, edge)) > LeaderParallelSin * edgeLength) continue;
        float extendC = outline.Corners[j] || edgeLength >= LeaderEdgeOverrun ? LeaderEdgeOverrun : 0;
        float extendD = outline.Corners[i] || edgeLength >= LeaderEdgeOverrun ? LeaderEdgeOverrun : 0;
        float low = cRun < dRun ? cRun - extendC : dRun - extendD;
        float high = cRun < dRun ? dRun + extendD : cRun + extendC;
        float start = Math.Max(0, low), end = Math.Min(length, high);
        if (end <= start) continue;
        float t = ((start + end) / 2 - cRun) / (dRun - cRun);
        if (Math.Abs(Cross(along, Between(c, d, t))) >= LeaderEdgeClearance) continue;
        shared += end - start;
      }
      consecutive = shared <= InkEpsilon ? 0 : consecutive + Math.Min(shared, length);
      if (consecutive >= LeaderEdgeRun) return true;
    }
    return false;
  }

  private static bool LeadersCrowd(PointF[] first, PointF[] second)
  {
    static float Side(PointF a, PointF b, PointF p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
    static PointF Middle(PointF a, PointF b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
    for (int i = 1; i < first.Length; i++)
      for (int j = 1; j < second.Length; j++)
      {
        var a = first[i - 1]; var b = first[i]; var c = second[j - 1]; var d = second[j];
        if (Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0) return true;
        if (DistanceToSegment(Middle(a, b), c, d) < LeaderSeparation &&
            DistanceToSegment(Middle(c, d), a, b) < LeaderSeparation) return true;
      }
    return false;
  }

  private static bool LeadersCross(PointF[] first, PointF[] second, bool sharedStart = false)
  {
    bool IsJoin(PointF point) => sharedStart && Distance(point, first[0]) <= InkEpsilon &&
      Distance(point, second[0]) <= InkEpsilon;
    for (int i = 1; i < first.Length; i++)
      for (int j = 1; j < second.Length; j++)
      {
        var a = first[i - 1]; var b = first[i]; var c = second[j - 1]; var d = second[j];
        if (Math.Max(a.X, b.X) + InkEpsilon < Math.Min(c.X, d.X) || Math.Max(c.X, d.X) + InkEpsilon < Math.Min(a.X, b.X) ||
            Math.Max(a.Y, b.Y) + InkEpsilon < Math.Min(c.Y, d.Y) || Math.Max(c.Y, d.Y) + InkEpsilon < Math.Min(a.Y, b.Y)) continue;
        bool Touch(PointF p, PointF start, PointF end) => !IsJoin(p) && DistanceToSegment(p, start, end) <= InkEpsilon;
        if (ProperCross(a, b, c, d) || Touch(a, c, d) || Touch(b, c, d) || Touch(c, a, b) || Touch(d, a, b)) return true;
      }
    return false;
  }

  private static PointF[]? RouteLeader(RectangleF label, PointF target, RectangleF area, RectangleF[] obstacles,
    PrintOutline[] outlines, int inside, bool allowBends, Func<PointF[], bool> acceptable, PointF? edgeNormal = null,
    int targetOwner = -1, int startOwner = -1)
  {
    var outer = RectangleF.Inflate(label, LeaderTextClearance, LeaderTextClearance);
    PointF Start(PointF toward) => new(Math.Clamp(toward.X, outer.Left, outer.Right), Math.Clamp(toward.Y, outer.Top, outer.Bottom));
    var start = Start(target);
    bool OnSheet(PointF point) => point.X >= area.Left && point.X <= area.Right && point.Y >= area.Top && point.Y <= area.Bottom;
    if (start == target || !OnSheet(start) || !OnSheet(target)) return null;
    bool ReachesOwner(PointF[] path, PrintOutline outline)
    {
      if (!ContainsPoint(outline, target)) return !PathCrossesOutline(path, outline, inside:false);
      if (Distance(target, SnapToEdge(outline, target).Tip) > EdgeMouthReach) return false;
      // Only the final approach may enter the part, to point to a mouth slightly inset from its outline.
      var prefix = new List<PointF> {path[0]};
      float remaining = RouteLength(path) - EdgeLabelClearance;
      for (int i = 1; i < path.Length && remaining > 0; i++)
      {
        float length = Distance(path[i - 1], path[i]);
        if (length > remaining) prefix.Add(Between(path[i - 1], path[i], remaining / length));
        else prefix.Add(path[i]);
        remaining -= length;
      }
      return !ContainsPoint(outline, path[0]) && !PathCrossesOutline(prefix.ToArray(), outline, inside:false);
    }
    bool IsClear(PointF[] path) => !PathHitsBox(path, label) && !obstacles.Any(box => PathHitsBox(path, box)) &&
      !outlines.Any(outline => PathHugsOutline(path, outline)) &&
      !outlines.Where((_, i) => i != inside && i != targetOwner && i != startOwner).Any(outline => PathCrossesOutline(path, outline, inside:false)) &&
      (targetOwner < 0 || targetOwner == inside || ReachesOwner(path, outlines[targetOwner])) &&
      (inside < 0 || !PathCrossesOutline(path, outlines[inside], inside:true)) &&
      (startOwner < 0 || LeavesOutlineOnce(path, outlines[startOwner])) && acceptable(path);
    PointF[] straight = [start, target];
    if (IsClear(straight)) return straight;
    if (!allowBends) return null;
    if (edgeNormal is {} normal && normal != PointF.Empty)
    {
      var outward = Multiply(normal, inside < 0 ? 1 : -1);
      float length = Distance(start, target);
      float handle = Math.Min(LeaderSplineHandle, length / 2);
      var beforeTip = new PointF(target.X + outward.X * handle, target.Y + outward.Y * handle);
      var splineStart = Start(beforeTip);
      var afterStart = Between(splineStart, beforeTip, 0.45f);
      if (Distance(splineStart, target) > InkEpsilon)
      {
        var spline = new PointF[LeaderSplineSamples + 1];
        for (int i = 0; i <= LeaderSplineSamples; i++)
        {
          float t = (float)i / LeaderSplineSamples;
          var a = Between(splineStart, afterStart, t);
          var b = Between(afterStart, beforeTip, t);
          var c = Between(beforeTip, target, t);
          spline[i] = Between(Between(a, b, t), Between(b, c, t), t);
        }
        if (spline.All(OnSheet) && IsClear(spline)) return spline;
      }
    }

    PointF[]? best = null;
    float bestLength = float.PositiveInfinity;
    void Consider(PointF[] path)
    {
      path[0] = Start(path[1]);
      if (path[0] == path[1]) return;
      if (path.Any(point => !OnSheet(point))) return;
      float length = 0;
      for (int i = 1; i < path.Length; i++) length += Distance(path[i - 1], path[i]);
      if (length >= bestLength) return;
      var rounded = RoundLeader(path);
      if (IsClear(rounded)) path = rounded;
      else if (!IsClear(path)) return;
      bestLength = length;
      best = path;
    }

    Consider([start, new(start.X, target.Y), target]);
    Consider([start, new(target.X, start.Y), target]);
    if (best != null) return best;
    // Try both sides of the actual blocks, not just the closest text or outline.
    foreach (var obstacle in obstacles.Concat(outlines.Where((outline, i) => i != inside &&
               PathCrossesOutline(straight, outline, inside:false)).Select(outline => outline.Bounds))
             .Where(box => LineHitsBox(start, target, box)))
    {
      foreach (float x in new[] { obstacle.Left - CurveCorner, obstacle.Right + CurveCorner })
        Consider([start, new(x, start.Y), new(x, target.Y), target]);
      foreach (float y in new[] { obstacle.Top - CurveCorner, obstacle.Bottom + CurveCorner })
        Consider([start, new(start.X, y), new(target.X, y), target]);
    }
    return best;
  }

  private static PointF[] RoundLeader(PointF[] path)
  {
    var rounded = new List<PointF> { path[0] };
    for (int i = 1; i < path.Length - 1; i++)
    {
      float incoming = Distance(path[i - 1], path[i]), outgoing = Distance(path[i], path[i + 1]);
      if (incoming <= InkEpsilon || outgoing <= InkEpsilon) continue;
      float radius = Math.Min(CurveCorner, Math.Min(incoming, outgoing) / 2);
      var start = Between(path[i], path[i - 1], radius / incoming);
      var end = Between(path[i], path[i + 1], radius / outgoing);
      rounded.Add(start);
      for (int j = 1; j <= CurveCornerSamples; j++)
      {
        float t = (float)j / CurveCornerSamples;
        rounded.Add(Between(Between(start, path[i], t), Between(path[i], end, t), t));
      }
    }
    rounded.Add(path[^1]);
    return rounded.ToArray();
  }

  private static float Distance(PointF a, PointF b)
  {
    float dx = a.X - b.X, dy = a.Y - b.Y;
    return MathF.Sqrt(dx * dx + dy * dy);
  }

  private static float RouteLength(PointF[] path)
  {
    float distance = 0;
    for (int i = 1; i < path.Length; i++) distance += Distance(path[i - 1], path[i]);
    return distance;
  }

  private static bool PathHitsBox(PointF[] path, RectangleF box)
  {
    for (int i = 1; i < path.Length; i++)
      if (LineHitsBox(path[i - 1], path[i], box)) return true;
    return false;
  }

  private static bool ContainsPoint(PrintOutline outline, PointF point)
  {
    if (!outline.Bounds.Contains(point)) return false;
    float x = point.X, y = point.Y;
    var points = outline.Points;
    bool inside = false;
    for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
    {
      var a = points[i];
      var b = points[j];
      if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
    }
    return inside;
  }

  private static bool OutlineHitsBox(PrintOutline outline, RectangleF box)
  {
    var points = outline.Points;
    for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
      if (LineHitsBox(points[j], points[i], box)) return true;
    return false;
  }

  private static bool ProperCross(PointF a, PointF b, PointF c, PointF d)
  {
    if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) || Math.Max(c.X, d.X) < Math.Min(a.X, b.X) ||
        Math.Max(a.Y, b.Y) < Math.Min(c.Y, d.Y) || Math.Max(c.Y, d.Y) < Math.Min(a.Y, b.Y)) return false;
    var ab = Subtract(b, a); var cd = Subtract(d, c);
    static bool Opposite(float x, float y, float epsilon) => x > epsilon && y < -epsilon || y > epsilon && x < -epsilon;
    return Opposite(Cross(ab, Subtract(c, a)), Cross(ab, Subtract(d, a)), InkEpsilon * Distance(a, b)) &&
      Opposite(Cross(cd, Subtract(a, c)), Cross(cd, Subtract(b, c)), InkEpsilon * Distance(c, d));
  }

  private static bool PathCrossesOutline(PointF[] path, PrintOutline outline, bool inside)
  {
    var points = outline.Points;
    for (int k = 1; k < path.Length; k++)
    {
      var a = path[k - 1]; var b = path[k];
      if (!inside && !LineHitsBox(a, b, outline.Bounds)) continue;
      for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
        if (ProperCross(a, b, points[j], points[i])) return true;
      // Endpoints may touch the target edge, but every open span must stay on its intended side.
      for (int sample = 1; sample <= 3; sample++)
      {
        var p = Between(a, b, sample / 4f);
        if (ContainsPoint(outline, p) != inside && Distance(p, SnapToEdge(outline, p).Tip) > InkEpsilon) return true;
      }
    }
    return false;
  }

  private static bool LeavesOutlineOnce(PointF[] path, PrintOutline outline)
  {
    if (!ContainsPoint(outline, path[0])) return false;
    float covered = 0;
    bool exited = false;
    var points = outline.Points;
    for (int k = 1; k < path.Length; k++)
    {
      var a = path[k - 1]; var b = path[k];
      var direction = Subtract(b, a);
      float length = Distance(a, b);
      if (length <= InkEpsilon) continue;
      var breaks = new List<float> {0, 1};
      for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
      {
        var side = Subtract(points[i], points[j]);
        float cross = Cross(direction, side);
        if (Math.Abs(cross) < InkEpsilon) continue;
        var delta = Subtract(points[j], a);
        float t = Cross(delta, side) / cross, u = Cross(delta, direction) / cross;
        if (t > 0 && t < 1 && u >= 0 && u <= 1) breaks.Add(t);
      }
      breaks.Sort();
      for (int i = 1; i < breaks.Count; i++)
      {
        float start = breaks[i - 1], end = breaks[i];
        if ((end - start) * length <= InkEpsilon) continue;
        if (ContainsPoint(outline, Between(a, b, (start + end) / 2)))
        {
          if (exited || covered + end * length > CloseLeaderExitReach) return false;
        }
        else exited = true;
      }
      covered += length;
    }
    return exited;
  }

  private static bool PartsOverlap(PrintOutline a, PrintOutline b)
  {
    var common = RectangleF.Intersect(a.Bounds, b.Bounds);
    if (common.Width <= InkEpsilon || common.Height <= InkEpsilon) return false;
    bool Enters(PointF p, PrintOutline shape) => ContainsPoint(shape, p) && Distance(p, SnapToEdge(shape, p).Tip) > InkEpsilon;
    var center = new PointF(common.Left + common.Width / 2, common.Top + common.Height / 2);
    if (Enters(center, a) && Enters(center, b)) return true;
    for (int i = 0, j = a.Points.Length - 1; i < a.Points.Length; j = i++)
    {
      if (Enters(a.Points[i], b) || Enters(Between(a.Points[j], a.Points[i], 0.5f), b)) return true;
      if (!LineHitsBox(a.Points[j], a.Points[i], common)) continue;
      for (int k = 0, l = b.Points.Length - 1; k < b.Points.Length; l = k++)
        if (ProperCross(a.Points[j], a.Points[i], b.Points[l], b.Points[k])) return true;
    }
    for (int i = 0, j = b.Points.Length - 1; i < b.Points.Length; j = i++)
      if (Enters(b.Points[i], a) || Enters(Between(b.Points[j], b.Points[i], 0.5f), a)) return true;
    return false;
  }

  private static bool TouchesInk(PartDrawing part, RectangleF box)
  {
    if (part.Points.Any(box.Contains)) return true;
    foreach (var ink in part.Ink)
      foreach (var figure in ink.Figures)
      {
        var points = figure.Points;
        if (ink.Fill && points.Length > 2 && RectangleF.FromLTRB(points.Min(p => p.X), points.Min(p => p.Y),
            points.Max(p => p.X), points.Max(p => p.Y)).IntersectsWith(box)) return true;
        for (int i = 1; i < points.Length; i++)
          if (LineHitsBox(points[i - 1], points[i], box)) return true;
        if (figure.Closed && LineHitsBox(points[^1], points[0], box)) return true;
      }
    return false;
  }

  private static bool LineHitsBox(PointF a, PointF b, RectangleF box)
  {
    if (Math.Max(a.X, b.X) < box.Left || Math.Min(a.X, b.X) > box.Right ||
        Math.Max(a.Y, b.Y) < box.Top || Math.Min(a.Y, b.Y) > box.Bottom) return false;
    if (box.Contains(a) || box.Contains(b)) return true;
    static bool Crosses(float a0, float a1, float b0, float b1, float target, float low, float high)
    {
      if (a0 == a1 || target < Math.Min(a0, a1) || target > Math.Max(a0, a1)) return false;
      float other = b0 + (b1 - b0) * (target - a0) / (a1 - a0);
      return other >= low && other <= high;
    }
    return Crosses(a.X, b.X, a.Y, b.Y, box.Left, box.Top, box.Bottom) || Crosses(a.X, b.X, a.Y, b.Y, box.Right, box.Top, box.Bottom) ||
      Crosses(a.Y, b.Y, a.X, b.X, box.Top, box.Left, box.Right) || Crosses(a.Y, b.Y, a.X, b.X, box.Bottom, box.Left, box.Right);
  }

  private static void VisitSheetInk(PartDrawing[] drawings, Sheet sheet, bool showNotchLabels,
    Action<PointF[], bool, Color, float, bool> stroke, Action<IReadOnlyList<PointF[]>, Color> fill, Action<PointF, float, Color> dot)
  {
    for (int i = 0; i < drawings.Length; i++)
    {
      var part = drawings[i];
      var cell = sheet.Parts[i];
      PointF Project(PointF point) => new(cell.Left + (float)(sheet.Scale * point.X), cell.Top + (float)(sheet.Scale * point.Y));
      foreach (var ink in part.Ink)
      {
        List<PointF[]>? loops = ink.Fill ? new() : null;
        foreach (var figure in ink.Figures)
        {
          var path = Array.ConvertAll(figure.Points, Project);
          bool closed = figure.Closed && path.Length >= 3;
          if (closed && loops != null) loops.Add(path);
          else if (path.Length >= 2) stroke(path, closed, ink.Bold ? BoundaryInk : ink.DetailColor ?? PartInk,
            ink.Bold ? BoundaryStrokeWidth : StrokeWidth, false);
        }
        if (loops is {Count:>0}) fill(loops, PartInk);
      }
      foreach (var point in part.Points)
        dot(Project(point), PointRadius, PartInk);
    }
    // Keep the small endpoint dots visible over bold perimeters.
    if (showNotchLabels)
      foreach (var label in sheet.Labels)
        foreach (var leader in label.Leaders)
        {
          stroke(leader, false, LeaderInk, LeaderWidth, label.DashedLeaders);
          dot(leader[^1], LeaderTipRadius, LeaderInk);
        }
  }

  private static void RenderSheet(Graphics graphics, PartDrawing[] drawings, Sheet sheet, bool showNotchLabels = DefaultShowNotchLabels)
  {
    graphics.SmoothingMode = SmoothingMode.AntiAlias;
    using var pen = new Pen(PartInk, StrokeWidth) { LineJoin = LineJoin.Round };
    using var boundaryPen = new Pen(BoundaryInk, BoundaryStrokeWidth) { LineJoin = LineJoin.Round };
    using var leaderPen = new Pen(LeaderInk, LeaderWidth) { LineJoin = LineJoin.Round };
    using var dashedLeaderPen = new Pen(LeaderInk, LeaderWidth) { LineJoin = LineJoin.Round, DashStyle = DashStyle.Dash };
    using var partBrush = new SolidBrush(PartInk);
    using var leaderBrush = new SolidBrush(LeaderInk);
    VisitSheetInk(drawings, sheet, showNotchLabels,
      (points, closed, color, weight, dashed) =>
      {
        var stroke = weight == LeaderWidth ? dashed ? dashedLeaderPen : leaderPen : weight == BoundaryStrokeWidth ? boundaryPen : pen;
        if (stroke == pen && pen.Color != color) pen.Color = color;
        if (closed) graphics.DrawPolygon(stroke, points); else graphics.DrawLines(stroke, points);
      },
      (loops, _) =>
      {
        using var fill = new GraphicsPath(FillMode.Alternate);
        foreach (var loop in loops) fill.AddPolygon(loop);
        graphics.FillPath(partBrush, fill);
      },
      (point, radius, color) => graphics.FillEllipse(color == LeaderInk ? leaderBrush : partBrush,
        point.X - radius, point.Y - radius, radius * 2, radius * 2));
    if (!showNotchLabels) return;
    using var numberBrush = new SolidBrush(NumberInk);
    using var font = LabelFont(sheet.LabelPoints);
    using var compactFont = LabelFont(MinimumLabelPoints);
    using var labelFormat = PrintLabelFormat();
    using var stackedFormat = PrintLabelFormat(StringAlignment.Center);
    foreach (var label in sheet.Labels)
    {
      var box = label.Box;
      var saved = graphics.Save();
      graphics.TranslateTransform(label.Sideways ? box.Right : box.Left, box.Top);
      if (label.Sideways) graphics.RotateTransform(90);
      if (label.InkOrigin is {} start)
      {
        using var glyphs = new GraphicsPath();
        glyphs.AddString(label.Text, compactFont.FontFamily, (int)compactFont.Style, compactFont.Size, start, labelFormat);
        graphics.FillPath(numberBrush, glyphs);
      }
      else if (label.Stacked is {} text)
        graphics.DrawString(text, font, numberBrush, new PointF(box.Width / 2, 0), stackedFormat);
      else graphics.DrawString(label.Text, label.Compact ? compactFont : font, numberBrush, PointF.Empty, labelFormat);
      graphics.Restore(saved);
    }
  }

  private static IReadOnlyList<PointF[]> PrintLabelLoops(LabelPlacement label, Font font, StringFormat format)
  {
    using var glyphs = new GraphicsPath(FillMode.Alternate);
    var start = label.InkOrigin ?? (label.Stacked == null ? PointF.Empty : new PointF(label.Box.Width / 2, 0));
    glyphs.AddString(label.Stacked ?? label.Text, font.FontFamily, (int)font.Style, font.Size, start, format);
    if (glyphs.PointCount == 0) return [];
    using var placement = label.Sideways ? new Matrix(0, 1, -1, 0, label.Box.Right, label.Box.Top) :
      new Matrix(1, 0, 0, 1, label.Box.Left, label.Box.Top);
    glyphs.Flatten(placement, PrintGlyphFlatness);
    var points = glyphs.PathPoints;
    var loops = new List<PointF[]>();
    using var subpaths = new GraphicsPathIterator(glyphs);
    while (subpaths.NextSubpath(out int first, out int last, out bool closed) > 0)
      if (closed && last - first >= 2) loops.Add(points[first..(last + 1)]);
    return loops;
  }

  private sealed class PartsPrintPreview : Forms.Form
  {
    private readonly RhinoDoc _doc;
    private Guid[]? _selectedIds;
    private PartDrawing[] _parts = [];
    private readonly PaperPreview _preview = new() { Dock = Forms.DockStyle.Fill, BackColor = SystemColors.AppWorkspace };
    private readonly Forms.Label _status = new() { AutoSize = true };
    private readonly Forms.ProgressBar _layoutProgress = new()
    {
      AccessibleName = "Preview progress", Anchor = Forms.AnchorStyles.Right, Size = PreviewProgressSize,
      Style = Forms.ProgressBarStyle.Marquee, Visible = false,
    };
    private readonly Forms.Button _print = new() { Text = "Print", AutoSize = true };
    private readonly Forms.TableLayoutPanel _controls = new() { Dock = Forms.DockStyle.Fill, AutoSize = true, ColumnCount = 1, Padding = new Forms.Padding(8) };
    private readonly Forms.NumericUpDown _horizontal = SpacingInput(), _vertical = SpacingInput();
    private readonly Forms.NumericUpDown _seamGap = SpacingInput(DefaultSeamGapInches, MaximumSeamGapInches);
    private readonly Forms.ComboBox _printerPicker = PagePicker("Printer", PrinterPickerWidth);
    private readonly Forms.ComboBox _paperPicker = PagePicker("Paper size", PaperPickerWidth);
    private readonly Forms.ComboBox _orientationPicker = PagePicker("Orientation", OrientationPickerWidth);
    private readonly Forms.NumericUpDown _marginLeft = MarginInput("Left"), _marginRight = MarginInput("Right");
    private readonly Forms.NumericUpDown _marginTop = MarginInput("Top"), _marginBottom = MarginInput("Bottom");
    private readonly Forms.CheckBox _sideways = new() { Text = "Sideways if needed", Checked = DefaultSideways, AutoSize = true };
    private readonly Forms.CheckBox _showNotchLabels = new() { Text = "Notch labels", Checked = DefaultShowNotchLabels, AutoSize = true };
    private readonly Forms.Timer _selectionRefresh = new() { Interval = SelectionQuietMilliseconds };
    private Paper _paper;
    private Paper _portraitMedia = Media(FallbackPaperWidth, FallbackPaperHeight), _landscapeMedia = Media(FallbackPaperHeight, FallbackPaperWidth);
    private PrinterSettings? _printer;
    private bool _updatingPageSetup;
    private Sheet? _sheet;
    private bool _selectionPending;
    private string? _selectionMessage;
    private string? _layoutMessage;
    private string? _printMessage;
    private string? _pageSetupMessage;
    private CancellationTokenSource? _layoutRequest;
    private bool _nativePrinting;

    internal uint DocumentSerial => _doc.RuntimeSerialNumber;

    internal PartsPrintPreview(RhinoDoc doc)
    {
      _doc = doc;
      Text = "vPrint - Print Preview";
      StartPosition = Forms.FormStartPosition.CenterScreen;
      AutoScaleMode = Forms.AutoScaleMode.Dpi;
      ClientSize = DefaultPreviewSize;
      MinimumSize = MinimumPreviewSize;
      RestoreWindowBounds();
      ShowInTaskbar = true;
      var close = new Forms.Button { Text = "Close", AutoSize = true, DialogResult = Forms.DialogResult.Cancel };
      _paperPicker.DisplayMember = nameof(PaperSize.PaperName);
      _orientationPicker.Items.AddRange(["Auto", "Portrait", "Landscape"]);
      _orientationPicker.SelectedIndex = (int)DefaultPageOrientation;
      _controls.Controls.Add(CreatePageSetup(), 0, 0);
      _controls.Controls.Add(new ToolbarRow([_showNotchLabels], [FieldLabel("Seam gap (in)"), _seamGap],
        [FieldLabel("Label gap X (in)"), _horizontal], [FieldLabel("Label gap Y (in)"), _vertical], [_sideways]), 0, 1);
      _controls.Controls.Add(new ToolbarRow([_print], [close]), 0, 2);
      var layout = new Forms.TableLayoutPanel { Dock = Forms.DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
      // Auto-sized setup controls must wrap without widening the preview past the visible window.
      layout.ColumnStyles.Add(new(Forms.SizeType.Percent, 100));
      layout.RowStyles.Add(new(Forms.SizeType.Percent, 100));
      layout.RowStyles.Add(new(Forms.SizeType.AutoSize));
      layout.RowStyles.Add(new(Forms.SizeType.AutoSize));
      layout.Controls.Add(_preview, 0, 0);
      layout.Controls.Add(_controls, 0, 1);
      layout.Controls.Add(CreateStatusRow(_status, _layoutProgress), 0, 2);
      Controls.Add(layout);
      CancelButton = close;
      close.Click += (_, _) => Close();
      _preview.Paint += (_, e) => PaintPage(e.Graphics);
      _horizontal.ValueChanged += (_, _) => RefreshSheet();
      _vertical.ValueChanged += (_, _) => RefreshSheet();
      _seamGap.ValueChanged += (_, _) => RefreshSheet();
      _sideways.CheckedChanged += (_, _) => RefreshSheet();
      _showNotchLabels.CheckedChanged += (_, _) =>
      {
        UpdateEnabledControls();
        UpdateStatus();
        _preview.Invalidate();
      };
      _printerPicker.SelectedIndexChanged += (_, _) =>
      {
        if (_updatingPageSetup) return;
        UpdatePrinter();
        RefreshSheet();
      };
      _paperPicker.SelectedIndexChanged += (_, _) =>
      {
        if (_updatingPageSetup) return;
        UpdateMedia();
        RefreshSheet();
      };
      _orientationPicker.SelectedIndexChanged += (_, _) => RefreshSheet();
      foreach (var margin in new[] {_marginLeft, _marginRight, _marginTop, _marginBottom})
        margin.ValueChanged += (_, _) => RefreshSheet();
      _print.Click += (_, _) => PrintPage();
      Shown += (_, _) =>
      {
        LoadPrinters();
        SynchronizeSelection();
      };
      FormClosed += (_, _) => SaveWindowBounds();
      RhinoDoc.SelectObjects += SelectionChanged;
      RhinoDoc.DeselectObjects += SelectionChanged;
      RhinoDoc.DeselectAllObjects += SelectionChanged;
      RhinoDoc.ActiveDocumentChanged += ActiveDocumentChanged;
      RhinoDoc.CloseDocument += DocumentClosing;
      _selectionRefresh.Tick += UpdateSelectionWhenReady;
      RhinoApp.Closing += ApplicationClosing;
    }

    private static Forms.Control CreateStatusRow(Forms.Label status, Forms.ProgressBar progress)
    {
      var row = new Forms.TableLayoutPanel { Dock = Forms.DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1,
        Margin = Forms.Padding.Empty };
      row.ColumnStyles.Add(new(Forms.SizeType.Percent, 100));
      row.ColumnStyles.Add(new(Forms.SizeType.AutoSize));
      status.Margin = new Forms.Padding(10, 5, 10, 7);
      progress.Margin = new Forms.Padding(0, 5, 10, 7);
      row.Controls.Add(status, 0, 0);
      row.Controls.Add(progress, 1, 0);
      void FitStatus()
      {
        int reserved = progress.Visible ? progress.Width + progress.Margin.Horizontal : 0;
        status.MaximumSize = new Size(Math.Max(1, row.ClientSize.Width - status.Margin.Horizontal - reserved), 0);
      }
      row.SizeChanged += (_, _) => FitStatus();
      progress.VisibleChanged += (_, _) => FitStatus();
      return row;
    }

    private void RestoreWindowBounds()
    {
      var value = ToolsOptionStore.Read(nameof(vPrint), section =>
        ToolsOptionStore.TryGetString(section, WindowBoundsKey, out var saved) ? saved : "");
      var fields = value.Split(',');
      if (fields.Length != 4 ||
          !int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
          !int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
          !int.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int width) ||
          !int.TryParse(fields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int height) || width <= 0 || height <= 0)
        return;

      var savedBounds = new Rectangle(x, y, width, height);
      var workArea = Forms.Screen.FromRectangle(savedBounds).WorkingArea;
      if (workArea.Width <= 0 || workArea.Height <= 0) return;
      StartPosition = Forms.FormStartPosition.Manual;
      Bounds = FitWindowBounds(savedBounds, workArea, MinimumSize);
    }

    private static Rectangle FitWindowBounds(Rectangle bounds, Rectangle workArea, Size minimum)
    {
      int width = Math.Min(Math.Max(bounds.Width, minimum.Width), workArea.Width);
      int height = Math.Min(Math.Max(bounds.Height, minimum.Height), workArea.Height);
      return new(Math.Clamp(bounds.X, workArea.Left, workArea.Right - width),
        Math.Clamp(bounds.Y, workArea.Top, workArea.Bottom - height), width, height);
    }

    private void SaveWindowBounds()
    {
      var bounds = WindowState == Forms.FormWindowState.Normal ? Bounds : RestoreBounds;
      if (bounds.Width <= 0 || bounds.Height <= 0) return;
      ToolsOptionStore.Update(nameof(vPrint), section =>
        section[WindowBoundsKey] = FormattableString.Invariant($"{bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}"));
    }

    protected override void Dispose(bool disposing)
    {
      if (disposing)
      {
        RhinoDoc.SelectObjects -= SelectionChanged;
        RhinoDoc.DeselectObjects -= SelectionChanged;
        RhinoDoc.DeselectAllObjects -= SelectionChanged;
        RhinoDoc.ActiveDocumentChanged -= ActiveDocumentChanged;
        RhinoDoc.CloseDocument -= DocumentClosing;
        _selectionRefresh.Dispose();
        RhinoApp.Closing -= ApplicationClosing;
        CancelLayout();
      }
      base.Dispose(disposing);
    }

    internal void BringForward()
    {
      if (WindowState == Forms.FormWindowState.Minimized) WindowState = Forms.FormWindowState.Normal;
      BringToFront();
      Activate();
    }

    private bool IsActiveDrawing => RhinoDoc.ActiveDoc?.RuntimeSerialNumber == DocumentSerial;

    private void ActiveDocumentChanged(object? sender, EventArgs e)
    {
      if (IsActiveDrawing) SelectionChanged(sender, e);
      else _selectionRefresh.Stop();
      UpdateEnabledControls();
    }

    private void DocumentClosing(object? sender, DocumentEventArgs e)
    {
      if (e.Document.RuntimeSerialNumber == DocumentSerial) Close();
    }

    private void ApplicationClosing(object? sender, EventArgs e) => Close();

    private void SelectionChanged(object? sender, EventArgs e)
    {
      if (_nativePrinting || !IsActiveDrawing) return;
      _selectionPending = true;
      _selectionRefresh.Stop();
      _selectionRefresh.Start();
    }

    private void UpdateSelectionWhenReady(object? sender, EventArgs e)
    {
      if (!_selectionPending || !IsActiveDrawing) { _selectionRefresh.Stop(); return; }
      if (RhinoApp.InCommand != 0 || _doc.InCommand(false) != 0 || Rhino.Input.RhinoGet.InGet(_doc)) return;
      SynchronizeSelection();
    }

    private void SynchronizeSelection()
    {
      _selectionRefresh.Stop();
      _selectionPending = false;
      var ids = SelectedPrintObjects(_doc);
      if (_selectedIds != null && _selectedIds.SequenceEqual(ids)) { UpdateEnabledControls(); return; }
      _selectedIds = ids;
      _selectionMessage = TryCaptureSelection(_doc, ids, out var parts, out var message) ? null : message;
      _parts = parts;
      Log.Write(nameof(vPrint), "Selection objects={0}, captured parts={1}, notch captions={2}, copied captions={3}",
        ids.Length, _parts.Length, _parts.Sum(part => part.Labels.Length),
        _parts.Sum(part => part.Labels.Count(label => label.CopiedMember != Guid.Empty)));
      RefreshSheet();
    }

    private void UpdateEnabledControls()
    {
      _horizontal.Enabled = _vertical.Enabled = _sideways.Enabled = _showNotchLabels.Checked;
      _print.Enabled = !_nativePrinting && IsActiveDrawing && !_selectionPending && _sheet != null && _printer != null;
    }

    private Forms.GroupBox CreatePageSetup()
    {
      var rows = new Forms.TableLayoutPanel { Dock = Forms.DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
      rows.Controls.Add(new ToolbarRow([FieldLabel("Printer"), _printerPicker], [FieldLabel("Paper"), _paperPicker],
        [FieldLabel("Orientation"), _orientationPicker]), 0, 0);
      rows.Controls.Add(new ToolbarRow([FieldLabel("Margins (in)"), FieldLabel("Left"), _marginLeft],
        [FieldLabel("Right"), _marginRight], [FieldLabel("Top"), _marginTop], [FieldLabel("Bottom"), _marginBottom]), 0, 1);
      var group = new Forms.GroupBox { Text = "Page Setup", AutoSize = true, Dock = Forms.DockStyle.Fill };
      group.Controls.Add(rows);
      return group;
    }

    private void LoadPrinters()
    {
      _updatingPageSetup = true;
      try
      {
        var names = PrinterSettings.InstalledPrinters.Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase)
          .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        _printerPicker.Items.AddRange(names);
        if (names.Length > 0)
        {
          string defaultName = new PrinterSettings().PrinterName;
          int selected = Array.FindIndex(names, name => string.Equals(name, defaultName, StringComparison.OrdinalIgnoreCase));
          _printerPicker.SelectedIndex = Math.Max(0, selected);
        }
      }
      catch (Exception error) { Log.Write(nameof(vPrint), "Could not list printers: {0}", error); }
      finally
      {
        if (_printerPicker.Items.Count > 0 && _printerPicker.SelectedIndex < 0) _printerPicker.SelectedIndex = 0;
        _updatingPageSetup = false;
      }
      _printerPicker.Enabled = _printerPicker.Items.Count > 0;
      UpdatePrinter();
    }

    private void UpdatePrinter()
    {
      var previous = _paperPicker.SelectedItem as PaperSize;
      var fallback = new PaperSize(FallbackPaperName, FallbackPaperWidth, FallbackPaperHeight);
      var defaultPaper = fallback;
      PaperSize[] papers = [fallback];
      _printer = null;
      try
      {
        if (_printerPicker.SelectedItem is string name)
        {
          var printer = new PrinterSettings { PrinterName = name };
          if (printer.IsValid)
          {
            var defaults = printer.DefaultPageSettings;
            var supported = printer.PaperSizes.Cast<PaperSize>().Where(size => size.Width > 0 && size.Height > 0).ToArray();
            var defaultSize = defaults.PaperSize;
            if (defaultSize.Width > 0 && defaultSize.Height > 0) defaultPaper = defaultSize;
            papers = supported.Length == 0 ? [defaultPaper] : supported;
            _printer = printer;
          }
        }
      }
      catch (Exception error) { Log.Write(nameof(vPrint), "Could not read printer paper sizes: {0}", error); }

      _updatingPageSetup = true;
      try
      {
        _paperPicker.Items.Clear();
        _paperPicker.Items.AddRange(papers);
        int index = FindPaper(papers, previous);
        if (index < 0) index = FindPaper(papers, defaultPaper);
        _paperPicker.SelectedIndex = Math.Max(0, index);
      }
      finally { _updatingPageSetup = false; }
      UpdateMedia();
    }

    private static int FindPaper(PaperSize[] available, PaperSize? wanted)
    {
      if (wanted == null) return -1;
      bool SameSize(PaperSize size) => size.Width == wanted.Width && size.Height == wanted.Height;
      int index = Array.FindIndex(available, size => SameSize(size) && size.RawKind == wanted.RawKind &&
        string.Equals(size.PaperName, wanted.PaperName, StringComparison.OrdinalIgnoreCase));
      return index >= 0 ? index : Array.FindIndex(available, SameSize);
    }

    private void UpdateMedia()
    {
      var size = _paperPicker.SelectedItem as PaperSize ?? new PaperSize(FallbackPaperName, FallbackPaperWidth, FallbackPaperHeight);
      _portraitMedia = Media(size.Width, size.Height);
      _landscapeMedia = Media(size.Height, size.Width);
      _pageSetupMessage = null;
      if (_printer == null) return;
      try
      {
        var page = new PageSettings(_printer) { PaperSize = size, Landscape = false };
        _portraitMedia = Media(size.Width, size.Height, page.PrintableArea);
        page.Landscape = true;
        _landscapeMedia = Media(size.Height, size.Width, page.PrintableArea);
      }
      catch (Exception error)
      {
        _pageSetupMessage = "Printer margins unavailable";
        Log.Write(nameof(vPrint), "Could not read printer margins: {0}", error);
      }
    }

    private sealed class ToolbarRow : Forms.Panel
    {
      private readonly Forms.Control[][] _groups;

      internal ToolbarRow(params Forms.Control[][] groups)
      {
        _groups = groups;
        Dock = Forms.DockStyle.Fill;
        Margin = Forms.Padding.Empty;
        AutoSize = true;
        Controls.AddRange(groups.SelectMany(group => group).ToArray());
      }

      public override Size GetPreferredSize(Size proposedSize) => Arrange(proposedSize.Width, position:false);

      protected override void OnLayout(Forms.LayoutEventArgs args)
      {
        base.OnLayout(args);
        Arrange(ClientSize.Width, position:true);
      }

      private Size Arrange(int availableWidth, bool position)
      {
        if (_groups == null) return Size.Empty;
        var row = new List<(Forms.Control Control, Size Size)>();
        int x = 0, y = 0, rowHeight = 0, preferredWidth = 0;
        foreach (var group in _groups)
        {
          var items = group.Select(control => (Control:control, Size:control.AutoSize ? control.GetPreferredSize(Size.Empty) : control.Size)).ToArray();
          int groupWidth = items.Sum(item => item.Size.Width + item.Control.Margin.Horizontal);
          if (x > 0 && availableWidth > 0 && x + groupWidth > availableWidth) FinishRow();
          row.AddRange(items);
          x += groupWidth;
          rowHeight = Math.Max(rowHeight, items.Max(item => item.Size.Height + item.Control.Margin.Vertical));
        }
        FinishRow();
        return new Size(preferredWidth, y);

        void FinishRow()
        {
          if (position)
          {
            int left = 0;
            foreach (var (control, size) in row)
            {
              var margin = control.Margin;
              var bounds = new Rectangle(left + margin.Left, y + (rowHeight - size.Height - margin.Vertical) / 2 + margin.Top, size.Width, size.Height);
              if (control.Bounds != bounds) control.Bounds = bounds;
              left += size.Width + margin.Horizontal;
            }
          }
          preferredWidth = Math.Max(preferredWidth, x);
          y += rowHeight;
          x = rowHeight = 0;
          row.Clear();
        }
      }
    }

    private static Forms.Label FieldLabel(string text) => new() { Text = text, AutoSize = true, Margin = new Forms.Padding(3) };
    private static Forms.ComboBox PagePicker(string name, int width) => new()
    {
      AccessibleName = name, DropDownStyle = Forms.ComboBoxStyle.DropDownList, Width = width
    };
    private static Forms.NumericUpDown MarginInput(string edge) => new()
    {
      AccessibleName = edge + " margin (inches)", Minimum = 0, Maximum = MaximumPageMarginInches, Increment = PageMarginStepInches,
      Value = DefaultPageMargin / (decimal)PaperUnitsPerInch, AutoSize = false, DecimalPlaces = 2, Width = 68
    };
    private static Forms.NumericUpDown SpacingInput(decimal value = DefaultSpacingInches, decimal maximum = MaximumSpacingInches) => new()
    {
      Minimum = 0, Maximum = maximum, Increment = SpacingIncrementInches, Value = value,
      AutoSize = false, DecimalPlaces = 2, Width = 68
    };

    private static Paper Media(float width, float height, RectangleF? printable = null)
    {
      var page = new RectangleF(0, 0, width, height);
      return new(width, height, printable is {Width:>0, Height:>0} area ? RectangleF.Intersect(page, area) : page);
    }

    private static Paper ApplyMargins(Paper media, float left, float right, float top, float bottom)
    {
      var intended = new RectangleF(left, top, Math.Max(0, media.Width - left - right), Math.Max(0, media.Height - top - bottom));
      return media with {Area = RectangleF.Intersect(intended, media.Area)};
    }

    private LayoutInput LayoutSnapshot() => new(_parts, _doc.ModelAbsoluteTolerance, (float)_horizontal.Value * PaperUnitsPerInch,
      (float)_vertical.Value * PaperUnitsPerInch, _sideways.Checked, (float)_seamGap.Value * PaperUnitsPerInch);

    private static Sheet? BuildSheet(Paper paper, LayoutInput input, CancellationToken cancellation = default)
    {
      using var bitmap = new Bitmap(1, 1);
      using var measure = Graphics.FromImage(bitmap);
      measure.PageUnit = GraphicsUnit.Pixel;
      return FitSheet(measure, input.Parts, paper.Area, input.GapX, input.GapY, input.Sideways, input.SeamGap, input.ModelTolerance, cancellation);
    }

    private void RefreshSheet()
    {
      CancelLayout();
      _sheet = null;
      _layoutMessage = null;
      _printMessage = null;
      var orientation = (PageOrientation)_orientationPicker.SelectedIndex;
      Paper WithMargins(Paper page) => ApplyMargins(page, (float)_marginLeft.Value * PaperUnitsPerInch,
        (float)_marginRight.Value * PaperUnitsPerInch, (float)_marginTop.Value * PaperUnitsPerInch, (float)_marginBottom.Value * PaperUnitsPerInch);
      var paper = ChoosePaper(orientation, WithMargins(_portraitMedia), WithMargins(_landscapeMedia), _parts);
      SetPaper(paper);
      if (_parts.Length > 0)
      {
        var request = new CancellationTokenSource();
        _layoutRequest = request;
        _ = PrepareSheet(LayoutSnapshot(), paper, request);
      }
      UpdateEnabledControls();
      UpdateStatus();
      _preview.Invalidate();
    }

    private void CancelLayout()
    {
      if (_layoutRequest is not {} request) return;
      _layoutRequest = null;
      request.Cancel();
      request.Dispose();
    }

    private async Task PrepareSheet(LayoutInput input, Paper paper, CancellationTokenSource request)
    {
      var token = request.Token;
      try
      {
        var sheet = await Task.Run(() => BuildSheet(paper, input, token), token).ConfigureAwait(false);
        Complete(() =>
        {
          _sheet = sheet;
          if (sheet != null)
            Log.Write(nameof(vPrint), "Layout labels={0}, shared pairs={1}, dashed={2}, unplaced={3}", sheet.Labels.Length,
              sheet.Labels.GroupBy(item => item.Match).Count(group => group.Key is {} match && match.First != match.Second && group.Count() == 1),
              sheet.Labels.Count(item => item.DashedLeaders), sheet.MissingLabels);
        });
      }
      catch (OperationCanceledException) when (token.IsCancellationRequested) { }
      catch (Exception error)
      {
        Log.Write(nameof(vPrint), "Print layout failed: {0}", error);
        Complete(() => _layoutMessage = "Could not lay out the selected parts.");
      }

      void Complete(Action apply)
      {
        if (IsDisposed || token.IsCancellationRequested) return;
        try
        {
          BeginInvoke((Action)(() =>
          {
            if (IsDisposed || !ReferenceEquals(_layoutRequest, request)) return;
            _layoutRequest = null;
            request.Dispose();
            apply();
            UpdateEnabledControls();
            UpdateStatus();
            _preview.Invalidate();
          }));
        }
        catch (InvalidOperationException) when (IsDisposed || Disposing) { }
      }
    }

    private void UpdateStatus()
    {
      _layoutProgress.Visible = _layoutRequest != null;
      if (_printMessage is {} printMessage)
      {
        _status.Text = printMessage;
        return;
      }
      if ((_selectionMessage ?? _layoutMessage) is {} error)
      {
        _status.Text = error;
        return;
      }
      _status.Text = _layoutRequest != null ? "Preparing preview..."
        : _parts.Length == 0 ? "No parts selected"
        : _paper.Area.Width <= 0 || _paper.Area.Height <= 0 ? "The margins leave no printable area."
        : _sheet == null ? "Choose larger paper or reduce spacing to fit on one sheet."
        : $"1 sheet  |  {CountText.Format(_parts.Length, "part")}  |  {_paper.Width / PaperUnitsPerInch:0.##} x {_paper.Height / PaperUnitsPerInch:0.##} in";
      if (_sheet != null) _status.Text += "  |  " + (_printer?.PrinterName ?? "No printer available");
      if (_pageSetupMessage != null) _status.Text += "  |  " + _pageSetupMessage;
      if (_sheet == null || !_showNotchLabels.Checked) return;
      if (_sheet.MissingLabels > 0)
      {
        var names = _sheet.MissingCaptionNames ?? [];
        _status.Text += $"  |  Could not place {CountText.Format(_sheet.MissingLabels, "seam label")}";
        if (names.Length > 0) _status.Text += ": " + string.Join(", ", names.Take(UnplacedCaptionStatusLimit)) +
          (names.Length > UnplacedCaptionStatusLimit ? ", ..." : "");
      }
      else if (!_parts.Any(part => part.Labels.Length != 0))
        _status.Text += "  |  No notch labels";
    }

    private void SetPaper(Paper paper)
    {
      _paper = paper;
      _preview.SetPaperSize(new SizeF(paper.Width, paper.Height));
    }

    private void PaintPage(Graphics graphics)
    {
      var page = _preview.PageBounds;
      if (page.IsEmpty) return;
      float scale = page.Width / _paper.Width;
      var state = graphics.Save();
      graphics.TranslateTransform(page.Left, page.Top);
      graphics.ScaleTransform(scale, scale);
      graphics.FillRectangle(Brushes.White, 0, 0, _paper.Width, _paper.Height);
      if (_sheet is {} sheet) RenderSheet(graphics, _parts, sheet, _showNotchLabels.Checked);
      graphics.Restore(state);
    }

    private void PrintPage()
    {
      if (_nativePrinting || !SelectionReadyForPrint() || _sheet is not {} sheet) return;
      var printer = _printer;
      if (printer == null || !printer.IsValid)
      {
        _printMessage = "The selected printer is unavailable. Choose another printer.";
        UpdateStatus();
        return;
      }
      bool sent = false;
      _nativePrinting = true;
      Enabled = false;
      string printerName = printer.PrinterName;
      _printMessage = "Sending sheet to " + printerName + "...";
      UpdateStatus();
      _status.Update();
      try
      {
        int dpi = printer.DefaultPageSettings.PrinterResolution.X;
        if (!PrintInRhino(_doc, _paper, _parts, sheet, _showNotchLabels.Checked, printerName, dpi > 0 ? dpi : DefaultPrintDpi))
          throw new InvalidOperationException("Rhino could not send the sheet to " + printerName + ".");
        sent = true;
      }
      catch (Exception error) { ReportPrintError("Print failed", error); }
      finally
      {
        _nativePrinting = false;
        if (!IsDisposed)
        {
          Enabled = true;
          if (sent) Close();
          else
          {
            if (IsActiveDrawing) SynchronizeSelection();
            else UpdateEnabledControls();
            UpdateStatus();
          }
        }
      }
    }

    private bool SelectionReadyForPrint()
    {
      if (!IsActiveDrawing || RhinoApp.InCommand != 0 || _doc.InCommand(false) != 0 || Rhino.Input.RhinoGet.InGet(_doc)) return false;
      SynchronizeSelection();
      return _sheet != null;
    }

    private void ReportPrintError(string action, Exception error)
    {
      Log.Write(nameof(vPrint), "{0}: {1}", action, error);
      _printMessage = action + ": " + error.Message;
      if (!IsDisposed) UpdateStatus();
    }
  }

  private static bool PrintInRhino(RhinoDoc doc, Paper paper, PartDrawing[] drawings, Sheet sheet, bool showNotchLabels,
    string printerName, double dpi)
  {
    if (doc.IsReadOnly) throw new InvalidOperationException("Rhino cannot create a temporary print layout in a read-only drawing.");
    uint documentSerial = doc.RuntimeSerialNumber;
    var previousView = doc.Views.ActiveView?.MainViewport.Id ?? Guid.Empty;
    var selection = doc.Objects.GetSelectedObjects(true, false)
      .Select(obj => (obj.Id, Whole:obj.IsSelected(false), SubObjects:obj.GetSelectedSubObjects())).ToArray();
    bool modified = doc.Modified, undo = doc.UndoRecordingEnabled;
    var added = new List<Guid>();
    int temporaryPattern = -1;
    Guid pageId = Guid.Empty;
    string name = PrintLayoutName;
    for (int index = 2; doc.Views.Find(name, false) != null; index++) name = $"{PrintLayoutName} {index}";
    double units = RhinoMath.UnitScale(UnitSystem.Inches, doc.PageUnitSystem) / PaperUnitsPerInch;
    if (!double.IsFinite(units) || units <= 0) throw new InvalidOperationException("The drawing's page units cannot be converted to inches.");
    double width = paper.Width * units, height = paper.Height * units;

    try
    {
      doc.UndoRecordingEnabled = false;
      var page = doc.Views.AddPageView(name, width, height) ?? throw new InvalidOperationException("Rhino could not create a print layout.");
      pageId = page.MainViewport.Id;
      if (Math.Abs(page.PageWidth / units - paper.Width) > InkEpsilon) page.PageWidth = width;
      if (Math.Abs(page.PageHeight / units - paper.Height) > InkEpsilon) page.PageHeight = height;
      if (Math.Abs(page.PageWidth / units - paper.Width) > InkEpsilon || Math.Abs(page.PageHeight / units - paper.Height) > InkEpsilon)
        throw new InvalidOperationException("Rhino could not apply the vPrint paper size to the layout.");
      AddPrintInk(doc, pageId, paper.Height, units, drawings, sheet, showNotchLabels, added, pattern => temporaryPattern = pattern);
      if (added.Count == 0) throw new InvalidOperationException("The vPrint sheet has no printable objects.");
      doc.Views.ActiveView = page;
      page.SetPageAsActive();
      doc.Modified = modified;
      doc.UndoRecordingEnabled = undo;
      doc.Views.Redraw();

      using var settings = new ViewCaptureSettings(page, dpi)
      {
        OutputColor = ViewCaptureSettings.ColorMode.PrintColor, UsePrintWidths = true, DrawSelectedObjectsOnly = false,
        RasterMode = false, DrawGrid = false, DrawAxis = false, DrawMargins = false
      };
      try { return settings.IsValid && ViewCapture.SendToPrinter(printerName, [settings], 1); }
      finally { if (RhinoDoc.FromRuntimeSerialNumber(documentSerial) is {IsClosing:false} open) modified = open.Modified; }
    }
    finally
    {
      if (RhinoDoc.FromRuntimeSerialNumber(documentSerial) is {IsClosing:false} open)
      {
        bool clean = true;
        open.UndoRecordingEnabled = false;
        try
        {
          // Only remove objects and the view created for this print; no Undo or global printer changes are needed.
          foreach (var id in added)
            if (open.Objects.FindId(id) is {} obj && !open.Objects.Purge(obj)) clean = false;
          if (temporaryPattern >= 0 && !open.HatchPatterns.Delete(temporaryPattern, true)) clean = false;
          if (previousView != Guid.Empty && open.Views.Find(previousView) is {} previous) open.Views.ActiveView = previous;
          if (pageId != Guid.Empty && open.Views.Find(pageId) is {} page && !page.Close()) clean = false;
          foreach (var entry in selection)
          {
            if (open.Objects.FindId(entry.Id) is not {} obj) continue;
            if (entry.Whole > 0 && obj.IsSelected(false) == 0)
              obj.Select(true, true, persistentSelect:entry.Whole == 2, ignoreGripsState:false, ignoreLayerLocking:false, ignoreLayerVisibility:false);
            if (entry.SubObjects == null) continue;
            foreach (var part in entry.SubObjects)
              if (!obj.IsSubObjectSelected(part)) obj.SelectSubObject(part, true, true);
          }
        }
        catch { clean = false; throw; }
        finally
        {
          open.UndoRecordingEnabled = undo;
          if (clean) open.Modified = modified;
          else Log.Write(nameof(vPrint), "Could not fully remove temporary print layout {0}.", name);
          open.Views.Redraw();
        }
        if (!clean) RhinoApp.WriteLine("vPrint: Rhino could not fully remove the temporary print layout " + name + ".");
      }
    }
  }

  private static void AddPrintInk(RhinoDoc doc, Guid pageId, float paperHeight, double units, PartDrawing[] drawings, Sheet sheet,
    bool showNotchLabels, ICollection<Guid> added, Action<int> trackPattern)
  {
    using var attributes = new ObjectAttributes
    {
      Space = ActiveSpace.PageSpace, ViewportId = pageId, LayerIndex = doc.Layers.CurrentLayerIndex,
      ColorSource = ObjectColorSource.ColorFromObject, PlotColorSource = ObjectPlotColorSource.PlotColorFromObject,
      PlotWeightSource = ObjectPlotWeightSource.PlotWeightFromObject, LinetypeSource = ObjectLinetypeSource.LinetypeFromObject
    };
    using var solid = HatchPattern.Defaults.Solid;
    double tolerance = InkEpsilon * units;
    int? fillIndex = null;
    int fallbackFills = 0;

    VisitSheetInk(drawings, sheet, showNotchLabels, Stroke, Fill, Dot);
    if (showNotchLabels)
    {
      using var font = LabelFont(sheet.LabelPoints);
      using var compact = LabelFont(MinimumLabelPoints);
      using var lineFormat = PrintLabelFormat();
      using var stackedFormat = PrintLabelFormat(StringAlignment.Center);
      foreach (var label in sheet.Labels)
        Fill(PrintLabelLoops(label, label.Compact ? compact : font, label.Stacked == null ? lineFormat : stackedFormat), NumberInk);
    }
    if (fallbackFills > 0) Log.Write(nameof(vPrint), "Printed {0} rejected fills as thin outlines.", fallbackFills);

    Point3d OnPage(PointF point) => new(point.X * units, (paperHeight - point.Y) * units, 0);
    void SetInk(Color color, float weight)
    {
      attributes.ObjectColor = attributes.PlotColor = color;
      attributes.PlotWeight = weight * MillimetersPerInch / PaperUnitsPerInch;
    }
    void Add(Guid id, string kind)
    {
      if (id == Guid.Empty) throw new InvalidOperationException($"Rhino rejected {kind} on the print layout.");
      added.Add(id);
    }
    PolylineCurve? CurveOnPage(IReadOnlyList<PointF> points, bool closed)
    {
      var converted = new List<Point3d>(points.Count + (closed ? 1 : 0));
      foreach (var point in points)
      {
        var projected = OnPage(point);
        if (converted.Count == 0 || converted[^1].DistanceTo(projected) > tolerance) converted.Add(projected);
      }
      if (converted.Count < (closed ? 3 : 2)) return null;
      if (closed)
      {
        if (converted[^1].DistanceTo(converted[0]) <= tolerance) converted[^1] = converted[0];
        else converted.Add(converted[0]);
        if (converted.Count < 4) return null;
      }
      return new PolylineCurve(converted);
    }
    void Stroke(PointF[] points, bool closed, Color color, float weight, bool dashed)
    {
      SetInk(color, weight);
      if (dashed)
      {
        foreach (var dash in PrintLeaderDashes(points)) AddStroke(dash, false);
      }
      else AddStroke(points, closed);
    }
    void AddStroke(PointF[] points, bool closed)
    {
      using var curve = CurveOnPage(points, closed);
      if (curve != null) Add(doc.Objects.AddCurve(curve, attributes), "a stroke");
    }
    void Fill(IReadOnlyList<PointF[]> loops, Color color)
    {
      SetInk(color, 0);
      var curves = loops.Select(loop => CurveOnPage(loop, true)).OfType<Curve>().ToArray();
      try { AddFill(curves); }
      finally { foreach (var curve in curves) curve.Dispose(); }
    }
    void Dot(PointF point, float radius, Color color)
    {
      SetInk(color, 0);
      using var circle = new Circle(OnPage(point), radius * units).ToNurbsCurve();
      AddFill([circle]);
    }
    void AddFill(Curve[] curves)
    {
      if (curves.Length == 0) return;
      fillIndex ??= RegisteredFillIndex();
      var hatches = fillIndex < 0 ? [] : Hatch.Create(curves, fillIndex.Value, 0, 1, tolerance) ?? [];
      var created = new List<Guid>();
      try
      {
        foreach (var hatch in hatches)
        {
          var id = doc.Objects.AddHatch(hatch, attributes);
          if (id == Guid.Empty) break;
          created.Add(id);
          added.Add(id);
        }
        if (hatches.Length > 0 && created.Count == hatches.Length) return;
        foreach (var id in created)
          if (doc.Objects.FindId(id) is {} obj && doc.Objects.Purge(obj)) added.Remove(id);

        // Rhino can reject tiny dots and touching contours. Preserve the mark without requiring a hatch.
        fallbackFills++;
        attributes.PlotWeight = FillFallbackWeight * MillimetersPerInch / PaperUnitsPerInch;
        foreach (var curve in curves) Add(doc.Objects.AddCurve(curve, attributes), "a fill outline");
      }
      finally { foreach (var hatch in hatches) hatch.Dispose(); }
    }

    int RegisteredFillIndex()
    {
      if (doc.HatchPatterns.FindName(solid.Name) is {Index:>= 0, FillType:HatchPatternFillType.Solid} existing) return existing.Index;
      using var pattern = new HatchPattern {Name = $"{PrintLayoutName} fill {Guid.NewGuid():N}", FillType = HatchPatternFillType.Solid};
      int index = doc.HatchPatterns.Add(pattern);
      if (index >= 0) trackPattern(index);
      return index;
    }
  }

  private static IEnumerable<PointF[]> PrintLeaderDashes(PointF[] points)
  {
    bool drawing = true;
    float remaining = LeaderDashLength;
    var dash = new List<PointF> {points[0]};
    for (int i = 1; i < points.Length; i++)
    {
      var a = points[i - 1]; var b = points[i];
      float length = Distance(a, b);
      if (length <= InkEpsilon) continue;
      float offset = 0;
      while (offset + remaining <= length)
      {
        offset += remaining;
        var end = Between(a, b, offset / length);
        if (drawing)
        {
          dash.Add(end);
          yield return dash.ToArray();
          dash.Clear();
        }
        else dash.Add(end);
        drawing = !drawing;
        remaining = drawing ? LeaderDashLength : LeaderDashGap;
      }
      remaining -= length - offset;
      if (drawing && dash[^1] != b) dash.Add(b);
    }
    if (dash.Count > 1) yield return dash.ToArray();
  }

  private sealed class PreviewCamera
  {
    private float _zoom = PreviewFitZoom;
    private PointF _pan;
    internal SizeF Size { get; private set; }
    internal bool IsZoomed => _zoom > PreviewFitZoom;

    internal void SetPaper(SizeF size)
    {
      if (size == Size) return;
      Size = size;
      Reset();
    }

    internal void Reset()
    {
      _zoom = PreviewFitZoom;
      _pan = PointF.Empty;
    }

    internal RectangleF Bounds(Size viewport)
    {
      if (Size.Width <= 0 || Size.Height <= 0) return RectangleF.Empty;
      float availableWidth = viewport.Width - 2 * PreviewPadding, availableHeight = viewport.Height - 2 * PreviewPadding;
      float scale = Math.Min(availableWidth / Size.Width, availableHeight / Size.Height) * _zoom;
      if (scale <= 0) return RectangleF.Empty;
      float width = Size.Width * scale, height = Size.Height * scale;
      float limitX = Math.Max(0, (width - availableWidth) / 2), limitY = Math.Max(0, (height - availableHeight) / 2);
      return new((viewport.Width - width) / 2 + Math.Clamp(_pan.X, -limitX, limitX),
        (viewport.Height - height) / 2 + Math.Clamp(_pan.Y, -limitY, limitY), width, height);
    }

    internal bool Wheel(Size viewport, Point anchor, int delta)
    {
      var old = Bounds(viewport);
      float next = (float)Math.Clamp(_zoom * Math.Pow(PreviewWheelZoomStep, (double)delta / PreviewWheelDetent), PreviewFitZoom, PreviewMaxZoom);
      if (old.IsEmpty || next == _zoom) return false;
      if (next == PreviewFitZoom) { Reset(); return true; }

      float ratio = next / _zoom;
      _zoom = next;
      var origin = new PointF(anchor.X - (anchor.X - old.Left) * ratio, anchor.Y - (anchor.Y - old.Top) * ratio);
      _pan = new(origin.X - (viewport.Width - old.Width * ratio) / 2,
        origin.Y - (viewport.Height - old.Height * ratio) / 2);
      Constrain(viewport);
      return true;
    }

    internal void Pan(Size viewport, Point delta)
    {
      _pan = new(_pan.X + delta.X, _pan.Y + delta.Y);
      Constrain(viewport);
    }

    internal void Constrain(Size viewport)
    {
      var bounds = Bounds(viewport);
      _pan = bounds.IsEmpty ? PointF.Empty : new(bounds.Left - (viewport.Width - bounds.Width) / 2,
        bounds.Top - (viewport.Height - bounds.Height) / 2);
    }
  }

  private sealed class PaperPreview : Forms.Panel, Forms.IMessageFilter
  {
    private const int WheelMessage = 0x020A; // WM_MOUSEWHEEL; the packed screen coordinates can be signed.
    private readonly PreviewCamera _camera = new();
    private Point? _lastDrag;

    internal PaperPreview()
    {
      DoubleBuffered = true;
      ResizeRedraw = true;
      SetStyle(Forms.ControlStyles.StandardDoubleClick, true);
    }

    internal RectangleF PageBounds => _camera.Bounds(ClientSize);

    internal void SetPaperSize(SizeF size) => _camera.SetPaper(size);

    protected override void OnHandleCreated(EventArgs e)
    {
      base.OnHandleCreated(e);
      Forms.Application.AddMessageFilter(this);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
      Forms.Application.RemoveMessageFilter(this);
      base.OnHandleDestroyed(e);
    }

    public bool PreFilterMessage(ref Forms.Message message)
    {
      if (message.Msg != WheelMessage || !IsHandleCreated || !Visible || !Enabled) return false;
      // Windows may send the wheel to a focused setup control while the pointer is over the sheet.
      if (message.HWnd != Handle && (FindForm() is not {ContainsFocus:true} owner ||
          !ReferenceEquals(Forms.Control.FromChildHandle(message.HWnd)?.FindForm(), owner))) return false;
      long screen = message.LParam.ToInt64();
      var local = PointToClient(new Point(unchecked((short)screen), unchecked((short)(screen >> 16))));
      if (!ClientRectangle.Contains(local) || PageBounds.IsEmpty) return false;
      Zoom(local, unchecked((short)(message.WParam.ToInt64() >> 16)));
      return true;
    }

    protected override void OnMouseWheel(Forms.MouseEventArgs e)
    {
      if (ClientRectangle.Contains(e.Location)) Zoom(e.Location, e.Delta);
      else base.OnMouseWheel(e);
    }

    protected override void OnResize(EventArgs e)
    {
      _camera?.Constrain(ClientSize);
      base.OnResize(e);
    }

    protected override void OnMouseDown(Forms.MouseEventArgs e)
    {
      base.OnMouseDown(e);
      if (e.Button != PreviewPanButton || !_camera.IsZoomed) return;
      _lastDrag = e.Location;
      Capture = true;
      Cursor = Forms.Cursors.Hand;
    }

    protected override void OnMouseMove(Forms.MouseEventArgs e)
    {
      base.OnMouseMove(e);
      if (_lastDrag is not {} previous) return;
      _lastDrag = e.Location;
      _camera.Pan(ClientSize, new(e.X - previous.X, e.Y - previous.Y));
      Invalidate();
    }

    protected override void OnMouseUp(Forms.MouseEventArgs e)
    {
      base.OnMouseUp(e);
      if (e.Button == PreviewPanButton && _lastDrag.HasValue) Capture = false;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
      base.OnMouseCaptureChanged(e);
      if (Capture || !_lastDrag.HasValue) return;
      _lastDrag = null;
      Cursor = Forms.Cursors.Default;
    }

    protected override void OnMouseDoubleClick(Forms.MouseEventArgs e)
    {
      base.OnMouseDoubleClick(e);
      if (e.Button != Forms.MouseButtons.Left) return;
      _camera.Reset();
      Invalidate();
    }

    private void Zoom(Point at, int delta)
    {
      if (_camera.Wheel(ClientSize, at, delta)) Invalidate();
    }
  }
}
