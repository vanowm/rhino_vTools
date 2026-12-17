using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace vTools.Commands;

/// <summary>
/// Native fit-box command ported from FitBox.py.
/// </summary>
public sealed class vFitBox : vToolsCommand
{
  private const int MaximumDirectFitVertices = 256; // Maximum polyline vertex count for direct projections; larger polylines use Rhino's bulk transform and bounds.
  private const string NativeBoundsExport = "VToolsFitBox_GeometryBounds"; // Exact bounds for supported geometry using one shared candidate transform.
  private const string OptionsSectionName = "vFitBox";
  private const string AngleStepKey = "angleStepDeg";
  private const string RotateKey = "rotate";
  private const string FitModeKey = "fitMode";

  private const double MinAngleStepDeg = 0.1; // Smallest accepted coarse search step in degrees.
  private const double MaxAngleStepDeg = 45.0; // Largest accepted coarse search step in degrees.
  [global::vTools.CommandDefault("vFitBox", "vTools.Commands.vFitBox.MaxNormalSamples", "Maximum sampled surface normals used by the 3D fit search.")] private const int MaxNormalSamples = 5000; // Maximum sampled surface normals used by the 3D fit search.

  private static readonly int ConfiguredMaxNormalSamples = global::vTools.CommandDefaults.Get("vFitBox", "vTools.Commands.vFitBox.MaxNormalSamples", MaxNormalSamples); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vFitBox", "vTools.Commands.vFitBox.PlanarityModelToleranceMultiplier", "Multiplier applied to document tolerance for coplanarity tests; greater than zero.")] private const double PlanarityModelToleranceMultiplier = 5.0; // Multiplier applied to document tolerance for coplanarity tests; greater than zero.

  private static readonly double ConfiguredPlanarityModelToleranceMultiplier = global::vTools.CommandDefaults.Get("vFitBox", "vTools.Commands.vFitBox.PlanarityModelToleranceMultiplier", PlanarityModelToleranceMultiplier); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vFitBox", "vTools.Commands.vFitBox.PlanarityBoundsScale", "Relative diagonal tolerance used to absorb numeric planarity noise; greater than zero.")] private const double PlanarityBoundsScale = 1.0e-6; // Relative diagonal tolerance used to absorb numeric planarity noise; greater than zero.

  private static readonly double ConfiguredPlanarityBoundsScale = global::vTools.CommandDefaults.Get("vFitBox", "vTools.Commands.vFitBox.PlanarityBoundsScale", PlanarityBoundsScale); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vFitBox", "vTools.Commands.vFitBox.FlatOutputShortSideScale", "Maximum height relative to the shorter footprint side for flat polyline output; greater than zero.")] private const double FlatOutputShortSideScale = 1.0e-4; // Maximum height relative to the shorter footprint side for flat polyline output; greater than zero.

  private static readonly double ConfiguredFlatOutputShortSideScale = global::vTools.CommandDefaults.Get("vFitBox", "vTools.Commands.vFitBox.FlatOutputShortSideScale", FlatOutputShortSideScale); // Resolved once from advanced defaults; restart Rhino after changes.

  // Option defaults
  [global::vTools.CommandDefault("vFitBox", "vTools.Commands.vFitBox.DefaultAngleStepDeg", "Search increment in degrees; 0.1 through 45.", OptionKeys = "angleStepDeg")] private const double DefaultAngleStepDeg = 5.0; // Search increment in degrees; 0.1 through 45.

  private static readonly double ConfiguredDefaultAngleStepDeg = global::vTools.CommandDefaults.Get("vFitBox", "vTools.Commands.vFitBox.DefaultAngleStepDeg", DefaultAngleStepDeg); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vFitBox", "vTools.Commands.vFitBox.DefaultRotate", "true rotates selected geometry into the fitted frame; false only creates the box.", OptionKeys = "rotate")] private const bool DefaultRotate = false; // true rotates selected geometry into the fitted frame; false only creates the box.

  private static readonly bool ConfiguredDefaultRotate = global::vTools.CommandDefaults.Get("vFitBox", "vTools.Commands.vFitBox.DefaultRotate", DefaultRotate); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vFitBox", "vTools.Commands.vFitBox.DefaultFitMode", "Height: optimize height.\nArea: optimize footprint area.\nOrtho: align to the active CPlane without rotating the selection.", OptionKeys = "fitMode")] private const string DefaultFitMode = "height"; // Saved mode token: height, area, or ortho.

  private static readonly string ConfiguredDefaultFitMode = global::vTools.CommandDefaults.Get("vFitBox", "vTools.Commands.vFitBox.DefaultFitMode", DefaultFitMode); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vFitBox", "vTools.Commands.vFitBox.DefaultCandidateMode", "Internal candidate mode name: 3d or 2d.")] private const string DefaultCandidateMode = "3d"; // Internal candidate mode name: 3d or 2d.

  private static readonly string ConfiguredDefaultCandidateMode = global::vTools.CommandDefaults.Get("vFitBox", "vTools.Commands.vFitBox.DefaultCandidateMode", DefaultCandidateMode); // Resolved once from advanced defaults; restart Rhino after changes.

  private const string OrthoFitMode = "ortho"; // Saved token for an axis-aligned fit in the current construction plane.
  private static readonly string[] FitModeNames = ["Height", "Area", "Ortho"]; // Order of the available Rhino Fit list options.

  private static double _angleStepDeg = ConfiguredDefaultAngleStepDeg;
  private static bool _rotate = ConfiguredDefaultRotate;
  private static string _fitMode = ConfiguredDefaultFitMode;

  /// <summary>
  /// Rhino command name.
  /// </summary>
  public override string EnglishName => "vFitBox";

  internal static bool TryFormatGeometryFitSize(
    RhinoDoc doc,
    GeometryBase geometry,
    out string size)
  {
    size = string.Empty;
    LoadPersistedOptions();
    using var copies = new ObjectTransformSelection.GeometryCopies();
    copies.Geometries.Add(geometry.Duplicate());
    ExpandTextForFit(doc, copies);
    var geometries = copies.Geometries;
    var fit = FindBestFit(doc, geometries, ActiveBasePlane(doc), _angleStepDeg, _fitMode);
    if (fit == null)
      return false;
    RefineToAccurateBounds(fit, geometries);
    size = FormatFitSizes(doc, fit);
    return true;
  }

  /// <summary>
  /// Executes fit-box solve and adds resulting geometry.
  /// </summary>
  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    LoadPersistedOptions();

    if (!TryPickObjectsWithOptions(doc, out var objectIds, out var angleStepDeg, out var rotate, out var fitMode, out var lastPreviewSizes))
    {
      _angleStepDeg = Clamp(angleStepDeg, MinAngleStepDeg, MaxAngleStepDeg);
      _rotate = rotate;
      _fitMode = NormalizeFitMode(fitMode);
      SavePersistedOptions();
      return Result.Cancel;
    }

    _angleStepDeg = Clamp(angleStepDeg, MinAngleStepDeg, MaxAngleStepDeg);
    _rotate = rotate;
    _fitMode = NormalizeFitMode(fitMode);
    SavePersistedOptions();

    Log.Write("vFitBox", $"RunCommand: {CountText.Format(objectIds.Count, "object")} selected, angleStep={_angleStepDeg} fitMode={_fitMode} rotate={_rotate}");
    using var geometryCopies = CollectGeometries(doc, objectIds);
    var geometries = geometryCopies.Geometries;
    if (geometries.Count == 0)
    {
      RhinoApp.WriteLine("vFitBox: no valid geometry found in selection.");
      return Result.Failure;
    }

    var basePlane = ActiveBasePlane(doc);
    var bestFit = FindBestFit(doc, geometries, basePlane, _angleStepDeg, _fitMode);
    if (bestFit == null)
    {
      RhinoApp.WriteLine("vFitBox: failed to calculate a fit box.");
      return Result.Failure;
    }
    RefineToAccurateBounds(bestFit, geometries);

    var fitRotation = Transform.Identity;
    if (rotate && bestFit.FitMode != OrthoFitMode)
    {
      var sourcePlane = BuildRotationSourcePlane(bestFit, basePlane, doc.ModelAbsoluteTolerance);
      fitRotation = PlaneToPlaneRotation(sourcePlane, basePlane, FitCenterPoint(bestFit));
      if (!fitRotation.IsIdentity && !HistoryBreakWarning.ConfirmEdits(doc, EnglishName, objectIds.Select(item => item.ObjectId)))
        return Result.Cancel;
    }

    var fitId = AddFitGeometry(doc, bestFit);
    if (fitId == Guid.Empty)
    {
      RhinoApp.WriteLine("vFitBox: failed to add fit box geometry.");
      return Result.Failure;
    }

    var outputObjectIds = objectIds.Select(item => item.ObjectId).ToList();
    bool selectionTransformed = false;

    if (!fitRotation.IsIdentity)
    {
      if (!TransformSelectedObjects(doc, objectIds, fitRotation, out var transformedObjectIds))
      {
        RhinoApp.WriteLine("vFitBox: failed to rotate selected objects.");
        DeleteObject(doc, fitId);
        return Result.Failure;
      }

      outputObjectIds = transformedObjectIds;
      selectionTransformed = true;

      var transformedFitId = TransformObjectId(doc, fitId, fitRotation);
      if (transformedFitId == Guid.Empty)
      {
        RhinoApp.WriteLine("vFitBox: failed to rotate fit box.");
        DeleteObject(doc, fitId);
        return Result.Failure;
      }

      fitId = transformedFitId;
    }

    var finalSizes = FormatFitSizes(doc, bestFit);
    if (!string.Equals(finalSizes, lastPreviewSizes, StringComparison.Ordinal))
      RhinoApp.WriteLine(finalSizes);

    SelectFitResultObjects(doc, outputObjectIds, fitId);
    if (!selectionTransformed)
      foreach (var item in objectIds.Where(item => !item.WholeObject))
      {
        var obj = doc.Objects.FindId(item.ObjectId);
        if (obj == null) continue;
        obj.Select(false);
        obj.UnselectAllSubObjects();
        foreach (int index in item.Segments)
          obj.SelectSubObject(new ComponentIndex(ComponentIndexType.PolycurveSegment, index), true, true);
      }
    doc.Views.Redraw();
    return Result.Success;
  }

  /// <summary>
  /// Loads persisted command options from the shared config.
  /// </summary>
  private static void LoadPersistedOptions()
  {
    var options = ToolsOptionStore.Read(
      OptionsSectionName,
      section =>
      {
        var angleStep = _angleStepDeg;
        var rotate = _rotate;
        var fitMode = _fitMode;

        if (ToolsOptionStore.TryGetDouble(section, AngleStepKey, out var persistedAngleStep))
          angleStep = Clamp(persistedAngleStep, MinAngleStepDeg, MaxAngleStepDeg);

        if (ToolsOptionStore.TryGetBool(section, RotateKey, out var persistedRotate))
          rotate = persistedRotate;

        if (ToolsOptionStore.TryGetString(section, FitModeKey, out var persistedFitMode))
          fitMode = NormalizeFitMode(persistedFitMode);

        return (angleStep, rotate, fitMode);
      });

    _angleStepDeg = options.angleStep;
    _rotate = options.rotate;
    _fitMode = NormalizeFitMode(options.fitMode);
  }

  /// <summary>
  /// Saves current command options to the shared config.
  /// </summary>
  private static void SavePersistedOptions()
  {
    _ = ToolsOptionStore.Update(
      OptionsSectionName,
      section =>
      {
        section[AngleStepKey] = _angleStepDeg;
        section[RotateKey] = _rotate;
        section[FitModeKey] = _fitMode;
      });
  }

  // -- Selection preview conduit --------------------------------------------

  private sealed class SelectionPreviewConduit : DisplayConduit
  {
    public Box PreviewBox = Box.Unset;

    protected override void DrawOverlay(DrawEventArgs e)
    {
      if (!PreviewBox.IsValid) return;
      e.Display.DrawBox(PreviewBox, System.Drawing.Color.Gray, 1);
    }
  }

  private static void UpdatePreviewBox(
    RhinoDoc doc, SelectionPreviewConduit conduit,IReadOnlyList<ObjectTransformSelection.Item> ids,
    Plane basePlane,string fitMode, out string sizes)
  {
    sizes = string.Empty;
    if (ids.Count == 0) { conduit.PreviewBox = Box.Unset; return; }
    using var geometryCopies = CollectGeometries(doc, ids);
    var geoms = geometryCopies.Geometries;
    if (geoms.Count == 0) { conduit.PreviewBox = Box.Unset; return; }
    // Use a coarse step for a fast preview; result is the same fitted box, just rough.
    var fit = FindBestFit(doc, geoms, basePlane, DefaultAngleStepDeg, fitMode);
    if (fit == null) { conduit.PreviewBox = Box.Unset; return; }
    RefineToAccurateBounds(fit, geoms);
    conduit.PreviewBox = new Box(
      fit.Plane,
      new Interval(fit.MinX, fit.MaxX),
      new Interval(fit.MinY, fit.MaxY),
      new Interval(fit.MinZ, fit.MaxZ));
    sizes = FormatFitSizes(doc, fit);
  }

  private static string FormatFitSizes(RhinoDoc doc, FitCandidate fit)
  {
    var flatAxis = FlatOutputAxis(doc, fit);
    var (outWidth, outDepth) = fit.FitMode == OrthoFitMode ? flatAxis switch
    {
      FlatAxis.X => (fit.Depth, fit.Height),
      FlatAxis.Y => (fit.Width, fit.Height),
      _ => (fit.Width, fit.Depth)
    } : (Math.Max(fit.Width, fit.Depth), Math.Min(fit.Width, fit.Depth));
    var primaryIsFractional = IsFractionalDisplayMode(doc);
    var wP = FormatLengthByMode(doc, outWidth, primaryIsFractional);
    var dP = FormatLengthByMode(doc, outDepth, primaryIsFractional);
    var wA = FormatLengthByMode(doc, outWidth, !primaryIsFractional);
    var dA = FormatLengthByMode(doc, outDepth, !primaryIsFractional);

    if (flatAxis != FlatAxis.None)
      return $"{wP} x {dP} ({wA} x {dA})";

    var hP = FormatLengthByMode(doc, fit.Height, primaryIsFractional);
    var hA = FormatLengthByMode(doc, fit.Height, !primaryIsFractional);
    return $"3D: {wP} x {dP} x {hP} ({wA} x {dA} x {hA})";
  }

  private enum FlatAxis { None, X, Y, Z }

  private static FlatAxis FlatOutputAxis(RhinoDoc doc, FitCandidate fit)
  {
    if (fit.FitMode == OrthoFitMode)
    {
      double tolerance = doc.ModelAbsoluteTolerance;
      if (fit.Height <= tolerance) return FlatAxis.Z;
      if (fit.Depth <= tolerance) return FlatAxis.Y;
      if (fit.Width <= tolerance) return FlatAxis.X;
      return FlatAxis.None;
    }

    return string.Equals(fit.Mode, "2d", StringComparison.OrdinalIgnoreCase) ||
           fit.Height <= doc.ModelAbsoluteTolerance ||
           IsEffectivelyFlatForSizeDisplay(doc, fit) ? FlatAxis.Z : FlatAxis.None;
  }

  private static bool IsEffectivelyFlatForSizeDisplay(RhinoDoc doc, FitCandidate fit)
  {
    var shortSide = Math.Min(fit.Width, fit.Depth);
    var tolerance = Math.Max(
      doc.ModelAbsoluteTolerance * ConfiguredPlanarityModelToleranceMultiplier,
      shortSide * ConfiguredFlatOutputShortSideScale);
    return fit.Height <= tolerance;
  }

  /// <summary>
  /// Prompts for object selection and fit options.
  /// </summary>
  private static bool TryPickObjectsWithOptions(
    RhinoDoc doc,
    out List<ObjectTransformSelection.Item> objectIds,
    out double angleStepDeg,
    out bool rotate,
    out string fitMode,
    out string lastPreviewSizes)
  {
    objectIds = new();
    angleStepDeg = Clamp(_angleStepDeg, MinAngleStepDeg, MaxAngleStepDeg);
    rotate = _rotate;
    string currentFitMode = fitMode = NormalizeFitMode(_fitMode);
    lastPreviewSizes = string.Empty;

    using var go = new GetObject();
    go.EnableTransparentCommands(true);
    go.SetCommandPrompt("Select objects");
    go.AcceptNothing(true);
    go.AcceptNumber(true, false);
    go.EnablePreSelect(true, true);
    go.AlreadySelectedObjectSelect = true;
    go.SubObjectSelect = true;
    go.SetCustomGeometryFilter((_, _, component) => component.Index < 0 || component.ComponentIndexType == ComponentIndexType.PolycurveSegment);
    go.GroupSelect = true;
    go.EnableClearObjectsOnEntry(false);
    go.EnableUnselectObjectsOnExit(false);
    go.DeselectAllBeforePostSelect = false;

    var angleOption = new OptionDouble(angleStepDeg, MinAngleStepDeg, MaxAngleStepDeg);
    var rotateToggle = new OptionToggle(rotate, "No", "Yes");
    var preselectedWaitingForConfirmation = false;
    var conduit = new SelectionPreviewConduit();
    conduit.Enabled = true;

    var lastPrintedSizes = string.Empty;
    var printedPreviewSizes = string.Empty;
    List<ObjectTransformSelection.Item>? previewItems=null;
    uint[] previewCrcs=[];
    var previewPlane=Plane.Unset;
    double previewTolerance=double.NaN;
    string previewMode=string.Empty;
    void RefreshPreview()
    {
      var items=CollectIdsFromDocSelection(doc);
      var crcs=items.Select(item=>doc.Objects.FindId(item.ObjectId)?.Geometry.DataCRC(0)??0u).ToArray();
      var plane=ActiveBasePlane(doc);
      string mode=currentFitMode;
      if(previewItems!=null&&mode==previewMode&&plane.Equals(previewPlane)&&previewTolerance==doc.ModelAbsoluteTolerance&&
          crcs.SequenceEqual(previewCrcs)&&items.Count==previewItems.Count&&items.Zip(previewItems).All(pair=>
            pair.First.ObjectId==pair.Second.ObjectId&&pair.First.RuntimeSerial==pair.Second.RuntimeSerial&&
            pair.First.Segments.SequenceEqual(pair.Second.Segments)))return;
      UpdatePreviewBox(doc,conduit,items,plane,mode,out var sizes);
      previewItems=items;previewCrcs=crcs;previewPlane=plane;previewMode=mode;previewTolerance=doc.ModelAbsoluteTolerance;
      doc.Views.Redraw();
      PrintPreviewSizes(sizes);
    }
    void PrintPreviewSizes(string sizes)
    {
      if (string.IsNullOrEmpty(sizes) || sizes == lastPrintedSizes)
        return;

      lastPrintedSizes = sizes;
      printedPreviewSizes = sizes;
      RhinoApp.WriteLine(sizes);
    }

    // WinForms Timer fires on the UI message-pump thread, which continues running
    // during GetMultiple's modal loop — so it reliably fires 90 ms after the last
    // SelectObjects event, giving group expansion time to finish.
    var debounceTimer = new System.Windows.Forms.Timer { Interval = 90 };
    debounceTimer.Tick += (_, _) =>
    {
      debounceTimer.Stop();
      RefreshPreview();
    };

    // SelectObjects / DeselectObjects: restart the debounce window — no expensive work here.
    // Both use the same handler so group expand/collapse (which fires one event per object)
    // coalesces into a single UpdatePreviewBox call after the burst settles.
    EventHandler<RhinoObjectSelectionEventArgs> onSelectionChanged = (_, args) =>
    {
      if(args.Document!=doc)return;
      debounceTimer.Stop();
      debounceTimer.Start();
    };

    RhinoDoc.SelectObjects   += onSelectionChanged;
    RhinoDoc.DeselectObjects += onSelectionChanged;
    void OnCommandEnded(object? sender,CommandEventArgs args)
    {
      if(args.Document==doc)previewItems=null;
    }
    Command.EndCommand += OnCommandEnded;

    try
    {
    while (true)
    {
      go.ClearCommandOptions();
      go.AddOptionDouble("AngleStep", ref angleOption);
      go.AddOptionToggle("Rotate", ref rotateToggle);
      int fitOption = go.AddOptionList("Fit", FitModeNames, Array.FindIndex(FitModeNames,
        name => string.Equals(name, currentFitMode, StringComparison.OrdinalIgnoreCase)));

      var result = go.GetMultiple(1, 0);
      debounceTimer.Stop();  // cancel any pending debounced update
      if (result == GetResult.Option && go.Option() is {} option && option.Index == fitOption &&
          option.CurrentListOptionIndex >= 0 && option.CurrentListOptionIndex < FitModeNames.Length)
        currentFitMode = NormalizeFitMode(FitModeNames[option.CurrentListOptionIndex]);

      angleStepDeg = angleOption.CurrentValue;
      rotate = rotateToggle.CurrentValue;
      fitMode = currentFitMode;
      if (go.CommandResult() != Result.Success)
        return false;

      if (result == GetResult.Option)
      {
        RefreshPreview();
        _angleStepDeg = Clamp(angleOption.CurrentValue, MinAngleStepDeg, MaxAngleStepDeg);
        _rotate = rotateToggle.CurrentValue;
        _fitMode = currentFitMode;
        SavePersistedOptions();
        continue;
      }

      if (result == GetResult.Number)
      {
        RefreshPreview();
        angleOption.CurrentValue = Clamp(go.Number(), MinAngleStepDeg, MaxAngleStepDeg);
        _angleStepDeg = angleOption.CurrentValue;
        SavePersistedOptions();
        continue;
      }

      if (result == GetResult.Object && go.ObjectCount > 0)
      {
        if (go.ObjectsWerePreselected && !preselectedWaitingForConfirmation)
        {
          RefreshPreview();
          preselectedWaitingForConfirmation = true;
          go.EnablePreSelect(false, true);
          continue;
        }

        objectIds = CollectIdsFromDocSelection(doc);
        return objectIds.Count > 0;
      }

      if (result == GetResult.Nothing)
      {
        objectIds = CollectIdsFromDocSelection(doc);
        return objectIds.Count > 0;
      }

      return false;
    }
    }
    finally
    {
      RhinoDoc.SelectObjects   -= onSelectionChanged;
      RhinoDoc.DeselectObjects -= onSelectionChanged;
      Command.EndCommand -= OnCommandEnded;
      debounceTimer.Stop();
      debounceTimer.Dispose();
      lastPreviewSizes = printedPreviewSizes;
      conduit.PreviewBox = Box.Unset;
      conduit.Enabled = false;
      doc.Views.Redraw();
    }
  }

  /// <summary>
  /// Returns deduplicated object ids from current document selection.
  /// </summary>
  private static List<ObjectTransformSelection.Item> CollectIdsFromDocSelection(RhinoDoc doc) =>
    ObjectTransformSelection.FromDocument(doc);

  /// <summary>
  /// Collects geometry payload from selected object ids.
  /// </summary>
  private static ObjectTransformSelection.GeometryCopies CollectGeometries(RhinoDoc doc, IEnumerable<ObjectTransformSelection.Item> objectIds)
  {
    try
    {
      var copies = ObjectTransformSelection.CopyGeometry(doc, objectIds);
      ExpandTextForFit(doc, copies);
      Log.Write("vFitBox", "CollectGeometries: {0}", CountText.Format(copies.Geometries.Count, "fitting payload"));
      return copies;
    }
    catch (Exception ex)
    {
      Log.Write("vFitBox", "Could not collect selected geometry: {0}", ex.Message);
      return new();
    }
  }

  private static void ExpandTextForFit(RhinoDoc doc, ObjectTransformSelection.GeometryCopies copies)
  {
    foreach (var text in copies.Geometries.OfType<TextEntity>().ToArray())
    {
      Curve[]? outlines;
      try
      {
        text.ParentDimensionStyle = doc.DimStyles.FindId(text.DimensionStyleId) ?? doc.DimStyles.Current;
        text.DimensionScale = AnnotationTextTransform.ResolveDisplayDimensionScale(doc, text, doc.Views.ActiveView?.ActiveViewport);
        outlines = text.Explode();
      }
      catch (Exception ex) { Log.Write("vFitBox", "Could not read label outlines: {0}", ex.Message); continue; }
      if (outlines is not { Length: > 0 }) continue;
      if (outlines.Any(curve => curve == null || !curve.IsValid))
      { foreach (var curve in outlines) curve?.Dispose(); continue; }
      // Fit the ink itself: projecting an already world-aligned text box inflates rotated labels twice.
      copies.Geometries.Remove(text);
      copies.Geometries.AddRange(outlines);
      text.Dispose();
    }
  }

  /// <summary>
  /// Returns the active construction plane, falling back to WorldXY.
  /// </summary>
  private static Plane ActiveBasePlane(RhinoDoc doc)
  {
    var view = doc.Views.ActiveView;
    if (view == null)
      return Plane.WorldXY;

    try
    {
      var plane = view.ActiveViewport.ConstructionPlane();
      if (plane.IsValid)
        return plane;
    }
    catch
    {
    }

    return Plane.WorldXY;
  }

  private static bool TryFindSelectionPlane(
    IReadOnlyList<GeometryBase> geometries,
    double tolerance,
    out Plane plane)
  {
    plane = Plane.Unset;

    var structuralPoints = new List<Point3d>();
    var annotationPoints = new List<Point3d>();
    foreach (var geometry in geometries)
    {
      var points = geometry is AnnotationBase ? annotationPoints : structuralPoints;
      if (!TryAddPlanarSamplePoints(geometry, points))
        return false;
    }

    var unique = UniquePoints(structuralPoints, tolerance);
    if (!TryBuildPlaneFromPoints(unique, tolerance, out plane))
    {
      unique = UniquePoints(structuralPoints.Concat(annotationPoints), tolerance);
      if (!TryBuildPlaneFromPoints(unique, tolerance, out plane))
        return false;
    }

    var bbox = new BoundingBox(unique);
    var planeTolerance = Math.Max(
      tolerance,
      bbox.IsValid ? bbox.Diagonal.Length * ConfiguredPlanarityBoundsScale : tolerance);
    foreach (var point in unique)
    {
      if (Math.Abs(plane.DistanceTo(point)) > planeTolerance)
      {
        plane = Plane.Unset;
        return false;
      }
    }

    return true;
  }

  private static bool TryAddPlanarSamplePoints(GeometryBase geometry, List<Point3d> points)
  {
    switch (geometry)
    {
      case Point point:
        AddSamplePoint(points, point.Location);
        return true;

      case TextDot textDot:
        AddSamplePoint(points, textDot.Point);
        return true;

      case AnnotationBase annotation:
        return AddAnnotationPlaneSamplePoints(annotation, points);

      case Curve curve:
        return AddCurveSamplePoints(curve, points);

      case Brep brep:
        return AddBrepSamplePoints(brep, points);

      case Extrusion extrusion:
      {
        using var extrusionBrep = extrusion.ToBrep();
        return extrusionBrep != null && AddBrepSamplePoints(extrusionBrep, points);
      }

      case Surface surface:
        return AddSurfaceSamplePoints(surface, points);

      case Mesh mesh:
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
          var vertex = mesh.Vertices[i];
          AddSamplePoint(points, new Point3d(vertex.X, vertex.Y, vertex.Z));
        }
        return mesh.Vertices.Count > 0;

      default:
        return false;
    }
  }

  private static bool AddAnnotationPlaneSamplePoints(
    AnnotationBase annotation,
    List<Point3d> points)
  {
    if (annotation == null || !annotation.IsValid || !annotation.Plane.IsValid)
      return false;

    var plane = annotation.Plane;
    AddSamplePoint(points, plane.Origin);
    AddSamplePoint(points, plane.Origin + plane.XAxis);
    AddSamplePoint(points, plane.Origin + plane.YAxis);
    return true;
  }

  private static bool AddCurveSamplePoints(Curve curve, List<Point3d> points)
  {
    if (curve == null || !curve.IsValid)
      return false;

    var before = points.Count;
    AddSamplePoint(points, curve.PointAtStart);
    AddSamplePoint(points, curve.PointAtEnd);

    double[]? parameters = null;
    try
    {
      parameters = curve.DivideByCount(24, true);
    }
    catch
    {
    }

    if (parameters != null && parameters.Length > 0)
    {
      foreach (var t in parameters)
        AddSamplePoint(points, curve.PointAt(t));
    }
    else
    {
      var domain = curve.Domain;
      for (var i = 1; i < 24; i++)
      {
        var t = domain.ParameterAt(i / 24.0);
        AddSamplePoint(points, curve.PointAt(t));
      }
    }

    return points.Count > before;
  }

  private static bool AddBrepSamplePoints(Brep brep, List<Point3d> points)
  {
    if (brep == null || !brep.IsValid)
      return false;

    var before = points.Count;
    foreach (var vertex in brep.Vertices)
      AddSamplePoint(points, vertex.Location);

    foreach (var edge in brep.Edges)
    {
      Curve? curve = null;
      try { curve = edge.DuplicateCurve(); }
      catch { }
      using (curve)
        if (curve != null)
          AddCurveSamplePoints(curve, points);
    }

    foreach (var face in brep.Faces)
      AddSurfaceSamplePoints(face, points);

    return points.Count > before;
  }

  private static bool AddSurfaceSamplePoints(Surface surface, List<Point3d> points)
  {
    if (surface == null || !surface.IsValid)
      return false;

    var before = points.Count;
    var u = surface.Domain(0);
    var v = surface.Domain(1);
    var samples = new[] { 0.0, 0.5, 1.0 };
    foreach (var a in samples)
    {
      foreach (var b in samples)
        AddSamplePoint(points, surface.PointAt(u.ParameterAt(a), v.ParameterAt(b)));
    }

    return points.Count > before;
  }

  private static void AddSamplePoint(List<Point3d> points, Point3d point)
  {
    if (point.IsValid)
      points.Add(point);
  }

  private static List<Point3d> UniquePoints(IEnumerable<Point3d> points, double tolerance)
  {
    var tol = Math.Max(tolerance, RhinoMath.ZeroTolerance);
    return OrderedPointIndex.Collect(points.Where(point=>point.IsValid).ToArray(),tol);
  }

  private static bool TryBuildPlaneFromPoints(
    IReadOnlyList<Point3d> points,
    double tolerance,
    out Plane plane)
  {
    plane = Plane.Unset;
    if (points.Count < 3)
      return false;

    var tol = Math.Max(tolerance, RhinoMath.ZeroTolerance);
    for (var i = 0; i < points.Count - 2; i++)
    {
      for (var j = i + 1; j < points.Count - 1; j++)
      {
        var xAxis = points[j] - points[i];
        if (xAxis.Length <= tol)
          continue;

        for (var k = j + 1; k < points.Count; k++)
        {
          var candidate = points[k] - points[i];
          var normal = Vector3d.CrossProduct(xAxis, candidate);
          if (normal.Length <= tol * xAxis.Length)
            continue;

          if (!xAxis.Unitize() || !normal.Unitize())
            continue;

          var yAxis = Vector3d.CrossProduct(normal, xAxis);
          if (yAxis.IsTiny() || !yAxis.Unitize())
            continue;

          plane = new Plane(points[i], xAxis, yAxis);
          return plane.IsValid;
        }
      }
    }

    return false;
  }

  /// <summary>
  /// Main fit solver matching the Python command behavior.
  /// </summary>
  private static FitCandidate? FindBestFit(
    RhinoDoc doc,
    IReadOnlyList<GeometryBase> geometries,
    Plane basePlane,
    double angleStepDeg,
    string fitMode)
  {
    if (geometries.Count == 0)
      return null;

    var watch=System.Diagnostics.Stopwatch.StartNew();
    var shapes=new FitGeometrySet(geometries);
    var normalizedFitMode = NormalizeFitMode(fitMode);
    if (normalizedFitMode == OrthoFitMode)
    {
      if (!TryUnionBoundsInPlane(shapes, basePlane, out var orthoBounds))
        return null;

      var ortho = BestFromBounds(basePlane, 0, orthoBounds);
      ortho.FitMode = OrthoFitMode;
      ortho.Normal = basePlane.ZAxis;
      ortho.TestedNormals = 1;
      Log.Write("vFitBox",$"fit solve phase=ortho objects={shapes.Items.Length} elapsed_ms={watch.ElapsedMilliseconds}");
      return ortho;
    }

    var objective3d = normalizedFitMode == "area" ? ScoreMode.Area : ScoreMode.Height;
    var objective2d = normalizedFitMode == "area" ? ScoreMode.Area : ScoreMode.Strip;

    var (requestedStepDeg, stableStepDeg) = StabilizedStepDeg(angleStepDeg);
    var planarTolerance = Math.Max(
      doc.ModelAbsoluteTolerance * ConfiguredPlanarityModelToleranceMultiplier,
      RhinoMath.ZeroTolerance);

    if (TryFindSelectionPlane(geometries, planarTolerance, out var selectionPlane))
    {
      var selectionPlaneBest = FindBestYawForPlane2dRefined(shapes, selectionPlane, requestedStepDeg, objective2d);
      if (selectionPlaneBest != null)
      {
        selectionPlaneBest.Normal = selectionPlane.ZAxis;
        selectionPlaneBest.TestedNormals = 1;
        selectionPlaneBest.RequestedStepDeg = requestedStepDeg;
        selectionPlaneBest.EffectiveStepDeg = requestedStepDeg;
        selectionPlaneBest.Mode = "2d";
        selectionPlaneBest.FitMode = normalizedFitMode;
        CanonicalizeCandidate(selectionPlaneBest);
        Log.Write("vFitBox",$"fit solve phase=planar objects={shapes.Items.Length} elapsed_ms={watch.ElapsedMilliseconds}");
        Log.Write("vFitBox", $"FindBestFit planar: angle={selectionPlaneBest.AngleDeg:F4}° W={selectionPlaneBest.Width:F4} D={selectionPlaneBest.Depth:F4} H={selectionPlaneBest.Height:F4} area={selectionPlaneBest.Area:F4} normal=({selectionPlaneBest.Normal.X:F4},{selectionPlaneBest.Normal.Y:F4},{selectionPlaneBest.Normal.Z:F4})");
        return selectionPlaneBest;
      }
    }

    var isBasePlanar = false;
    if (TryUnionBoundsInPlane(shapes, basePlane, out var baseBounds))
    {
      var baseHeight = Math.Max(0.0, baseBounds.MaxZ - baseBounds.MinZ);
      isBasePlanar = baseHeight <= planarTolerance;
    }

    if (isBasePlanar)
    {
      var planarBest = FindBestYawForPlane2dRefined(shapes, basePlane, requestedStepDeg, objective2d);
      if (planarBest == null)
        return null;

      planarBest.Normal = basePlane.ZAxis;
      planarBest.TestedNormals = 1;
      planarBest.RequestedStepDeg = requestedStepDeg;
      planarBest.EffectiveStepDeg = requestedStepDeg;
      planarBest.Mode = "2d";
      planarBest.FitMode = normalizedFitMode;
      CanonicalizeCandidate(planarBest);
      Log.Write("vFitBox",$"fit solve phase=base_planar objects={shapes.Items.Length} elapsed_ms={watch.ElapsedMilliseconds}");
      Log.Write("vFitBox", $"FindBestFit 2d: angle={planarBest.AngleDeg:F4}° W={planarBest.Width:F4} D={planarBest.Depth:F4} H={planarBest.Height:F4} area={planarBest.Area:F4}");
      return planarBest;
    }

    var candidateNormals = GenerateCandidateNormals(basePlane, stableStepDeg);
    var testedNormals = 0;
    Plane? bestNormalPlane = null;
    Vector3d? bestNormal = null;
    FitCandidate? bestNormalCandidate = null;

    foreach (var normal in candidateNormals)
    {
      var plane = BuildPlaneFromNormal(basePlane.Origin, normal, basePlane.XAxis, basePlane.YAxis);
      if (!plane.IsValid)
        continue;

      if (!TryUnionBoundsInPlane(shapes, plane, out var bounds))
        continue;

      testedNormals++;
      var candidate = BestFromBounds(plane, 0.0, bounds);

      if (bestNormalCandidate == null || IsCandidateBetter(candidate, bestNormalCandidate, objective3d))
      {
        bestNormalCandidate = candidate;
        bestNormalPlane = plane;
        bestNormal = normal;
      }
    }

    if (!bestNormalPlane.HasValue || !bestNormal.HasValue)
      return null;

    var best = FindBestYawForPlane(shapes, bestNormalPlane.Value, stableStepDeg, objective3d);
    if (best == null)
      return null;

    // Refine yaw with high precision when resulting orientation is effectively planar.
    if (best.Height <= planarTolerance)
    {
      var refined = FindBestYawForPlane2dRefined(shapes, bestNormalPlane.Value, requestedStepDeg, objective2d);
      if (refined != null)
        best = refined;
    }

    best.Normal = bestNormal.Value;
    best.TestedNormals = testedNormals;
    best.RequestedStepDeg = requestedStepDeg;
    best.EffectiveStepDeg = stableStepDeg;
    best.Mode = "3d";
    best.FitMode = normalizedFitMode;
    CanonicalizeCandidate(best);
    Log.Write("vFitBox",$"fit solve phase=spatial objects={shapes.Items.Length} elapsed_ms={watch.ElapsedMilliseconds}");
    Log.Write("vFitBox", $"FindBestFit 3d: angle={best.AngleDeg:F4}° normals={testedNormals} W={best.Width:F4} D={best.Depth:F4} H={best.Height:F4} area={best.Area:F4} normal=({best.Normal.X:F4},{best.Normal.Y:F4},{best.Normal.Z:F4})");
    return best;
  }

  /// <summary>
  /// Ensures Width >= Depth by rotating the fit plane 90° around ZAxis when needed.
  /// Recomputes fit candidate bounds using accurate per-geometry transforms.
  /// GetBoundingBox(Plane) uses control-point approximation for curves, which
  /// overshoots the actual geometry. This fixes the placed box size.
  /// </summary>
  private static void RefineToAccurateBounds(FitCandidate c, IReadOnlyList<GeometryBase> geometries)
  {
    var toLocal = Transform.PlaneToPlane(c.Plane, Plane.WorldXY);
    var first = true;
    var minX = 0.0; var maxX = 0.0;
    var minY = 0.0; var maxY = 0.0;
    var minZ = 0.0; var maxZ = 0.0;

    foreach (var g in geometries)
    {
      BoundingBox bb;
      try
      {
        // AnnotationBase (TextEntity etc.) returns wrong bbox after plane transform;
        // use world bbox projection instead.
        if (g is AnnotationBase)
        {
          var world = g.GetBoundingBox(true);
          if (!world.IsValid) continue;
          bb = WorldBBoxToPlaneBBox(world, c.Plane);
          if (!bb.IsValid) continue;
        }
        else
        {
          using var copy = g.Duplicate();
          if (copy == null || !copy.Transform(toLocal)) continue;
          bb = copy.GetBoundingBox(true);
          if (!bb.IsValid) continue;
        }
      }
      catch { continue; }

      Log.Write("vFitBox", $"  refine {g.GetType().Name}: localY=[{bb.Min.Y:F3},{bb.Max.Y:F3}] localX=[{bb.Min.X:F3},{bb.Max.X:F3}]");

      if (first)
      {
        minX = bb.Min.X; maxX = bb.Max.X;
        minY = bb.Min.Y; maxY = bb.Max.Y;
        minZ = bb.Min.Z; maxZ = bb.Max.Z;
        first = false;
      }
      else
      {
        minX = Math.Min(minX, bb.Min.X); maxX = Math.Max(maxX, bb.Max.X);
        minY = Math.Min(minY, bb.Min.Y); maxY = Math.Max(maxY, bb.Max.Y);
        minZ = Math.Min(minZ, bb.Min.Z); maxZ = Math.Max(maxZ, bb.Max.Z);
      }
    }

    if (first) return;
    if (string.Equals(c.Mode, "2d", StringComparison.OrdinalIgnoreCase))
      minZ = maxZ = 0.0;

    c.MinX = minX; c.MaxX = maxX;
    c.MinY = minY; c.MaxY = maxY;
    c.MinZ = minZ; c.MaxZ = maxZ;
    c.Width  = Math.Max(0.0, maxX - minX);
    c.Depth  = Math.Max(0.0, maxY - minY);
    c.Height = Math.Max(0.0, maxZ - minZ);
    c.Area   = c.Width * c.Depth;
    c.Volume = c.Area * c.Height;
    Log.Write("vFitBox", $"RefineToAccurateBounds: W={c.Width:F4} D={c.Depth:F4} H={c.Height:F4} X=[{c.MinX:F4},{c.MaxX:F4}] Y=[{c.MinY:F4},{c.MaxY:F4}] Z=[{c.MinZ:F4},{c.MaxZ:F4}]");
  }

  /// <summary>
  /// This makes the result canonical regardless of which of two equivalent solver
  /// solutions (30° vs 120°) was returned, so rotation direction and reported
  /// dimensions are always deterministic and a second run produces an identical result.
  /// </summary>
  private static void CanonicalizeCandidate(FitCandidate c)
  {
    if (c.Depth <= c.Width + 1e-10) return;  // already canonical

    // Rotate plane 90° CCW around ZAxis: new.XAxis = old.YAxis, new.YAxis = -old.XAxis.
    // Under this rotation point coordinates transform as: new_x = old_y, new_y = -old_x.
    c.Plane = RotatePlane(c.Plane, Math.PI / 2.0);
    var oldMinX = c.MinX; var oldMaxX = c.MaxX;
    c.MinX = c.MinY;  c.MaxX = c.MaxY;
    c.MinY = -oldMaxX; c.MaxY = -oldMinX;
    (c.Width, c.Depth) = (c.Depth, c.Width);
  }

  /// <summary>
  /// Converts a solved fit candidate into Rhino geometry.
  /// </summary>
  private static Guid AddFitGeometry(RhinoDoc doc, FitCandidate fit)
  {
    var flatAxis = FlatOutputAxis(doc, fit);
    if (flatAxis != FlatAxis.None)
    {
      Point3d Corner(bool maxA, bool maxB) => flatAxis switch
      {
        FlatAxis.X => fit.Plane.PointAt(fit.MinX, maxA ? fit.MaxY : fit.MinY, maxB ? fit.MaxZ : fit.MinZ),
        FlatAxis.Y => fit.Plane.PointAt(maxA ? fit.MaxX : fit.MinX, fit.MinY, maxB ? fit.MaxZ : fit.MinZ),
        _ => fit.Plane.PointAt(maxA ? fit.MaxX : fit.MinX, maxB ? fit.MaxY : fit.MinY, fit.MinZ)
      };
      var p0 = Corner(false, false);
      var p1 = Corner(true, false);
      var p2 = Corner(true, true);
      var p3 = Corner(false, true);
      var polyline = new Polyline(new[] { p0, p1, p2, p3, p0 });
      return doc.Objects.AddPolyline(polyline);
    }

    var box = new Box(
      fit.Plane,
      new Interval(fit.MinX, fit.MaxX),
      new Interval(fit.MinY, fit.MaxY),
      new Interval(fit.MinZ, fit.MaxZ));

    if (!box.IsValid)
      return Guid.Empty;

    var brep = box.ToBrep();
    if (brep == null)
      return Guid.Empty;

    return doc.Objects.AddBrep(brep);
  }

  private static void DeleteObject(RhinoDoc doc, Guid objectId)
  {
    if (objectId == Guid.Empty)
      return;

    try
    {
      doc.Objects.Delete(objectId, true);
    }
    catch
    {
    }
  }

  /// <summary>
  /// Returns center point of fit bounds in fit plane coordinates.
  /// </summary>
  private static Point3d? FitCenterPoint(FitCandidate fit)
  {
    if (!fit.Plane.IsValid)
      return null;

    var centerX = 0.5 * (fit.MinX + fit.MaxX);
    var centerY = 0.5 * (fit.MinY + fit.MaxY);
    var centerZ = 0.5 * (fit.MinZ + fit.MaxZ);
    var center = fit.Plane.PointAt(centerX, centerY, centerZ);
    return center.IsValid ? center : null;
  }

  /// <summary>
  /// Builds a final-rotation source plane that maps the fit plane directly to the
  /// target (base) plane, optionally flipping 180° to avoid unnecessary reversals.
  /// No axis swap is done — swapping Width/Depth breaks idempotency (a second run
  /// after rotation would find swapped dimensions).
  /// </summary>
  private static Plane BuildRotationSourcePlane(FitCandidate fit, Plane targetPlane, double tolerance)
  {
    if (!fit.Plane.IsValid || !targetPlane.IsValid)
      return fit.Plane.IsValid ? fit.Plane : Plane.WorldXY;

    var primary = new Plane(fit.Plane.Origin, fit.Plane.XAxis, fit.Plane.YAxis);
    if (!primary.IsValid)
      return fit.Plane;

    var flipped = new Plane(fit.Plane.Origin, -fit.Plane.XAxis, -fit.Plane.YAxis);
    if (!flipped.IsValid)
      return primary;

    var primaryScore = AxisAlignmentScore(primary, targetPlane);
    var flippedScore = AxisAlignmentScore(flipped, targetPlane);
    return flippedScore > primaryScore ? flipped : primary;
  }

  /// <summary>
  /// Scores in-plane axis alignment between two planes.
  /// </summary>
  private static double AxisAlignmentScore(Plane sourcePlane, Plane targetPlane)
  {
    return Vector3d.Multiply(sourcePlane.XAxis, targetPlane.XAxis)
      + Vector3d.Multiply(sourcePlane.YAxis, targetPlane.YAxis);
  }

  /// <summary>
  /// Builds a stable plane-to-plane transform around an optional shared pivot.
  /// </summary>
  private static Transform PlaneToPlaneRotation(Plane fromPlane, Plane toPlane, Point3d? pivotPoint)
  {
    if (!fromPlane.IsValid || !toPlane.IsValid)
      return Transform.Identity;

    var sourcePlane = fromPlane;
    var targetPlane = toPlane;

    if (pivotPoint.HasValue)
    {
      try
      {
        sourcePlane = new Plane(pivotPoint.Value, fromPlane.XAxis, fromPlane.YAxis);
        targetPlane = new Plane(pivotPoint.Value, toPlane.XAxis, toPlane.YAxis);
      }
      catch
      {
        sourcePlane = fromPlane;
        targetPlane = toPlane;
      }
    }

    try
    {
      var transform = Transform.PlaneToPlane(sourcePlane, targetPlane);
      if (transform.IsValid)
        return transform;
    }
    catch
    {
    }

    try
    {
      var transform = Transform.PlaneToPlane(fromPlane, toPlane);
      if (transform.IsValid)
        return transform;
    }
    catch
    {
    }

    return Transform.Identity;
  }

  /// <summary>
  /// Transforms one object id in place.
  /// </summary>
  private static Guid TransformObjectId(RhinoDoc doc, Guid objectId, Transform transform)
  {
    if (objectId == Guid.Empty)
      return Guid.Empty;

    try
    {
      return doc.Objects.Transform(objectId, transform, true);
    }
    catch
    {
      return Guid.Empty;
    }
  }

  /// <summary>
  /// Transforms selected objects in place, returning transformed ids.
  /// </summary>
  private static bool TransformSelectedObjects(
    RhinoDoc doc,
    IEnumerable<ObjectTransformSelection.Item> objectIds,
    Transform transform,
    out List<Guid> transformedObjectIds)
  {
    return ObjectTransformSelection.TryTransform(doc, objectIds.ToArray(), transform, false, out _, out transformedObjectIds);
  }

  /// <summary>
  /// Selects the transformed source objects and fit object as final command output.
  /// </summary>
  private static void SelectFitResultObjects(RhinoDoc doc, IEnumerable<Guid> sourceObjectIds, Guid fitId)
  {
    doc.Objects.UnselectAll();

    var seen = new HashSet<Guid>();
    foreach (var objectId in sourceObjectIds)
    {
      if (objectId == Guid.Empty || !seen.Add(objectId))
        continue;

      doc.Objects.Select(objectId);
    }

    if (fitId != Guid.Empty)
      doc.Objects.Select(fitId);
  }

  /// <summary>
  /// Chooses decimal or fractional formatting path.
  /// </summary>
  private static string FormatLengthByMode(RhinoDoc doc, double value, bool fractional)
  {
    return fractional ? FormatLengthFractional(doc, value) : FormatLengthDecimal(doc, value);
  }

  /// <summary>
  /// Detects whether current workspace distance display is fractional-like.
  /// </summary>
  private static bool IsFractionalDisplayMode(RhinoDoc doc)
  {
    try
    {
      var sample = doc.FormatNumber(1.5);
      if (!string.IsNullOrWhiteSpace(sample))
        return LooksFractional(sample);
    }
    catch
    {
    }

    return false;
  }

  /// <summary>
  /// Formats one value in workspace decimal style.
  /// </summary>
  private static string FormatLengthDecimal(RhinoDoc doc, double value)
  {
    if(FeetDisplay.ModelFeet(value,doc.ModelUnitSystem,CultureInfo.CurrentCulture) is {} mixed)return mixed;
    try
    {
      var formatted = doc.FormatNumber(value);
      if (!string.IsNullOrWhiteSpace(formatted) && !LooksFractional(formatted))
      {
        var trimmed = formatted.Trim();
        return trimmed == "-0" ? "0" : trimmed;
      }
    }
    catch
    {
    }

    var decimals = Math.Max(0, Math.Min(10, doc.ModelDistanceDisplayPrecision));
    var text = value.ToString($"F{decimals}", CultureInfo.CurrentCulture);

    if (text.IndexOf(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator, StringComparison.Ordinal) >= 0)
      text = text.TrimEnd('0').TrimEnd(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator.ToCharArray());

    if (text == "-0")
      text = "0";

    return text;
  }

  /// <summary>
  /// Formats one value in fractional style and normalizes for command-line copy/paste.
  /// </summary>
  private static string FormatLengthFractional(RhinoDoc doc, double value)
  {
    try
    {
      var formatted = doc.FormatNumber(value);
      if (!string.IsNullOrWhiteSpace(formatted) && LooksFractional(formatted))
        return NormalizeFractionalForCommandInput(formatted);
    }
    catch
    {
    }

    var denominator = FractionDenominatorFromPrecision(doc.ModelDistanceDisplayPrecision);
    return FormatFractionalWithPlus(value, denominator);
  }

  /// <summary>
  /// Returns true when a formatted number string looks fractional or feet/inches style.
  /// </summary>
  private static bool LooksFractional(string text)
  {
    return text.Contains('/', StringComparison.Ordinal)
      || text.Contains("'", StringComparison.Ordinal)
      || text.Contains('"', StringComparison.Ordinal);
  }

  /// <summary>
  /// Converts precision index to power-of-two denominator.
  /// </summary>
  private static int FractionDenominatorFromPrecision(int precision)
  {
    var p = Math.Max(0, Math.Min(8, precision));
    return p <= 0 ? 1 : 1 << p;
  }

  /// <summary>
  /// Formats one decimal value as mixed fraction using '+' between whole and fraction.
  /// </summary>
  private static string FormatFractionalWithPlus(double value, int denominator)
  {
    if (denominator <= 0)
      denominator = 1;

    var negative = value < 0.0;
    var absoluteValue = Math.Abs(value);
    var whole = (long)Math.Floor(absoluteValue);
    var fraction = absoluteValue - whole;

    var numerator = (int)Math.Round(fraction * denominator, MidpointRounding.AwayFromZero);
    if (numerator >= denominator)
    {
      whole += 1;
      numerator = 0;
    }

    string core;
    if (numerator == 0)
    {
      core = whole.ToString(CultureInfo.CurrentCulture);
    }
    else
    {
      var gcd = GreatestCommonDivisor(numerator, denominator);
      var reducedNumerator = numerator / gcd;
      var reducedDenominator = denominator / gcd;
      core = whole > 0
        ? whole.ToString(CultureInfo.CurrentCulture) + "+" + reducedNumerator.ToString(CultureInfo.CurrentCulture) + "/" + reducedDenominator.ToString(CultureInfo.CurrentCulture)
        : reducedNumerator.ToString(CultureInfo.CurrentCulture) + "/" + reducedDenominator.ToString(CultureInfo.CurrentCulture);
    }

    return negative ? "-" + core : core;
  }

  /// <summary>
  /// Returns greatest common divisor for integer reduction.
  /// </summary>
  private static int GreatestCommonDivisor(int a, int b)
  {
    a = Math.Abs(a);
    b = Math.Abs(b);
    while (b != 0)
    {
      var t = a % b;
      a = b;
      b = t;
    }

    return a == 0 ? 1 : a;
  }

  /// <summary>
  /// Normalizes fractional text to Rhino command-line friendly syntax.
  /// </summary>
  private static string NormalizeFractionalForCommandInput(string text)
  {
    var normalized = (text ?? string.Empty).Trim();
    if (normalized.Length == 0)
      return normalized;

    if (!normalized.Contains('/', StringComparison.Ordinal))
      return normalized;

    // Normalize fraction bars and convert mixed-number separators to plus form.
    normalized = Regex.Replace(normalized, @"\s*/\s*", "/");
    normalized = Regex.Replace(normalized, @"(?<=\d)\s*-\s*(?=\d+/\d+)", "+");
    normalized = Regex.Replace(normalized, @"(?<=\d)\s+(?=\d+/\d+)", "+");

    // Command-line paste should contain no spaces.
    normalized = normalized.Replace(" ", string.Empty);
    return normalized;
  }

  /// <summary>
  /// Clamps one numeric value to an inclusive range.
  /// </summary>
  private static double Clamp(double value, double min, double max)
  {
    return Math.Max(min, Math.Min(max, value));
  }

  /// <summary>
  /// Normalizes fit mode token.
  /// </summary>
  private static string NormalizeFitMode(string mode)
  {
    if (string.Equals(mode, OrthoFitMode, StringComparison.OrdinalIgnoreCase)) return OrthoFitMode;
    return string.Equals(mode, "area", StringComparison.OrdinalIgnoreCase) ? "area" : DefaultFitMode;
  }

  /// <summary>
  /// Stabilizes angular step to keep 3D normal sampling below cap.
  /// </summary>
  private static (double RequestedStepDeg, double StableStepDeg) StabilizedStepDeg(double requestedStepDeg)
  {
    var requested = Clamp(requestedStepDeg, MinAngleStepDeg, MaxAngleStepDeg);
    var stable = requested;

    while (stable < MaxAngleStepDeg)
    {
      var azCount = Math.Max(1, (int)Math.Ceiling(360.0 / stable));
      var tiltCount = (int)Math.Floor(90.0 / stable) + 1;
      var approx = 1 + Math.Max(0, tiltCount - 1) * azCount;
      if (approx <= ConfiguredMaxNormalSamples)
        break;

      stable *= 1.2;
    }

    return (requested, Clamp(stable, MinAngleStepDeg, MaxAngleStepDeg));
  }

  /// <summary>
  /// Generates unit candidate normals over a hemispherical angular grid.
  /// </summary>
  private static List<Vector3d> GenerateCandidateNormals(Plane basePlane, double stepDeg)
  {
    var normals = new List<Vector3d>();
    var tiltDeg = 0.0;

    while (tiltDeg <= 90.0 + (0.5 * stepDeg))
    {
      var tiltRad = RhinoMath.ToRadians(tiltDeg);
      var sinTilt = Math.Sin(tiltRad);
      var cosTilt = Math.Cos(tiltRad);

      List<double> azimuthValues;
      if (tiltDeg <= 0.5 * stepDeg)
      {
        azimuthValues = new List<double> { 0.0 };
      }
      else
      {
        azimuthValues = new List<double>();
        var azimuthDeg = 0.0;
        while (azimuthDeg < 360.0 - (0.5 * stepDeg))
        {
          azimuthValues.Add(azimuthDeg);
          azimuthDeg += stepDeg;
        }
      }

      foreach (var azimuthDeg in azimuthValues)
      {
        var azimuthRad = RhinoMath.ToRadians(azimuthDeg);
        var xWeight = sinTilt * Math.Cos(azimuthRad);
        var yWeight = sinTilt * Math.Sin(azimuthRad);
        var zWeight = cosTilt;

        var normal = new Vector3d(
          basePlane.XAxis.X * xWeight + basePlane.YAxis.X * yWeight + basePlane.ZAxis.X * zWeight,
          basePlane.XAxis.Y * xWeight + basePlane.YAxis.Y * yWeight + basePlane.ZAxis.Y * zWeight,
          basePlane.XAxis.Z * xWeight + basePlane.YAxis.Z * yWeight + basePlane.ZAxis.Z * zWeight);

        if (normal.IsTiny() || !normal.Unitize())
          continue;

        normals.Add(normal);
      }

      tiltDeg += stepDeg;
    }

    return normals;
  }

  /// <summary>
  /// Builds a valid plane from explicit normal and fallback reference axes.
  /// </summary>
  private static Plane BuildPlaneFromNormal(Point3d origin, Vector3d normal, Vector3d referenceX, Vector3d referenceY)
  {
    var zAxis = new Vector3d(normal);
    if (zAxis.IsTiny() || !zAxis.Unitize())
      return Plane.Unset;

    var xAxis = Vector3d.CrossProduct(referenceY, zAxis);
    if (xAxis.IsTiny())
      xAxis = Vector3d.CrossProduct(referenceX, zAxis);
    if (xAxis.IsTiny())
      xAxis = Vector3d.CrossProduct(Vector3d.ZAxis, zAxis);
    if (xAxis.IsTiny())
      xAxis = Vector3d.CrossProduct(Vector3d.XAxis, zAxis);
    if (xAxis.IsTiny() || !xAxis.Unitize())
      return Plane.Unset;

    var yAxis = Vector3d.CrossProduct(zAxis, xAxis);
    if (yAxis.IsTiny() || !yAxis.Unitize())
      return Plane.Unset;

    var plane = new Plane(origin, xAxis, yAxis);
    return plane.IsValid ? plane : Plane.Unset;
  }

  /// <summary>
  /// Rotates one plane around its Z axis by yaw angle.
  /// </summary>
  private static Plane RotatePlane(Plane plane, double angleRadians)
  {
    var rotated = new Plane(plane);
    var transform = Transform.Rotation(angleRadians, plane.ZAxis, plane.Origin);
    return rotated.Transform(transform) ? rotated : Plane.Unset;
  }

  /// <summary>
  /// Converts world-space bounding box corners into plane-local bounds.
  /// </summary>
  private static BoundingBox WorldBBoxToPlaneBBox(BoundingBox worldBBox, Plane plane)
  {
    if (!worldBBox.IsValid || !plane.IsValid)
      return BoundingBox.Empty;

    var corners = worldBBox.GetCorners();
    if (corners == null || corners.Length == 0)
      return BoundingBox.Empty;

    var hasBounds = false;
    var minX = 0.0;
    var maxX = 0.0;
    var minY = 0.0;
    var maxY = 0.0;
    var minZ = 0.0;
    var maxZ = 0.0;

    foreach (var point in corners)
    {
      var vector = point - plane.Origin;
      var x = Vector3d.Multiply(vector, plane.XAxis);
      var y = Vector3d.Multiply(vector, plane.YAxis);
      var z = Vector3d.Multiply(vector, plane.ZAxis);

      if (!hasBounds)
      {
        minX = maxX = x;
        minY = maxY = y;
        minZ = maxZ = z;
        hasBounds = true;
      }
      else
      {
        minX = Math.Min(minX, x);
        maxX = Math.Max(maxX, x);
        minY = Math.Min(minY, y);
        maxY = Math.Max(maxY, y);
        minZ = Math.Min(minZ, z);
        maxZ = Math.Max(maxZ, z);
      }
    }

    if (!hasBounds)
      return BoundingBox.Empty;

    return new BoundingBox(
      new Point3d(minX, minY, minZ),
      new Point3d(maxX, maxY, maxZ));
  }

  /// <summary>
  /// Gets one geometry bounding box in given plane coordinates.
  /// </summary>
  private sealed record FitGeometry(GeometryBase Geometry,Point3d[]? Vertices);

  private sealed class FitGeometrySet
  {
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int MeasureBounds(in nint objects,int count,in Transform projection,
      out PlanarFit.NativeCorners bounds,out byte valid);

    private static readonly Lazy<MeasureBounds?> Native=new(()=>PlanarFit.NativeTransformLayoutMatches()
      ? EmbeddedRhinoNative.TryBind<MeasureBounds>(NativeBoundsExport) : null);

    private readonly MeasureBounds? _measure;
    private readonly nint[] _objects=[];
    private readonly PlanarFit.NativeCorners[] _bounds=[];
    private readonly byte[] _valid=[];

    internal FitGeometry[] Items { get; }

    internal FitGeometrySet(IReadOnlyList<GeometryBase> geometries)
    {
      Items=geometries.Select(PrepareFitGeometry).ToArray();
      if(!Items.Any(SupportsNativeBounds)||Native.Value is not {} native)return;
      _objects=Items.Select(item=>SupportsNativeBounds(item)
        ? Rhino.Runtime.Interop.NativeGeometryConstPointer(item.Geometry) : 0).ToArray();
      if(!_objects.Any(pointer=>pointer!=0))return;
      _bounds=new PlanarFit.NativeCorners[_objects.Length];
      _valid=new byte[_objects.Length];
      _measure=native;
    }

    private static bool SupportsNativeBounds(FitGeometry item) => item.Vertices==null &&
      item.Geometry is (Curve or Brep or Surface or Extrusion or Mesh) and not (CurveProxy or SurfaceProxy);

    internal bool Measure(in Transform projection) => _measure!=null &&
      _measure(in _objects[0],_objects.Length,in projection,out _bounds[0],out _valid[0])!=0;

    internal bool TryGetNative(int index,out BoundingBox bounds)
    {
      bounds=_valid[index]==0?BoundingBox.Empty:_bounds[index].Bounds;
      return bounds.IsValid;
    }
  }

  private static FitGeometry PrepareFitGeometry(GeometryBase geometry) =>
    geometry switch
    {
      LineCurve line when line.IsValid => new(geometry,[line.PointAtStart,line.PointAtEnd]),
      PolylineCurve curve when curve.PointCount<=MaximumDirectFitVertices&&curve.TryGetPolyline(out var points)&&points.IsValid => new(geometry,points.ToArray()),
      _ => new(geometry,null)
    };

  private static bool TryFitBounds(FitGeometry geometry,Plane plane,Transform projection,out BoundingBox bbox)
  {
    if(geometry.Vertices is {} vertices)
    {
      bbox=BoundingBox.Empty;
      foreach(var vertex in vertices)bbox.Union(projection*vertex);
      if(bbox.IsValid)return true;
    }
    return PlanarFit.TryBounds(geometry.Geometry,plane,out bbox,projection);
  }

  /// <summary>
  /// Returns merged bounds across all geometries in one plane.
  /// </summary>
  private static bool TryUnionBoundsInPlane(FitGeometrySet geometries, Plane plane, out PlaneBounds bounds)
  {
    bounds = default;
    if(!plane.IsValid)return false;

    var hasBounds = false;
    var minX = 0.0;
    var maxX = 0.0;
    var minY = 0.0;
    var maxY = 0.0;
    var minZ = 0.0;
    var maxZ = 0.0;
    var projection=Transform.PlaneToPlane(plane,Plane.WorldXY);
    bool native=geometries.Measure(in projection);

    for (int i=0;i<geometries.Items.Length;i++)
    {
      if ((!native||!geometries.TryGetNative(i,out var bbox))&&
        !TryFitBounds(geometries.Items[i],plane,projection,out bbox))
        continue;

      if (!hasBounds)
      {
        minX = bbox.Min.X;
        maxX = bbox.Max.X;
        minY = bbox.Min.Y;
        maxY = bbox.Max.Y;
        minZ = bbox.Min.Z;
        maxZ = bbox.Max.Z;
        hasBounds = true;
      }
      else
      {
        minX = Math.Min(minX, bbox.Min.X);
        maxX = Math.Max(maxX, bbox.Max.X);
        minY = Math.Min(minY, bbox.Min.Y);
        maxY = Math.Max(maxY, bbox.Max.Y);
        minZ = Math.Min(minZ, bbox.Min.Z);
        maxZ = Math.Max(maxZ, bbox.Max.Z);
      }
    }

    GC.KeepAlive(geometries); // The native array borrows pointers from the geometries in this fit.
    if (!hasBounds)
      return false;

    bounds = new PlaneBounds(minX, maxX, minY, maxY, minZ, maxZ);
    return true;
  }

  /// <summary>
  /// Normalizes yaw to [0,180).
  /// </summary>
  private static double NormalizeYawDeg(double angleDeg)
  {
    var yaw = angleDeg % 180.0;
    if (yaw < 0.0)
      yaw += 180.0;
    return yaw;
  }

  /// <summary>
  /// Builds candidate model from solved plane bounds.
  /// </summary>
  private static FitCandidate BestFromBounds(Plane plane, double angleDeg, PlaneBounds bounds)
  {
    var width = Math.Max(0.0, bounds.MaxX - bounds.MinX);
    var depth = Math.Max(0.0, bounds.MaxY - bounds.MinY);
    var height = Math.Max(0.0, bounds.MaxZ - bounds.MinZ);
    var area = width * depth;

    return new FitCandidate
    {
      Plane = plane,
      AngleDeg = angleDeg,
      MinX = bounds.MinX,
      MaxX = bounds.MaxX,
      MinY = bounds.MinY,
      MaxY = bounds.MaxY,
      MinZ = bounds.MinZ,
      MaxZ = bounds.MaxZ,
      Width = width,
      Depth = depth,
      Height = height,
      Area = area,
      Volume = area * height,
      Mode = "3d",
      FitMode = ConfiguredDefaultFitMode
    };
  }

  /// <summary>
  /// Evaluates one yaw angle around a fixed plane normal.
  /// </summary>
  private static FitCandidate? EvaluateYawCandidate(FitGeometrySet geometries, Plane basePlane, double yawDeg)
  {
    var plane = RotatePlane(basePlane, RhinoMath.ToRadians(yawDeg));
    if (!plane.IsValid)
      return null;

    if (!TryUnionBoundsInPlane(geometries, plane, out var bounds))
      return null;

    return BestFromBounds(plane, NormalizeYawDeg(yawDeg), bounds);
  }

  /// <summary>
  /// Finds best yaw over 0-180 degrees for one fixed plane normal.
  /// </summary>
  private static FitCandidate? FindBestYawForPlane(
    FitGeometrySet geometries,
    Plane basePlane,
    double stepDeg,
    ScoreMode scoreMode)
  {
    var yawDeg = 0.0;
    var best = default(FitCandidate);
    var tested = 0;

    while (yawDeg < 180.0 + (0.5 * stepDeg))
    {
      var candidate = EvaluateYawCandidate(geometries, basePlane, yawDeg);
      if (candidate != null)
      {
        tested++;
        if (best == null || IsCandidateBetter(candidate, best, scoreMode))
          best = candidate;
      }

      yawDeg += stepDeg;
    }

    if (best == null)
      return null;

    best.TestedYaws = tested;
    return best;
  }

  /// <summary>
  /// Refines planar yaw search to high precision around coarse minimum.
  /// </summary>
  private static FitCandidate? FindBestYawForPlane2dRefined(
    FitGeometrySet geometries,
    Plane basePlane,
    double stepDeg,
    ScoreMode scoreMode)
  {
    var best=PlanarFit.Refine(yaw=>EvaluateYawCandidate(geometries,basePlane,yaw),
      (candidate,current)=>IsCandidateBetter(candidate,current,scoreMode),candidate=>candidate.AngleDeg,stepDeg,out int testedTotal);
    if(best==null)return null;
    best.TestedYaws = testedTotal;
    return best;
  }

  /// <summary>
  /// Score modes used for lexicographic candidate comparison.
  /// </summary>
  private enum ScoreMode
  {
    Height,
    Area,
    Strip
  }

  /// <summary>
  /// Returns true when candidate score is lexicographically better than current.
  /// </summary>
  private static bool IsCandidateBetter(FitCandidate candidate, FitCandidate current, ScoreMode mode)
  {
    var left = BuildScore(candidate, mode);
    var right = BuildScore(current, mode);
    const double epsilon = 1.0e-12;

    for (var i = 0; i < left.Length; i++)
    {
      if (left[i] < right[i] - epsilon)
        return true;
      if (left[i] > right[i] + epsilon)
        return false;
    }

    return false;
  }

  /// <summary>
  /// Builds score tuple for chosen optimization mode.
  /// </summary>
  private static double[] BuildScore(FitCandidate candidate, ScoreMode mode)
  {
    if (mode == ScoreMode.Strip)
    {
      var stripHeight = Math.Min(candidate.Width, candidate.Depth);
      var stripLength = Math.Max(candidate.Width, candidate.Depth);
      return new[] { stripHeight, stripLength, candidate.Area, candidate.Height };
    }

    if (mode == ScoreMode.Area)
    {
      var maxSide = Math.Max(candidate.Width, candidate.Depth);
      var minSide = Math.Min(candidate.Width, candidate.Depth);
      return new[] { candidate.Area, maxSide, minSide, candidate.Height };
    }

    return new[] { candidate.Height, candidate.Area, candidate.Volume };
  }

  /// <summary>
  /// Immutable bounds tuple in plane coordinates.
  /// </summary>
  private readonly struct PlaneBounds
  {
    public PlaneBounds(double minX, double maxX, double minY, double maxY, double minZ, double maxZ)
    {
      MinX = minX;
      MaxX = maxX;
      MinY = minY;
      MaxY = maxY;
      MinZ = minZ;
      MaxZ = maxZ;
    }

    public double MinX { get; }
    public double MaxX { get; }
    public double MinY { get; }
    public double MaxY { get; }
    public double MinZ { get; }
    public double MaxZ { get; }
  }

  /// <summary>
  /// Solved fit candidate payload.
  /// </summary>
  private sealed class FitCandidate
  {
    public Plane Plane { get; set; } = Plane.WorldXY;
    public Vector3d Normal { get; set; } = Vector3d.ZAxis;
    public double AngleDeg { get; set; }
    public double MinX { get; set; }
    public double MaxX { get; set; }
    public double MinY { get; set; }
    public double MaxY { get; set; }
    public double MinZ { get; set; }
    public double MaxZ { get; set; }
    public double Width { get; set; }
    public double Depth { get; set; }
    public double Height { get; set; }
    public double Area { get; set; }
    public double Volume { get; set; }
    public int TestedNormals { get; set; }
    public int TestedYaws { get; set; }
    public double RequestedStepDeg { get; set; }
    public double EffectiveStepDeg { get; set; }
    public string Mode { get; set; } = ConfiguredDefaultCandidateMode;
    public string FitMode { get; set; } = ConfiguredDefaultFitMode;
  }
}
