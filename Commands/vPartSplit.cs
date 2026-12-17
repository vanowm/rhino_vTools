namespace vTools.Commands
{
  using Rhino;
  using Rhino.Commands;


  /// <summary>Splits a planar fabrication part into separately grouped, width-limited copies.</summary>
  public sealed class vPartSplit : vToolsCommand
  {
    public override string EnglishName => "vPartSplit";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode) => PartSplitWorkflow.Run(doc);
  }
}

namespace vTools.Commands
{
  using System.Diagnostics;
  using System.Drawing;
  using Rhino;
  using Rhino.ApplicationSettings;
  using Rhino.Commands;
  using Rhino.Display;
  using Rhino.DocObjects;
  using Rhino.Geometry;
  using Rhino.Geometry.Intersect;
  using Rhino.Input;
  using Rhino.Input.Custom;
  using Part = vTools.PlanarPartSelection.Part;
  using Item = vTools.PlanarPartSelection.Item;
  using SplitDirection = vTools.PlanarPartSplitter.SplitDirection;


  internal static class PartSplitWorkflow
  {
    // Option defaults and customizable interaction/output settings
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultWidth", "Material width in model units; must exceed the total overlap of the two cut edges.", OptionKeys = "width")] internal const double DefaultWidth = 60.0; // Material width in model units; must exceed the total cut overlap.

    internal static readonly double ConfiguredDefaultWidth = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultWidth", DefaultWidth); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultSeam", "Sew line to own cut edge in model units. Regular overlaps by twice Seam, Overlap by Seam. Zero adds no allowance.", OptionKeys = "seam")] internal const double DefaultSeam = 0.5; // Nonnegative distance in model units from sew line to own cut edge.

    internal static readonly double ConfiguredDefaultSeam = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultSeam", DefaultSeam); // Resolved once from advanced defaults; restart Rhino after changes.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultSeamType", "Regular sews at the split with a full allowance on each part. Overlap puts each sew line on the other part's cut edge, for a total overlap of Seam.", OptionKeys = "seamType")]
    private const SeamType DefaultSeamType = SeamType.Regular; // Regular or Overlap; the split is the midpoint in both modes.
    private static readonly SeamType ConfiguredDefaultSeamType = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultSeamType", DefaultSeamType); // Initial SeamType until saved.
    [CommandChoicesAttribute("vPartSplit", "seamType", false, "Regular", "Overlap")]
    private static readonly string[] SeamTypeNames = CommandChoices.Values(typeof(PartSplitWorkflow), nameof(SeamTypeNames)); // Command-line choices in seam-type enum order.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultTrimFinishedLines", "On: Divide the existing finished perimeter at the split without repeating it in the allowance.\nOff: Keep the previous behavior controlled by Trim To Sew Line.\nDoes not change cut outlines, new sew lines, or notches. Also applies to vShade Split.", OptionKeys = TrimFinishedLinesKey)]
    private const bool DefaultTrimFinishedLines = true; // true keeps finished lines out of the extra allowance; false uses the legacy detail trim behavior.
    private static readonly bool ConfiguredDefaultTrimFinishedLines = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultTrimFinishedLines", DefaultTrimFinishedLines); // Fallback until the option is saved.
    private const string TrimFinishedLinesKey = "trimFinishedLines"; // Saved toggle shared by vPartSplit and vShade Split.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultExtendNewSewLinesToCut", "On: Run new sew lines to each piece's cut edge.\nOff: Stop new sew lines where they meet the original finished perimeter.\nThis is independent of Trim Finished Lines. Also applies to vShade Split.", OptionKeys = ExtendNewSewLinesToCutKey)]
    private const bool DefaultExtendNewSewLinesToCut = true; // true reaches the cut edge; false clips the ends of new sew lines to the source finished edge.
    private static readonly bool ConfiguredDefaultExtendNewSewLinesToCut = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultExtendNewSewLinesToCut", DefaultExtendNewSewLinesToCut); // Fallback until the option is saved.
    private const string ExtendNewSewLinesToCutKey = "extendNewSewLinesToCut"; // Saved vSettings-only toggle for new sew lines.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultTrimToSewLine", "None: Trim details to each piece's cut edge.\nSeam: Trim the existing seam perimeter to the new sew line when Trim Finished Lines is off.\nAll: Trim inner curves to the new sew line, except notches.\nTrim Finished Lines takes precedence for the existing finished perimeter. The sew line is the original split for Regular and the offset line for Overlap. Also applies to vShade Split.", OptionKeys = TrimToSewLineKey)]
    private const SeamTrim DefaultTrimToSewLine = SeamTrim.None; // None, Seam, or All; never changes the new cutting outline or notches.
    private static readonly SeamTrim ConfiguredDefaultTrimToSewLine = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultTrimToSewLine", DefaultTrimToSewLine); // Fallback before a vSettings command option is saved.
    [CommandChoicesAttribute("vPartSplit", "trimToSewLine", false, "None", "Seam", "All")]
    internal const string TrimToSewLineKey = "trimToSewLine"; // Saved named trim mode shared by vPartSplit and vShade Split.
    internal const string LegacyTrimToSewLineKey = "trimSeamPerimeterToSewLine"; // Previous boolean; true migrates to Seam, false to None.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultMode", "Mode index: 0 balances physical piece lengths; 1 fills each material width before the final remainder.", OptionKeys = "mode")] internal const int DefaultMode = 0; // Mode index: 0 balances physical piece lengths; 1 fills material width before the final remainder.

    internal static readonly int ConfiguredDefaultMode = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultMode", DefaultMode); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultLayout", "Layout index: 0 preserves original alignment; 1 aligns rotated copies side by side.", OptionKeys = "layout")] private const int DefaultLayout = 1; // Layout index: 0 preserves original alignment; 1 aligns rotated copies side by side.

    private static readonly int ConfiguredDefaultLayout = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultLayout", DefaultLayout); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultDistance", "Clear model-unit distance between neighboring final cut edges; zero permits touching edges.", OptionKeys = "distance")] private const double DefaultDistance = 1.0; // Clear model-unit distance between neighboring final cut edges; zero permits touching edges.

    private static readonly double ConfiguredDefaultDistance = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultDistance", DefaultDistance); // Resolved once from advanced defaults; restart Rhino after changes.
    private const int OriginalLayoutIndex = 0; // Fixed Original index in LayoutNames, independent of the default.
    [global::vTools.CommandChoicesAttribute("vPartSplit", "layout", true, "Original", "Horizontal")] private static readonly string[] LayoutNames = global::vTools.CommandChoices.Values(typeof(global::vTools.Commands.PartSplitWorkflow), nameof(LayoutNames)); // Available copy-arrangement modes; Horizontal retains the saved compact layout index.
    private const int EvenModeIndex = 0; // Fixed index of Even in ModeNames, independent of the configurable default mode.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultDirection", "Start/End fills from one end; Inward fills from outer ends; Outward fills from the center.", OptionKeys = "direction")] private const SplitDirection DefaultDirection = SplitDirection.Start; // Start/End fills from one end; Inward fills from outer ends; Outward fills from the center.

    private static readonly SplitDirection ConfiguredDefaultDirection = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultDirection", DefaultDirection); // Resolved once from advanced defaults; restart Rhino after changes.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultSyncSplits", "True adds, removes or replans splits around a moved cut to keep pieces within Width; false permits individual edits and prompts before placing oversized pieces.", OptionKeys = "syncSplits")]
    private const bool DefaultSyncSplits = false; // true constrains split moves to a fitting layout; false edits only the picked split.
    private static readonly bool ConfiguredDefaultSyncSplits = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultSyncSplits", DefaultSyncSplits); // Initial SyncSplits value until saved.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultAutoGoal", "MinimumSplits uses the fewest cuts; MinimumMaterial minimizes fitted roll length including spacing and can add cuts.", OptionKeys = "autoGoal")]
    private const AutoGoal DefaultAutoGoal = AutoGoal.MinimumSplits; // Initial goal: MinimumSplits or MinimumMaterial.
    private static readonly AutoGoal ConfiguredDefaultAutoGoal = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultAutoGoal", DefaultAutoGoal); // Initial AutoGoal until saved.
    [CommandChoicesAttribute("vPartSplit", "autoGoal", false, "MinimumSplits", "MinimumMaterial")]
    private static readonly string[] AutoGoalNames = CommandChoices.Values(typeof(PartSplitWorkflow), nameof(AutoGoalNames)); // Auto planner goals in enum order.
    [global::vTools.CommandChoicesAttribute("vPartSplit", "direction", false, "Start", "End", "Inward", "Outward")] private static readonly string[] DirectionNames = global::vTools.CommandChoices.Values(typeof(global::vTools.Commands.PartSplitWorkflow), nameof(DirectionNames)); // Per-part cut-placement and copy-order choices.
    [global::vTools.CommandChoicesAttribute("vPartSplit", "mode", true, "Even", "MaxWidth")] private static readonly string[] ModeNames = global::vTools.CommandChoices.Values(typeof(global::vTools.Commands.PartSplitWorkflow), nameof(ModeNames)); // Command-line values for the two split-spacing modes.
    private const double InitialLayoutGap = PlanarPartSplitter.DefaultGap; // Minimum model-unit separation used for the initial preview anchor.
    private const double IntermediateWidthLimit = double.MaxValue; // Manual-edit build sentinel; oversized output requires explicit confirmation before placement.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.CreateOversizedDefault", "true defaults the oversized-piece confirmation to CreateAnyway; false defaults to BackToSplits. Confirmation is always shown.")]
    private const bool CreateOversizedDefault = false; // false defaults to returning to split editing; true defaults to creating oversized pieces after confirmation.
    private static readonly bool ConfiguredCreateOversizedDefault = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.CreateOversizedDefault", CreateOversizedDefault); // Resolved once from vSettings; confirmation remains mandatory.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.OriginalSpacingPasses", "Maximum clearance-refinement passes for corner-ending splits in Original layout; 1 through 64.")]
    private const int OriginalSpacingPasses = 32; // Bisection passes to find non-overlapping finite-piece spacing; 1 through 64.
    private static readonly int ConfiguredOriginalSpacingPasses = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.OriginalSpacingPasses", OriginalSpacingPasses); // Resolved once from advanced defaults; restart Rhino after changes.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.AllowanceBooleanToleranceFactor", "Fraction of model tolerance for joining new allowances to nearly coincident original cut edges; greater than zero through one.")]
    private const double AllowanceBooleanToleranceFactor = 0.01; // Computational Boolean tolerance relative to model tolerance; greater than zero through one, without changing the document tolerance.
    private static readonly double ConfiguredAllowanceBooleanToleranceFactor = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.AllowanceBooleanToleranceFactor", AllowanceBooleanToleranceFactor); // Resolved once from advanced defaults; restart Rhino after changes.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.PickRadius", "Maximum screen-pixel distance for dragging the body of a split line; positive.")]
    private const double PickRadius = 14.0; // Maximum cursor distance in screen pixels for picking a cut body.
    private static readonly double ConfiguredPickRadius = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.PickRadius", PickRadius); // Resolved once from vSettings.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.EndpointPickRadius", "Screen-pixel radius around split endpoints for two-click movement; positive, independent of the line-body radius.")]
    private const double EndpointPickRadius = 18.0; // Screen-pixel endpoint hit radius; endpoint handles take precedence over line bodies.
    private static readonly double ConfiguredEndpointPickRadius = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.EndpointPickRadius", EndpointPickRadius); // Resolved once from vSettings.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.EndpointHandleSize", "Split endpoint marker diameter in screen pixels; positive integer.")]
    private const int EndpointHandleSize = 7; // Visible endpoint marker diameter in pixels; independent of zoom.
    private static readonly int ConfiguredEndpointHandleSize = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.EndpointHandleSize", EndpointHandleSize); // Resolved once from vSettings.
    private const int SplitReviewElevatorMode = 0; // Native mode sentinel: 0 disables Ctrl-based elevator constraints because Ctrl-click removes a split.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DragRefreshMilliseconds", "Minimum interval between clipped-preview updates while dragging.")] private const int DragRefreshMilliseconds = 30; // Minimum milliseconds between incremental panel rebuilds; zero updates every mouse event.

    private static readonly int ConfiguredDragRefreshMilliseconds = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DragRefreshMilliseconds", DragRefreshMilliseconds); // Resolved once from advanced defaults; restart Rhino after changes.
    private const bool AllowObjectSnaps = true; // true resolves native object snaps and displays snap cues while dragging cuts; false uses unsnapped points.
    private const int NormalAlignmentPasses = 6; // Maximum tangent-bisector updates for automatic and curve-guided cross-cuts; positive integer.
    private const int ConnectorRayDivisions = 16; // Number of planar rays for finding another outer edge when the nearest edge crosses finished material.
    private const double MinimumProgressCosine = 0.1; // Minimum absolute dot product of a local cut normal with the part's overall progression; zero through one.
    private const double LocalWidthReduction = 0.9; // Effective-width multiplier when a MaxWidth cross-cut panel is too wide; greater than zero and less than one.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.AutoFitStations", "Initial interval divisions for fit-box-based automatic splitting; 4 through 64. Higher values search more cut positions before exact validation.")]
    private const int AutoFitStations = 16; // Initial division count for fitted-width cut search; 4 through 64.
    private static readonly int ConfiguredAutoFitStations = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.AutoFitStations", AutoFitStations); // Resolved once from vSettings.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.AutoFitRefinementPasses", "Maximum continuous cut-position bisection passes per piece and direction; 1 through 40. Stops sooner at document tolerance.")]
    private const int AutoFitRefinementPasses = 20; // Bisection passes for maximal fitting intervals between sampled stations; 1 through 40.
    private static readonly int ConfiguredAutoFitRefinementPasses = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.AutoFitRefinementPasses", AutoFitRefinementPasses); // Resolved once from vSettings.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.FitWorkers", "Maximum worker threads for independent split-width fits, capped at available logical processors. One runs fits serially.")]
    private const int FitWorkers = 8; // Positive worker limit; 1 uses serial geometry fitting.
    private static readonly int ConfiguredFitWorkers = Math.Clamp(CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.FitWorkers", FitWorkers),1,System.Environment.ProcessorCount); // Resolved once from vSettings.
    private const int MaximumAutoFitRefinementPasses = 40; // Maximum bisection depth; bounds automatic refinement work.
    private const int MinimumAutoFitStations = 4; // Minimum useful subdivision count for fitted-width split search.
    private const int MaximumAutoFitStations = 64; // Maximum initial division count; bounds the automatic interval-search cost.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.CoverageToleranceFactor", "Model-tolerance times source perimeter accepted as nominal clipping-area error; positive multiplier.")] private const double CoverageToleranceFactor = 2.0; // Model-tolerance times source perimeter accepted as nominal clipping-area error; positive multiplier.

    private static readonly double ConfiguredCoverageToleranceFactor = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.CoverageToleranceFactor", CoverageToleranceFactor); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.PreviewAlpha", "Preview stroke opacity, zero invisible through 255 opaque.")] private const int PreviewAlpha = 200; // Preview stroke opacity, zero invisible through 255 opaque.

    private static readonly int ConfiguredPreviewAlpha = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.PreviewAlpha", PreviewAlpha); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.PreviewPointSize", "Preview point-marker diameter in screen pixels; positive integer.")] private const int PreviewPointSize = 3; // Preview point-marker diameter in screen pixels; positive integer.

    private static readonly int ConfiguredPreviewPointSize = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.PreviewPointSize", PreviewPointSize); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.BoundarySamples", "Number of samples for distinguishing original boundary curves from interior details; three or greater.")] private const int BoundarySamples = 17; // Number of samples for distinguishing original boundary curves from interior details; three or greater.

    private static readonly int ConfiguredBoundarySamples = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.BoundarySamples", BoundarySamples); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.BoundaryToleranceFactor", "Model-tolerance multiplier for suppressing duplicate boundary strokes.")] private const double BoundaryToleranceFactor = 2.0; // Model-tolerance multiplier for suppressing duplicate boundary strokes.

    private static readonly double ConfiguredBoundaryToleranceFactor = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.BoundaryToleranceFactor", BoundaryToleranceFactor); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.InitialLayoutGapFactor", "Multiplier of the initial preview gap between the source and copied layout.")] private const double InitialLayoutGapFactor = 4.0; // Multiplier of the initial preview gap between the source and copied layout.

    private static readonly double ConfiguredInitialLayoutGapFactor = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.InitialLayoutGapFactor", InitialLayoutGapFactor); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.CutPreviewColor", "RGB color for nominal source cut positions, without seam allowance.", "#FFFFA500")] private static readonly Color CutPreviewColor = global::vTools.CommandDefaults.GetColor("vPartSplit", "vTools.Commands.PartSplitWorkflow.CutPreviewColor", Color.Orange); // RGB color for nominal source cut positions, without seam allowance.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.InvalidCutPreviewColor", "RGB color for an endpoint position that cannot preserve valid, noncrossing split geometry.", "#FFFF0000")]
    private static readonly Color InvalidCutPreviewColor = CommandDefaults.GetColor("vPartSplit", "vTools.Commands.PartSplitWorkflow.InvalidCutPreviewColor", Color.Red); // RGB rejected-endpoint cue; invalid clicks do not accept or change the last valid panels.
    private const string ReferenceLayer = "Reference"; // Existing or new Rhino layer for nominal split cuts on the original part.
    private const string BoundaryName = "PartSplitBoundary"; // Object name for each new part's closed cutting perimeter.
    private const string CutName = "PartSplitCut"; // Object name for a Reference-layer split reaching the original cut perimeter.
    private const string SewName = "PartSplitSewLine"; // Object name for split sew lines spanning the output cut perimeter.
    private const string SewLayer = "PLOT"; // Existing or new Rhino layer for the split parts' sew lines.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.MinimumFinishedAreaRatio", "Minimum finished-loop/cut-loop area ratio for untagged PLOT loops; rejects small internal holes as a finished perimeter.")] private const double MinimumFinishedAreaRatio = 0.5; // Minimum finished-loop/cut-loop area ratio for untagged PLOT loops; rejects small internal holes as a finished perimeter.

    private static readonly double ConfiguredMinimumFinishedAreaRatio = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.MinimumFinishedAreaRatio", MinimumFinishedAreaRatio); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultLabel", "True labels the first matching notch per split using vNotches settings; false omits new seam labels.", OptionKeys = "label")]
    private const bool DefaultLabel = false; // true labels mating seams; false retains the unlabeled split workflow.
    private static readonly bool ConfiguredDefaultLabel = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultLabel", DefaultLabel); // Resolved once from advanced defaults.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultNotches", "true adds paired seam notches using vNotches settings; false omits seam notches independently of Label.",OptionKeys="notches")]
    private const bool DefaultNotches = true; // true creates matching start/end and intermediate seam notches; false retains labels only when Label is enabled.
    private static readonly bool ConfiguredDefaultNotches = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultNotches", DefaultNotches); // Initial Notches toggle, available at every stage.
    private const string SeamNotchType = "I"; // Split-seam notches are always straight slits, independent of vNotches' selected type.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.MiddleNotchThresholdInches", "Add at least one intermediate seam notch when the clear start-to-end span exceeds this many inches; nonnegative.")]
    private const double MiddleNotchThresholdInches = 40; // Clear span threshold in inches; longer seams receive intermediate matching notches.
    private static readonly double ConfiguredMiddleNotchThresholdInches = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.MiddleNotchThresholdInches", MiddleNotchThresholdInches); // Converted to document units at placement.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.MinimumNotchSpacingInches", "Preferred minimum spacing between intermediate seam notches in inches; positive and no greater than the maximum.")]
    private const double MinimumNotchSpacingInches = 20; // Minimum desired interval in inches for subdivided seams; short end-to-end spans are exempt.
    private static readonly double ConfiguredMinimumNotchSpacingInches = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.MinimumNotchSpacingInches", MinimumNotchSpacingInches); // Converted to document units at placement.
    [CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.MaximumNotchSpacingInches", "Maximum spacing between seam notches in inches; at least the configured minimum.")]
    private const double MaximumNotchSpacingInches = 48; // Maximum desired interval in inches for subdivided seams.
    private static readonly double ConfiguredMaximumNotchSpacingInches = CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.MaximumNotchSpacingInches", MaximumNotchSpacingInches); // Converted to document units at placement.
    private const string SeamLabelName = "PartSplitSeamLabel"; // Object name identifying new matching seam annotations.
    private const string ReferenceLabelName = "PartSplitReferenceLabel"; // Object name for opposing seam annotations on the retained source part's Reference layer.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.AllowanceLabelPositionFactor", "Fraction of Seam from the nominal split toward the allowance cut edge; zero through one.")] private const double AllowanceLabelPositionFactor = 0.5; // Fraction of Seam from the nominal split toward the allowance cut edge; zero through one.

    private static readonly double ConfiguredAllowanceLabelPositionFactor = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.AllowanceLabelPositionFactor", AllowanceLabelPositionFactor); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.LabelInsetHeightFactor", "Positive text-height inset into the finished panel only when Seam is zero.")] private const double LabelInsetHeightFactor = 1.0; // Positive text-height inset into the finished panel only when Seam is zero.

    private static readonly double ConfiguredLabelInsetHeightFactor = global::vTools.CommandDefaults.Get("vPartSplit", "vTools.Commands.PartSplitWorkflow.LabelInsetHeightFactor", LabelInsetHeightFactor); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultSewColor", "RGB sew-line color when PLOT must be created.", "#FF0F8A8A")] private static readonly Color DefaultSewColor = global::vTools.CommandDefaults.GetColor("vPartSplit", "vTools.Commands.PartSplitWorkflow.DefaultSewColor", Color.FromArgb(15,138,138)); // RGB sew-line color when PLOT must be created.
    private const string GroupPrefix = "vPartSplit_"; // Group-name prefix followed by a session identifier and one-based part number.
    private const string MetadataPrefix = "vPartSplit."; // User-string key prefix identifying source, session, part, width, and seam allowance.
    private const string NotchName = "Notch"; // Source object name exempting notch fragments from duplicate-perimeter suppression.
    private const string NotchRoleKey = "notch.object_role"; // Source metadata key whose "notch" value preserves notch geometry at boundary contacts.
    private const string Section = "vPartSplit";
    private static double _width = ConfiguredDefaultWidth;
    private static double _seam = ConfiguredDefaultSeam;
    private static SeamType _seamType = ConfiguredDefaultSeamType;
    private static bool _trimFinishedLines = ConfiguredDefaultTrimFinishedLines;
    private static bool _extendNewSewLinesToCut = ConfiguredDefaultExtendNewSewLinesToCut;
    private static SeamTrim _trimToSewLine = ConfiguredDefaultTrimToSewLine;
    private static int _mode = ConfiguredDefaultMode;
    private static int _layout = ConfiguredDefaultLayout;
    private static double _distance = ConfiguredDefaultDistance;
    private static SplitDirection _direction = ConfiguredDefaultDirection;
    private static bool _label = ConfiguredDefaultLabel;
    private static bool _notches = ConfiguredDefaultNotches;
    private static bool _syncSplits = ConfiguredDefaultSyncSplits;
    private static AutoGoal _autoGoal = ConfiguredDefaultAutoGoal;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Part,SourceDetails> SourceCache = new();

    private enum AutoGoal { MinimumSplits, MinimumMaterial }
    internal enum SeamType { Regular, Overlap }
    internal enum SeamTrim { None, Seam, All }

    private sealed record PlannedCuts(PlanarPartSplitter.Settings Settings,AutoGoal Goal,SeamType SeamType,bool TrimFinishedLines,
      CutGuides? Guides,PlanarPartSplitter.Proposal Proposal,List<LocalCut>? Cuts);

    private sealed class State(Part part) : IDisposable
    {
      private PlannedCuts? _lastPlan;
      internal Part Part { get; } = part;
      internal PlanarPartSplitter.Proposal Proposal { get; set; } = null!;
      internal List<Panel> Panels { get; set; } = [];
      internal List<LocalCut>? Cuts { get; set; }
      internal CutGuides? Guides { get; set; } // Null leaves automatic cut direction unconstrained.
      internal int ActiveCut { get; set; }
      internal bool Dragging { get; set; }
      internal SplitDirection Direction { get; set; } = _direction;
      internal MatchingLabels.Style? LabelStyle { get; set; }
      internal MatchingNotches.Settings? MarkerStyle {get;set;}
      internal bool MarkerNotches {get;set;}
      internal List<Panel>? LabelPanels { get; set; }
      internal string LabelStart { get; set; } = "";
      internal string NextLabel { get; set; } = "";
      internal string? LabelError { get; set; }
      internal PlanarPartSplitter.Proposal? CachedProposal;
      internal List<LocalCut>? CachedCuts;
      internal List<CutPreview> CutPreviews { get; } = [];
      internal OriginalSpacing? Spacing;
      internal bool MatchesPlan(PlanarPartSplitter.Settings settings,AutoGoal goal)=>
        _lastPlan is {} plan&&plan.Settings==settings&&plan.Goal==goal&&plan.SeamType==_seamType&&plan.TrimFinishedLines==_trimFinishedLines&&
        ReferenceEquals(plan.Guides,Guides)&&ReferenceEquals(plan.Proposal,Proposal)&&ReferenceEquals(plan.Cuts,Cuts);
      internal void RememberPlan(PlanarPartSplitter.Settings settings,AutoGoal goal)=>_lastPlan=new(settings,goal,_seamType,_trimFinishedLines,Guides,Proposal,Cuts);
      internal void ForgetPlan()=>_lastPlan=null;
      public void Dispose()
      {
        foreach(var panel in Panels)panel.Dispose();foreach(var cut in CutPreviews)cut.Dispose();Guides?.Dispose();
        if(SourceCache.TryGetValue(Part,out var source)){source.Dispose();SourceCache.Remove(Part);}
        Part.Dispose();
      }
    }
    private sealed record Output(List<Guid> Added, List<int> Groups, List<Guid> Copies)
    { internal Dictionary<string,string> NestSettings {get;init;}=[]; }
    private sealed class PlacementConfirmationPreview(Action<DisplayPipeline> draw) : DisplayConduit,IDisposable
    {
      protected override void DrawForeground(DrawEventArgs e)=>draw(e.Display);
      public void Dispose(){Enabled=false;}
    }
    private sealed record LocalCut(Plane Frame)
    {
      internal Point3d? Start {get;init;}
      internal Point3d? End {get;init;}
      internal Point3d? OuterStart {get;init;}
      internal Point3d? OuterEnd {get;init;}
      internal double? GuideStation {get;init;}
    }
    private sealed record CutGuides(Curve First,Curve Second) : IDisposable
    {
      private readonly bool _reverseSecond=First.PointAtStart.DistanceTo(Second.PointAtEnd)+First.PointAtEnd.DistanceTo(Second.PointAtStart)<
        First.PointAtStart.DistanceTo(Second.PointAtStart)+First.PointAtEnd.DistanceTo(Second.PointAtEnd);
      private readonly double _firstLength=First.GetLength(),_secondLength=Second.GetLength();
      internal double Length=>(_firstLength+_secondLength)*0.5;

      internal Plane Frame(Plane partPlane)
      {
        var first=First.PointAtEnd-First.PointAtStart;
        var second=Second.PointAtEnd-Second.PointAtStart;
        var along=first+(_reverseSecond?-second:second);
        along-=partPlane.Normal*(along*partPlane.Normal);
        if(!along.Unitize())return Plane.Unset;
        return new Plane(partPlane.ClosestPoint(First.PointAtStart),Vector3d.CrossProduct(along,partPlane.Normal),along);
      }

      internal LocalCut? At(double position,Curve boundary,Plane plane,double tolerance)
      {
        double fraction=position/Length;
        if(!First.NormalizedLengthParameter(fraction,out double a)||
           !Second.NormalizedLengthParameter(_reverseSecond?1-fraction:fraction,out double b))return null;
        var start=First.PointAt(a);var end=Second.PointAt(b);
        var origin=plane.ClosestPoint(start+(end-start)*0.5);
        var cut=GuidedCrossCut(First,Second,boundary,plane,origin,tolerance);
        if(cut==null)return null;
        if(cut.Frame.YAxis*First.TangentAt(a)<0)cut=ReverseCut(cut);
        return cut with{GuideStation=position};
      }

      internal bool IsCloserToFirst(Point3d point)
      {
        double DistanceTo(Curve curve)=>curve.ClosestPoint(point,out double t)?point.DistanceToSquared(curve.PointAt(t)):double.PositiveInfinity;
        return DistanceTo(First)<=DistanceTo(Second);
      }

      internal LocalCut? AtEndpoint(Part part,Curve boundary,Point3d point,bool firstSide,double tolerance,out Point3d anchor)
      {
        anchor=point;
        if(!boundary.ClosestPoint(point,out double parameter))return null;
        anchor=boundary.PointAt(parameter);
        bool onFinished=true;
        if(anchor.DistanceTo(point)>tolerance&&part.Outline.ClosestPoint(point,out double outerParameter))
        {
          var outer=part.Outline.PointAt(outerParameter);
          if(outer.DistanceTo(point)<=tolerance){anchor=outer;onFinished=false;}
        }
        var cut=GuidedCrossCut(First,Second,boundary,part.Plane,anchor,tolerance,firstSide,onFinished);
        if(cut==null)return null;
        if(!onFinished)cut=cut with{OuterStart=anchor};
        var center=cut.Frame.Origin;
        if(First.ClosestPoint(center,out double a)&&cut.Frame.YAxis*First.TangentAt(a)<0)cut=ReverseCut(cut);
        double station=StationAt(center);
        return double.IsFinite(station)?cut with{GuideStation=station}:null;
      }

      internal double StationAt(Point3d point)
      {
        double Fraction(Curve curve,double length,bool reverse)
        {
          if(length<=0||!curve.ClosestPoint(point,out double t))return double.NaN;
          double fraction=t<=curve.Domain.T0?0:t>=curve.Domain.T1?1:
            Math.Clamp(curve.GetLength(new Interval(curve.Domain.T0,t))/length,0,1);
          return reverse?1-fraction:fraction;
        }
        return Length*(Fraction(First,_firstLength,false)+Fraction(Second,_secondLength,_reverseSecond))*0.5;
      }

      public void Dispose(){First.Dispose();Second.Dispose();}
    }
    private sealed record SourceItem(Item Item,BoundingBox Bounds,bool CutEdge,bool FinishedEdge);
    private sealed record SourceDetails(List<SourceItem> Items,double Area,Curve? FinishedBoundary) : IDisposable
    {
      internal double NominalArea {get;init;}=Area; // Finished-boundary area when available; otherwise the outer cutting area.
      internal double Tolerance {get;init;}
      public void Dispose(){FinishedBoundary?.Dispose();GC.SuppressFinalize(this);}
      ~SourceDetails(){FinishedBoundary?.Dispose();}
    }
    private sealed record OriginalSpacing(List<Panel> Panels,double Seam,double Distance,Vector3d[] Offsets);
    private sealed record FittedInterval(PlanarFit.Fit Fit,double Length);
    private sealed record CutHit(int Seam,int Endpoint,double Distance); // Endpoint: 0=start, 1=end, -1=line body.
    private sealed record CutPreview(Curve Line,List<Curve> Segments) : IDisposable
    { public void Dispose(){Line.Dispose();foreach(var segment in Segments)segment.Dispose();} }
    private sealed record CutLayout(PlanarPartSplitter.Proposal Proposal,List<LocalCut>? Cuts,int ActiveCut);
    private sealed record SplitMoveEdit(State State,CutLayout Before,CutLayout After);
    private sealed record SplitHistoryRequest(bool Redo);

    private static bool SameCutLayout(Part part,CutLayout before,CutLayout after,double tolerance)
    {
      if(ReferenceEquals(before.Proposal,after.Proposal)&&ReferenceEquals(before.Cuts,after.Cuts))return true;
      if(before.Proposal.Seams.Count!=after.Proposal.Seams.Count)return false;
      bool SameEnd(Point3d? a,Point3d? b)=>a.HasValue==b.HasValue&&(!a.HasValue||a.Value.DistanceTo(b!.Value)<=tolerance);
      for(int index=0;index<before.Proposal.Seams.Count;index++)
      {
        var oldCut=before.Cuts?[index];var newCut=after.Cuts?[index];
        if(oldCut!=null&&ReferenceEquals(oldCut,newCut))continue;
        using var a=SplitLine(part,before.Proposal,before.Cuts,index,tolerance);
        using var b=SplitLine(part,after.Proposal,after.Cuts,index,tolerance);
        if(a==null||b==null)return false;
        bool same=SameEnd(a.PointAtStart,b.PointAtStart)&&SameEnd(a.PointAtEnd,b.PointAtEnd)&&
          SameEnd(oldCut?.OuterStart,newCut?.OuterStart)&&SameEnd(oldCut?.OuterEnd,newCut?.OuterEnd);
        bool reversed=SameEnd(a.PointAtStart,b.PointAtEnd)&&SameEnd(a.PointAtEnd,b.PointAtStart)&&
          SameEnd(oldCut?.OuterStart,newCut?.OuterEnd)&&SameEnd(oldCut?.OuterEnd,newCut?.OuterStart);
        if(!same&&!reversed)return false;
      }
      return true;
    }

    private sealed class CutMove : IDisposable
    {
      private readonly State _state;
      private readonly PlanarPartSplitter.Proposal _beforeProposal;
      private readonly List<LocalCut>? _beforeCuts;
      private readonly List<Panel> _beforePanels;
      private readonly int _beforeActive;
      private readonly int _originalSeam;
      private readonly Plane _frame;
      private readonly double _grabY,_seamY,_tolerance;
      private readonly double _guideStation,_grabStation;
      private readonly bool? _guideSide;
      private LocalCut? _guidedAttempt;
      private LocalCut? _previewCut;
      private Point3d? _guideAnchor;
      private Point3d _lastAttempt=Point3d.Unset;
      private Vector3d _orthoDirection=Vector3d.Unset;
      private Point3d _orthoEndpoint=Point3d.Unset;
      private bool _valid,_lastAttemptSolved,_accepted,_disposed;
      internal int Seam {get;private set;}
      internal bool Pivoting {get;}
      internal bool Guided=>_state.Guides!=null;
      internal bool GuideOnlyWhileMoving=>Pivoting||_syncSplits||_beforePanels.Any(panel=>panel.Finite);
      internal Point3d Pivot {get;}
      internal Point3d Candidate=>_guideAnchor??_lastAttempt;
      internal bool Valid=>_valid;
      internal CutMove(State state,int seam,Point3d grab,bool pivoting,double tolerance)
      {
        _state=state;Seam=_originalSeam=seam;Pivoting=pivoting;_tolerance=tolerance;
        _beforeProposal=state.Proposal;_beforeCuts=state.Cuts;_beforePanels=state.Panels;_beforeActive=state.ActiveCut;
        var cut=CachedCutPreviews(state,tolerance)[seam].Line;grab=state.Part.Plane.ClosestPoint(grab);
        _frame=state.Cuts?[seam].Frame??state.Proposal.Frame;_seamY=state.Cuts==null?state.Proposal.Seams[seam]:0;
        _grabY=PlanarPartSplitter.FrameY(_frame,grab);
        Pivot=grab.DistanceTo(cut.PointAtStart)<=grab.DistanceTo(cut.PointAtEnd)?cut.PointAtEnd:cut.PointAtStart;
        if(state.Guides is {} guides)
        {
          _guideSide=pivoting?guides.IsCloserToFirst(grab):null;
          _grabStation=guides.StationAt(grab);
          _guideStation=_beforeCuts?[seam].GuideStation??guides.StationAt(cut.PointAtNormalizedLength(0.5));
        }
        state.ActiveCut=seam;state.Dragging=true;
      }
      internal bool Update(Point3d point,bool previewOnly=false)
      {
        if(_disposed||!point.IsValid)return false;
        var projected=_state.Part.Plane.ClosestPoint(point);
        if(Pivoting&&!Guided)
        {
          var boundary=SplitBoundary(_state.Part,_tolerance);
          if(boundary.ClosestPoint(projected,out double parameter))projected=boundary.PointAt(parameter);
        }
        return UpdateCandidate(projected,previewOnly);
      }
      internal bool UpdateOrtho(Point3d point,Plane cplane,bool previewOnly=false)
      {
        if(Guided)return Update(point,previewOnly);
        if(_disposed||!point.IsValid)return false;
        var direction=OrthoCutDirection(_state.Part.Plane,cplane,point-Pivot);
        if(direction.IsValid&&direction!=_orthoDirection)
        {
          _orthoDirection=direction;
          _orthoEndpoint=OrthoCutEndpoint(SplitBoundary(_state.Part,_tolerance),Pivot,direction,_tolerance);
        }
        if(direction.IsValid&&_orthoEndpoint.IsValid)return UpdateCandidate(_orthoEndpoint,previewOnly);
        _previewCut=null;_lastAttempt=Point3d.Unset;return _valid=false;
      }
      internal void DrawGuide(DisplayPipeline display)
      {
        if(_previewCut is not {} candidate)return;
        if(candidate is {Start:{} start,End:{} end})display.DrawLine(start,end,CutPreviewColor);
        else
        {
          using var line=PlanarPartSplitter.Seam(SplitBoundary(_state.Part,_tolerance),candidate.Frame,0,_tolerance);
          if(line!=null)PreviewDisplay.DrawCurve(display,line,CutPreviewColor);
        }
      }
      private bool UpdateCandidate(Point3d projected,bool previewOnly)
      {
        if(_lastAttempt.IsValid&&_lastAttempt.DistanceTo(projected)<=RhinoMath.ZeroTolerance&&_lastAttemptSolved==!previewOnly)return _valid;
        _lastAttempt=projected;_lastAttemptSolved=!previewOnly;_valid=false;_guidedAttempt=null;_guideAnchor=null;_previewCut=null;
        LocalCut candidate;
        if(_state.Guides is {} guides)
        {
          var part=_state.Part;
          var boundary=SplitBoundary(part,_tolerance);
          LocalCut? cut;
          if(_guideSide is bool firstSide)
          {
            cut=guides.AtEndpoint(part,boundary,projected,firstSide,_tolerance,out var anchor);
            _guideAnchor=anchor;
          }
          else
          {
            double station=_guideStation+(guides.StationAt(projected)-_grabStation);
            if(!double.IsFinite(station)||station<=_tolerance||station>=guides.Length-_tolerance)return false;
            cut=guides.At(station,boundary,part.Plane,_tolerance);
          }
          if(cut==null)return false;
          candidate=_guidedAttempt=cut;
        }
        else
        {
          var target=Pivoting?Pivot:_frame.PointAt(0,_seamY+PlanarPartSplitter.FrameY(_frame,projected)-_grabY);
          var direction=projected-Pivot;
          if(Pivoting&&direction.Length<=_tolerance)return false;
          if(Pivoting&&direction*_frame.XAxis<0)direction=-direction;
          var across=Pivoting?direction:_frame.XAxis;if(!across.Unitize())return false;
          candidate=new LocalCut(new Plane(Pivoting?Pivot:target,across,Vector3d.CrossProduct(_state.Part.Plane.Normal,across)))
            {Start=Pivoting?Pivot:null,End=Pivoting?projected:null};
        }
        if(previewOnly){_previewCut=candidate;return _valid=true;}
        if(_syncSplits&&!Guided)
        {
          if(!TryPlanSyncedMove(_state,_beforeProposal,_beforeCuts,_beforePanels,_originalSeam,candidate,_tolerance,
              out var next,out var synced,out var fitted,out int active))return false;
          ReplacePanelsCore(_state,fitted,_beforePanels);
          _state.Proposal=next;_state.Cuts=synced;_state.ActiveCut=Seam=active;
          return _valid=true;
        }
        var local=_state.Cuts??_state.Proposal.Seams.Select(position=>new LocalCut(
          new Plane(_state.Proposal.Frame.PointAt(0,position),_state.Proposal.Frame.XAxis,_state.Proposal.Frame.YAxis))).ToList();
        var cuts=local.ToList();cuts[Seam]=candidate;
        var panels=BuildLocalPanelsCore(_state.Part,_state.Proposal,cuts,EditingSettings(_state,_tolerance),_tolerance,out _,_state.Cuts==null?null:_state.Panels,Seam);
        if(panels.Count==0)return false;
        ReplacePanelsCore(_state,panels,_beforePanels);_state.Cuts=cuts;
        if(Guided)_state.Proposal=_beforeProposal with{Seams=cuts.Select(cut=>PlanarPartSplitter.FrameY(_beforeProposal.Frame,cut.Frame.Origin)).ToList()};
        return _valid=true;
      }
      internal bool Accept(bool allowLastValid=false)
      {
        var pinned=_guidedAttempt??(allowLastValid&&!ReferenceEquals(_state.Cuts,_beforeCuts)?_state.Cuts?[Seam]:null);
        if(_syncSplits&&_state.Guides is {} guides&&pinned!=null&&(_guidedAttempt!=null&&!_valid||!FitsWidth(_state,_tolerance)))
        {
          // Refit only the confirmed station. Previewing every pointer event must not run the full width search.
          if(!TryFittedCrossCuts(_state.Part,Settings(_state.Direction),_tolerance,out var proposal,out var cuts,out var panels,guides,pinned))return false;
          int index=cuts!.IndexOf(pinned);
          if(index<0){foreach(var panel in panels)panel.Dispose();return false;}
          ReplacePanelsCore(_state,panels,_beforePanels);
          _state.Proposal=proposal;_state.Cuts=cuts;_state.ActiveCut=Seam=index;
          _valid=true;
        }
        if(!_valid&&!allowLastValid)return false;
        return _accepted=true;
      }
      internal SplitMoveEdit? HistoryEntry()
      {
        if(!_accepted)return null;
        var before=new CutLayout(_beforeProposal,_beforeCuts,_beforeActive);
        var after=new CutLayout(_state.Proposal,_state.Cuts,_state.ActiveCut);
        return SameCutLayout(_state.Part,before,after,_tolerance)?null:new SplitMoveEdit(_state,before,after);
      }
      public void Dispose()
      {
        if(_disposed)return;_disposed=true;
        if(_accepted)
        {foreach(var panel in _beforePanels)if(!_state.Panels.Contains(panel))panel.Dispose();}
        else
        {
          foreach(var panel in _state.Panels)if(!_beforePanels.Contains(panel))panel.Dispose();
          _state.Proposal=_beforeProposal;_state.Cuts=_beforeCuts;_state.Panels=_beforePanels;_state.ActiveCut=_beforeActive;_state.LabelPanels=null;
        }
        _state.Dragging=false;
      }
    }
    private static Vector3d OrthoCutDirection(Plane partPlane,Plane cplane,Vector3d displacement)
    {
      var normal=partPlane.Normal;
      var x=cplane.XAxis-normal*(cplane.XAxis*normal);
      if(x.Length<=RhinoMath.ZeroTolerance||!x.Unitize())
      {
        var projectedY=cplane.YAxis-normal*(cplane.YAxis*normal);
        x=Vector3d.CrossProduct(projectedY,normal);
        if(!x.Unitize())x=partPlane.XAxis;
      }
      var y=Vector3d.CrossProduct(normal,x);
      double horizontal=displacement*x,vertical=displacement*y;
      if(Math.Max(Math.Abs(horizontal),Math.Abs(vertical))<=RhinoMath.ZeroTolerance)return Vector3d.Unset;
      return Math.Abs(horizontal)>=Math.Abs(vertical)?x*Math.Sign(horizontal):y*Math.Sign(vertical);
    }
    private static Point3d OrthoCutEndpoint(Curve boundary,Point3d pivot,Vector3d direction,double tolerance)
    {
      using var hits=Intersection.CurveLine(boundary,new Line(pivot,pivot+direction),tolerance,tolerance);
      if(hits==null)return Point3d.Unset;
      double closest=double.PositiveInfinity;Point3d endpoint=Point3d.Unset;
      foreach(var hit in hits)
      {
        if(!hit.IsPoint)continue;
        double distance=(hit.PointB-pivot)*direction;
        if(distance<=tolerance||distance>=closest)continue;
        closest=distance;endpoint=hit.PointB;
      }
      return endpoint;
    }

    private sealed record SeamLabel(int Seam, int Segment, string Value, TextEntity Text)
    {internal SeamMarker? Marker {get;init;}}
    private sealed record SeamMarker(int Seam,int Segment,string Value,Guid Match,Curve Source,double Length,
      Vector3d Direction,List<Curve> Geometry,MatchingNotches.Settings Style,Color Color) : IDisposable
    {
      internal Point3d? CutAnchor {get;init;}
      public void Dispose(){Source.Dispose();foreach(var curve in Geometry)curve.Dispose();}
    }
    private sealed class Panel(Curve cut, BoundingBox bounds, List<Curve> preview, int bandIndex) : IDisposable
    {
      internal Curve Cut { get; } = cut;
      internal BoundingBox Bounds { get; } = bounds;
      internal int BandIndex { get; } = bandIndex;
      internal Plane Frame { get; set; } = Plane.Unset;
      internal double NominalArea { get; set; }
      internal HashSet<int> Seams {get;}=[];
      internal bool Finite {get;init;}
      internal PlanarFit.Fit? CompactFit { get; set; }
      internal Plane CompactSeed { get; set; } = Plane.Unset;
      internal double CompactWidth { get; set; } = double.NaN; // NaN means no width-specific compact layout has been cached.
      internal bool CompactRefined { get; set; }
      internal PlanarFit.Fit? EditingFit { get; set; } // Accepted rotated box when the cut-derived height alone exceeds Width.
      internal double EditingFitLimit { get; set; } = double.NaN; // Document-unit Width used for the cached fit; NaN means untested.
      internal double EditingFitTolerance { get; set; } = double.NaN; // Document-unit tolerance used by the cached fit.
      internal List<Curve> Preview { get; } = preview;
      internal List<Item> Details { get; } = [];
      internal List<Curve> SewLines { get; } = [];
      internal List<Line> FinishedTrimDividers { get; } = []; // Nominal split spans, without cut-edge extensions or overlap offsets.
      internal List<Curve> OffsetSewOrigins { get; } = [];
      internal List<(Curve Line,Vector3d Inward)> DetailSewTrims { get; } = []; // Owns the cut-edge-to-cut-edge dividers for trimming other details.
      internal List<SeamLabel> Labels { get; } = [];
      internal List<SeamMarker> Markers {get;}=[];
      public void Dispose()
      {
        Cut.Dispose(); foreach (var curve in Preview) curve.Dispose();
        foreach (var curve in SewLines) curve.Dispose();
        foreach (var (line,_) in DetailSewTrims) line.Dispose();
        foreach (var curve in OffsetSewOrigins) curve.Dispose();
        foreach (var label in Labels) label.Text.Dispose();
        foreach(var marker in Markers)marker.Dispose();
        foreach (var item in Details) item.Geometry.Dispose();
      }
    }
    private sealed record Options(OptionDouble Width, OptionDouble Seam, int ModeIndex,
       OptionDouble Distance, int LayoutIndex, int AutoIndex, int DirectionIndex, OptionToggle Label, int StartLabelIndex, int AddSplitIndex,int FollowCurvesIndex,OptionToggle FollowCurves,OptionToggle Notches,OptionToggle SyncSplits,int SeamTypeIndex,OptionToggle TrimFinishedLines);

    private static double CutAllowance(double seam,SeamType type)=>type==SeamType.Overlap?seam/2:seam;
    private static double SewInset(double cutAllowance)=>_seamType==SeamType.Overlap?cutAllowance:0;

    private static PlanarPartSplitter.Settings Settings(SplitDirection? direction=null) => new(_width, CutAllowance(_seam,_seamType), Gap: _distance,
      Spacing: _mode == EvenModeIndex ? PlanarPartSplitter.SpacingMode.Even : PlanarPartSplitter.SpacingMode.MaxWidth)
      { Direction=direction??_direction };

    private static void Load() => ToolsOptionStore.Read<int>(Section, section =>
    {
      _width = ToolsOptionStore.TryGetDouble(section, "width", out var width) ? width : ConfiguredDefaultWidth;
      _seam = ToolsOptionStore.TryGetDouble(section, "seam", out var seam) ? seam : ConfiguredDefaultSeam;
      _seamType = ToolsOptionStore.TryGetString(section,"seamType",out var type)&&Enum.TryParse<SeamType>(type,true,out var parsedType)&&Enum.IsDefined(parsedType)?parsedType:ConfiguredDefaultSeamType;
      _trimFinishedLines = ToolsOptionStore.TryGetBool(section,TrimFinishedLinesKey,out var trimFinished)?trimFinished:ConfiguredDefaultTrimFinishedLines;
      _extendNewSewLinesToCut = ToolsOptionStore.TryGetBool(section,ExtendNewSewLinesToCutKey,out var extendSew)?extendSew:ConfiguredDefaultExtendNewSewLinesToCut;
      _trimToSewLine = ToolsOptionStore.TryGetString(section,TrimToSewLineKey,out var trimMode)&&
        Enum.TryParse<SeamTrim>(trimMode,true,out var parsedTrim)&&Enum.IsDefined(parsedTrim)?parsedTrim:
        ToolsOptionStore.TryGetBool(section,LegacyTrimToSewLineKey,out var legacyTrim)?(legacyTrim?SeamTrim.Seam:SeamTrim.None):ConfiguredDefaultTrimToSewLine;
      _mode = ToolsOptionStore.TryGetDouble(section, "mode", out var mode) && mode >= 0 && mode < ModeNames.Length && mode == Math.Truncate(mode) ? (int)mode : ConfiguredDefaultMode;
      _layout = ToolsOptionStore.TryGetDouble(section,"layout",out var layout) && layout>=0 && layout<LayoutNames.Length && layout==Math.Truncate(layout) ? (int)layout : ConfiguredDefaultLayout;
      _distance = ToolsOptionStore.TryGetDouble(section,"distance",out var distance) && double.IsFinite(distance) && distance>=0 ? distance : ConfiguredDefaultDistance;
      _direction = ToolsOptionStore.TryGetString(section,"direction",out var direction)&&Enum.TryParse<SplitDirection>(direction,true,out var parsed)&&Enum.IsDefined(parsed)?parsed:ConfiguredDefaultDirection;
      _label = ToolsOptionStore.TryGetBool(section,"label",out var label) ? label : ConfiguredDefaultLabel;
      _notches = ToolsOptionStore.TryGetBool(section,"notches",out var notches) ? notches : ConfiguredDefaultNotches;
      _syncSplits = ToolsOptionStore.TryGetBool(section,"syncSplits",out var sync) ? sync : ConfiguredDefaultSyncSplits;
      _autoGoal = ToolsOptionStore.TryGetString(section,"autoGoal",out var goal)&&Enum.TryParse<AutoGoal>(goal,true,out var parsedGoal)&&Enum.IsDefined(parsedGoal)?parsedGoal:ConfiguredDefaultAutoGoal;
      return 0;
    });

    private static void Save(bool saveSeamType) => ToolsOptionStore.Update(Section, section =>
    { section["width"] = _width; section["seam"] = _seam; section["mode"] = _mode;
    if(saveSeamType)section["seamType"]=_seamType.ToString();
    section["layout"] = _layout; section["distance"] = _distance; section["direction"] = _direction.ToString(); section["label"] = _label;section["notches"]=_notches; section["syncSplits"]=_syncSplits;
    section["autoGoal"]=_autoGoal.ToString();section[TrimFinishedLinesKey]=_trimFinishedLines; });

    private static bool ValidOptions(double width, double seam,SeamType type) =>
      double.IsFinite(width) && double.IsFinite(seam) && seam >= 0 && width > 2 * CutAllowance(seam,type) + RhinoMath.ZeroTolerance;

    private static Options AddOptions(GetBaseClass getter, double tolerance, bool editing = false, SplitDirection? direction = null, string? startLabel = null,bool followCurves=false)
    {
      var width = new OptionDouble(_width, tolerance, double.MaxValue);
      var seam = new OptionDouble(_seam, 0, double.MaxValue);
      getter.AddOptionDouble("Width", ref width);
      getter.AddOptionDouble("Seam", ref seam);
      int seamType=getter.AddOptionList("SeamType",SeamTypeNames,(int)_seamType);
      var trimFinishedLines=new OptionToggle(_trimFinishedLines,"Off","On");
      getter.AddOptionToggle("TrimFinishedLines",ref trimFinishedLines);
      var label = new OptionToggle(_label,"No","Yes"); getter.AddOptionToggle("Label",ref label);
      var notches = new OptionToggle(_notches,"No","Yes");getter.AddOptionToggle("Notches",ref notches);
      var sync = new OptionToggle(_syncSplits,"No","Yes");getter.AddOptionToggle("SyncSplits",ref sync);
      int startLabelIndex=getter.AddOption("StartLabel",startLabel??MatchingLabels.DefaultValue);
      int mode = getter.AddOptionList("Mode", ModeNames, _mode);
      var distance = new OptionDouble(_distance,0,double.MaxValue);
      getter.AddOptionDouble("Distance",ref distance);
      int layout = getter.AddOptionList("Layout",LayoutNames,_layout);
      int auto=getter.AddOptionList("Auto",AutoGoalNames,(int)_autoGoal);
      int directionIndex=getter.AddOptionList("Direction",DirectionNames,(int)(direction??_direction));
      int addSplit=editing?getter.AddOption("AddSplit"):-1;
      var follow=new OptionToggle(followCurves,"No","Yes");
      int followCurvesIndex=editing?getter.AddOptionToggle("FollowCurves",ref follow):-1;
      getter.AcceptNumber(true, false);
      return new Options(width, seam, mode, distance, layout, auto, directionIndex, label, startLabelIndex, addSplit,followCurvesIndex,follow,notches,sync,seamType,trimFinishedLines);
    }

    private static bool ReadOptions(RhinoDoc doc, GetBaseClass getter, GetResult result, Options options)
    {
      if(result==GetResult.Option&&getter.Option()?.Index==options.StartLabelIndex)
      {
        var current=MatchingLabels.Read(doc).Value;
        string value=current;
        if(RhinoGet.GetString("Starting seam label",false,ref value)!=Result.Success) return false;
        value=LabelSequences.NormalizeValue(value);
        if(string.IsNullOrWhiteSpace(value)) return false;
        if(!MatchingLabels.Advance(doc,current,value))
        { RhinoApp.WriteLine("vPartSplit: starting label could not be saved; see the diagnostic log."); return false; }
      }
      var width = result == GetResult.Number ? getter.Number() : options.Width.CurrentValue;
      var seam = options.Seam.CurrentValue;
      var type=result==GetResult.Option&&getter.Option()?.Index==options.SeamTypeIndex?
        (SeamType)getter.Option().CurrentListOptionIndex:_seamType;
      if (!ValidOptions(width, seam,type) || !double.IsFinite(options.Distance.CurrentValue) || options.Distance.CurrentValue<0)
      { RhinoApp.WriteLine("vPartSplit: Width must exceed {0}; Seam and Distance cannot be negative.",type==SeamType.Overlap?"Seam":"twice Seam"); return false; }
      _width = width; _seam = seam; _seamType=type;
      _trimFinishedLines=options.TrimFinishedLines.CurrentValue;
      _label = options.Label.CurrentValue;
      _notches = options.Notches.CurrentValue;
      _syncSplits = options.SyncSplits.CurrentValue;
      _distance = options.Distance.CurrentValue;
      if (result == GetResult.Option && getter.Option()?.Index == options.ModeIndex)
        _mode = getter.Option().CurrentListOptionIndex;
      if (result == GetResult.Option && getter.Option()?.Index == options.LayoutIndex)
        _layout = getter.Option().CurrentListOptionIndex;
      if (result == GetResult.Option && getter.Option()?.Index == options.DirectionIndex)
        _direction = (SplitDirection)getter.Option().CurrentListOptionIndex;
      if (result == GetResult.Option && getter.Option()?.Index == options.AutoIndex)
        _autoGoal = (AutoGoal)getter.Option().CurrentListOptionIndex;
      return true;
    }

    internal static Result Run(RhinoDoc doc,IReadOnlyList<Guid>? sources=null,double? initialWidth=null,Action<double>? beginPlacement=null,
      SeamType? initialSeamType=null,Action<SeamType>? saveSeamType=null)
    {
      Load();
      double tolerance=Math.Max(doc.ModelAbsoluteTolerance,RhinoMath.ZeroTolerance);
      if(initialSeamType is {} type)_seamType=type;
      if(initialWidth is double width&&ValidOptions(width,_seam,_seamType))_width=width;
      if(!ValidOptions(_width,_seam,_seamType)){_width=ConfiguredDefaultWidth;_seam=ConfiguredDefaultSeam;}
      void SaveOptions()
      {
        Save(initialSeamType==null);
        saveSeamType?.Invoke(_seamType);
      }
      IReadOnlyList<Guid> ids;
      if(sources==null)
      {
        Options? selectionOptions=null;
        ids=PlanarPartSelection.Pick(doc,"Select parts to split",
          getter=>selectionOptions=AddOptions(getter,tolerance,startLabel:MatchingLabels.Read(doc).Value),
          (getter,result)=> { if(ReadOptions(doc,getter,result,selectionOptions!)) SaveOptions(); },out var selectionResult);
        if(selectionResult!=Result.Success)return selectionResult;
      }
      else ids=sources;
      if(ids.Count==0) return Result.Cancel;
      var states=PlanarPartSelection.Capture(doc,ids,tolerance).Select(part=>new State(part)).ToList();
      if(states.Count==0) { RhinoApp.WriteLine("vPartSplit: no closed planar parts found; selection retained."); return Result.Nothing; }
      using var highlight=new PreviewDisplay.ObjectHighlighter(doc);
      var undoMoves=new List<SplitMoveEdit>();
      var redoMoves=new List<SplitMoveEdit>();
      Curve? hoverGeometry=null;
      Guid hoverId=Guid.NewGuid();
      int active=0;
      var cplane=doc.Views.ActiveView?.ActiveViewport.ConstructionPlane()??states[0].Part.Plane;
      var bounds=BoundingBox.Empty;
      foreach(var state in states) bounds.Union(state.Part.Outline.GetBoundingBox(cplane));
      var anchor=cplane.PointAt(bounds.Max.X+Math.Max(_distance,InitialLayoutGap)*ConfiguredInitialLayoutGapFactor,bounds.Min.Y);
      bool committed=false;
      MatchingLabels.Style ReadSplitLabelStyle()=>MatchingLabels.Read(doc) with{Prefix=MatchingLabels.DefaultPrefix};
      var labelStyle=ReadSplitLabelStyle();
      void RefreshLabels(RhinoDoc changed)
      { if(changed.RuntimeSerialNumber==doc.RuntimeSerialNumber) { labelStyle=ReadSplitLabelStyle(); doc.Views.Redraw(); } }
      void ClearHover() { if(hoverGeometry==null)return;highlight.SetObjects([]); hoverGeometry.Dispose(); hoverGeometry=null; }
      void ForgetMoves(State state)
      {
        undoMoves.RemoveAll(edit=>edit.State==state);
        redoMoves.RemoveAll(edit=>edit.State==state);
      }
      void ApplyMoveHistory(bool redo)
      {
        var from=redo?redoMoves:undoMoves;
        var to=redo?undoMoves:redoMoves;
        if(from.Count==0)return;
        var edit=from[^1];
        var state=edit.State;
        var layout=redo?edit.After:edit.Before;
        var settings=EditingSettings(state,tolerance);
        var panels=layout.Cuts==null?BuildPanels(state.Part,layout.Proposal,settings,tolerance):
          BuildLocalPanels(state.Part,layout.Proposal,layout.Cuts,settings,tolerance,out _);
        if(panels.Count==0)
        { RhinoApp.WriteLine("vPartSplit: could not restore the split move; current preview retained.");return; }
        ClearHover();
        ReplacePanels(state,panels);
        state.Proposal=layout.Proposal;state.Cuts=layout.Cuts;state.ActiveCut=layout.ActiveCut;
        active=states.IndexOf(state);
        from.RemoveAt(from.Count-1);to.Add(edit);
        doc.Views.Redraw();
      }
      (GetResult Result,bool? Redo) ReadSplitInput(GetPoint getter,bool onMouseUp=false)
      {
        getter.AcceptCustomMessage(true);
        using var shortcuts=new LocalUndoRedoShortcutSession(Section,redo=>new SplitHistoryRequest(redo));
        var result=getter.Get(onMouseUp);
        if(result==GetResult.CustomMessage&&getter.CustomMessage() is SplitHistoryRequest history)return(result,history.Redo);
        return(result,null);
      }
      void Hover(int partIndex,int seamIndex)
      {
        ClearHover();
        if(partIndex<0||seamIndex<0) return;
        var state=states[partIndex];
        state.ActiveCut=seamIndex;
        hoverGeometry=SplitLine(state.Part,state.Proposal,state.Cuts,seamIndex,tolerance);
        if(hoverGeometry!=null) highlight.SetObjects([hoverId],new Dictionary<Guid,GeometryBase>{{hoverId,hoverGeometry}});
      }
      (int Part,int Seam,int Endpoint) Find(RhinoViewport viewport,int x,int y)
      {
        int selected=-1;CutHit? best=null;
        for(int index=0;index<states.Count;index++)
        {
          var state=states[index];
          var hit=FindCutHit(viewport,x,y,CachedCutPreviews(state,tolerance));
          if(hit!=null&&BetterHit(hit,best)){best=hit;selected=index;}
        }
        return best==null?(-1,-1,-1):(selected,best.Seam,best.Endpoint);
      }
      bool PlanWithFeedback(State state,PlanarPartSplitter.Proposal? initial,PlanarPartSplitter.Settings settings,bool automatic,
        out PlanarPartSplitter.Proposal proposal,out List<LocalCut>? cuts,out List<Panel> panels)
      {
        if(state.Guides is not {} guides)
          return PlanCrossCuts(state.Part,initial,settings,tolerance,automatic,out proposal,out cuts,out panels);

        using var preview=new PlacementConfirmationPreview(display=>DrawBatch(display,doc,states,cplane,anchor,tolerance,labelStyle)){Enabled=true};
        using var selected=new PreviewDisplay.ObjectHighlighter(doc){RedrawOnChange=false};
        var curves=new Dictionary<Guid,GeometryBase>{{Guid.NewGuid(),guides.First},{Guid.NewGuid(),guides.Second}};
        string prompt=RhinoApp.CommandPrompt;
        try
        {
          selected.SetObjects(curves.Keys,curves);
          SetSplitPlanningPrompt("Planning guided splits...",progress:true);
          doc.Views.Redraw();
          RhinoApp.Wait();
          return PlanCrossCuts(state.Part,initial,settings,tolerance,automatic,out proposal,out cuts,out panels,guides);
        }
        finally { SetSplitPlanningPrompt(prompt,progress:false); }
      }
      bool Replan(bool automatic,bool retainCuts=false,State? only=null)
      {
        var pending=new List<(State State,PlanarPartSplitter.Settings Settings,PlanarPartSplitter.Proposal Proposal,List<LocalCut>? Cuts,List<Panel> Panels)>();
        foreach(var state in states)
        {
          if(only!=null&&state!=only)continue;
          var settings=Settings(state.Direction);
          if(state.MatchesPlan(settings,_autoGoal))continue;
          if(retainCuts)
          {
            var editing=settings with{Width=IntermediateWidthLimit};
            var retained=state.Cuts==null?BuildPanels(state.Part,state.Proposal,editing,tolerance):
              BuildLocalPanels(state.Part,state.Proposal,state.Cuts,editing,tolerance,out _);
            if(retained.Count==0)
            { foreach(var item in pending)foreach(var panel in item.Panels)panel.Dispose();return false; }
            pending.Add((state,settings,state.Proposal,state.Cuts,retained));
            continue;
          }
          PlanarPartSplitter.Proposal? next=null;
          if(!automatic&&state.Guides==null)
          {
            var frame=state.Proposal.Frame;
            var box=state.Part.Outline.GetBoundingBox(frame);
            next=PlanarPartSplitter.AtPosition(frame,box.Min.Y,box.Max.Y,settings,null);
            if(next==null)
            { foreach(var item in pending) foreach(var panel in item.Panels) panel.Dispose(); return false; }
          }
          if(!PlanWithFeedback(state,next,settings,automatic,out var planned,out var cuts,out var panels))
          { foreach(var item in pending) foreach(var panel in item.Panels) panel.Dispose(); return false; }
          pending.Add((state,settings,planned,cuts,panels));
        }
        if(pending.Count==0)return true;
        ClearHover();
        foreach(var item in pending)
        {
          foreach(var panel in item.State.Panels)panel.Dispose();
          item.State.Proposal=item.Proposal;item.State.Cuts=item.Cuts;item.State.Panels=item.Panels;
          if(retainCuts)item.State.ForgetPlan();
          else { ForgetMoves(item.State);item.State.RememberPlan(item.Settings,_autoGoal); }
        }
        return true;
      }
      (Options Values,int PartIndex) Configure(GetBaseClass getter)
      {
        var options=AddOptions(getter,tolerance,true,states[active].Direction,labelStyle.Value,states[active].Guides!=null);
        int partOption=states.Count>1?getter.AddOptionList("Part",Enumerable.Range(1,states.Count).Select(index=>index.ToString()).ToArray(),active):-1;
        return(options,partOption);
      }
      CutGuides? PickCutGuides(State state)
      {
        using var preview=new PlacementConfirmationPreview(display=>DrawBatch(display,doc,states,cplane,anchor,tolerance,labelStyle)){Enabled=true};
        Curve? PickGuide(string prompt,Curve? first=null)
        {
          while(true)
          {
            using var pick=new GetObject { GeometryFilter=ObjectType.Curve, GroupSelect=false, SubObjectSelect=true };
            pick.SetCommandPrompt(prompt);pick.EnablePreSelect(false,true);pick.EnableHighlight(false);
            var controls=Configure(pick);
            var result=pick.Get();
            if(result is GetResult.Option or GetResult.Number)
            {
              if(result==GetResult.Option&&pick.Option()?.Index==controls.Values.FollowCurvesIndex)return null;
              Change(pick,result,controls);
              if(states[active]!=state)return null;
              continue;
            }
            if(result!=GetResult.Object)return null;
            using var reference=pick.Object(0);
            if(reference==null)return null;
            var curve=DuplicateSplitGuide(reference);
            reference.Object()?.Select(false);
            if(curve!=null&&curve.IsInPlane(state.Part.Plane,tolerance)&&(first==null||!Coincident(curve,first,tolerance)))return curve;
            curve?.Dispose();
            RhinoApp.WriteLine("vPartSplit: pick a distinct open side curve or outline segment in the active part's plane.");
          }
        }

        using var first=PickGuide("FollowCurves: pick first side curve");
        if(first==null)return null;
        using var firstHighlight=new PreviewDisplay.ObjectHighlighter(doc);
        Guid firstId=Guid.NewGuid();
        firstHighlight.SetObjects([firstId],new Dictionary<Guid,GeometryBase>{{firstId,first}});
        using var second=PickGuide("FollowCurves: pick opposite side curve",first);
        if(second==null)return null;
        var guides=new CutGuides(first.DuplicateCurve(),second.DuplicateCurve());
        firstHighlight.RedrawOnChange=false; // The planner paints both guides together before its first fit.
        return guides;
      }
      void Change(GetBaseClass getter,GetResult result,(Options Values,int PartIndex) controls)
      {
        if(result==GetResult.Option&&getter.Option()?.Index==controls.Values.FollowCurvesIndex)
        {
          ClearHover();
          var state=states[active];
          var before=state.Guides;
          bool enable=controls.Values.FollowCurves.CurrentValue;
          if(enable==(before!=null))return;
          var next=enable?PickCutGuides(state):null;
          if(enable&&next==null)return;
          state.Guides=next;
          bool applied=false;
          try { applied=Replan(true,only:state); }
          finally
          {
            if(applied)before?.Dispose();
            else { state.Guides=before;next?.Dispose(); }
          }
          if(!applied)RhinoApp.WriteLine(enable?
            "vPartSplit: no layout fits Width with those guides; previous splits retained.":
            "vPartSplit: no unguided layout fits Width; previous splits retained.");
          return;
        }
        if(result==GetResult.Option&&getter.Option()?.Index==controls.Values.AddSplitIndex)
        {
          while(true)
          {
            using var add=new GetPoint();
            add.SetCommandPrompt("Location for additional cross-cut");
            add.Constrain(states[active].Part.Plane,false);
            add.PermitObjectSnap(AllowObjectSnaps);add.EnableObjectSnapCursors(AllowObjectSnaps);
            var addControls=Configure(add);
            int candidatePart=-1;LocalCut? candidate=null;Point3d last=Point3d.Unset;
            void Update(Point3d point)
            {
              if(last.IsValid&&last.DistanceTo(point)<=tolerance)return;
              last=point;candidatePart=-1;candidate=null;
              for(int index=0;index<states.Count;index++)
                if(SplitBoundary(states[index].Part,tolerance).Contains(point,states[index].Part.Plane,tolerance) is PointContainment.Inside or PointContainment.Coincident)
                { candidatePart=index;candidate=AlignCut(states[index].Part,states[index].Proposal,PlanarPartSplitter.FrameY(states[index].Proposal.Frame,point),tolerance);break; }
            }
            add.DynamicDraw+=(_,e)=>
            {
              Update(e.CurrentPoint);DrawBatch(e.Display,doc,states,cplane,anchor,tolerance,labelStyle);
              if(candidate!=null)
                using(var line=PlanarPartSplitter.Seam(SplitBoundary(states[candidatePart].Part,tolerance),candidate.Frame,0,tolerance))
                  if(line!=null)PreviewDisplay.DrawCurve(e.Display,line,CutPreviewColor);
            };
            var (addResult,addHistory)=ReadSplitInput(add);
            if(addHistory is bool redo){ApplyMoveHistory(redo);continue;}
            if(addResult is GetResult.Option or GetResult.Number)
            {
              if(addResult!=GetResult.Option||add.Option()?.Index!=addControls.Values.AddSplitIndex)Change(add,addResult,addControls);
              continue;
            }
            if(addResult==GetResult.Point)
            {
              Update(add.Point());
              if(candidatePart>=0&&candidate!=null&&TryInsertCut(states[candidatePart],candidate,tolerance))
              { active=candidatePart;ForgetMoves(states[active]); }
              else RhinoApp.WriteLine("vPartSplit: cut must cross a part and remain separate from other cuts.");
            }
            break;
          }
          ClearHover();return;
        }
        if(result==GetResult.Option&&getter.Option()?.Index==controls.PartIndex)
        { active=getter.Option().CurrentListOptionIndex; return; }
        var previous=(_width,_seam,_mode,_layout,_distance,_direction,_autoGoal,_seamType,_trimFinishedLines);
        var previousDirection=states[active].Direction;
        if(!ReadOptions(doc,getter,result,controls.Values)) return;
        bool directionChanged=result==GetResult.Option&&getter.Option()?.Index==controls.Values.DirectionIndex;
        if(directionChanged) states[active].Direction=_direction;
        bool automatic=result==GetResult.Option&&getter.Option()?.Index==controls.Values.AutoIndex;
        bool settingsChanged=directionChanged||_width!=previous._width||_seam!=previous._seam||_mode!=previous._mode||
          _autoGoal==AutoGoal.MinimumMaterial&&_distance!=previous._distance;
        bool updated=true;
        bool seamOutputChanged=_seamType!=previous._seamType||_trimFinishedLines!=previous._trimFinishedLines;
        if(settingsChanged||automatic||seamOutputChanged)updated=Replan(automatic,seamOutputChanged&&!settingsChanged&&!automatic);
        if(!updated)
        { (_width,_seam,_mode,_layout,_distance,_direction,_autoGoal,_seamType,_trimFinishedLines)=previous; states[active].Direction=previousDirection; RhinoApp.WriteLine("vPartSplit: previous valid settings and all part previews retained."); return; }
        SaveOptions();
      }
      try
      {
        MatchingLabels.Changed+=RefreshLabels;
        if(!Replan(true)) { RhinoApp.WriteLine("vPartSplit: could not fit every selected part within Width including Seam."); return Result.Nothing; }
        foreach(var id in ids) doc.Objects.FindId(id)?.Select(false);
        doc.Views.Redraw();
        while(true)
        {
        while(true)
        {
          using var getter=new GetPoint();
          getter.SetCommandPrompt("Select split endpoint or drag cut; Enter to place parts");
          getter.PermitElevatorMode(SplitReviewElevatorMode);
          getter.PermitObjectSnap(AllowObjectSnaps); getter.EnableObjectSnapCursors(AllowObjectSnaps); getter.AcceptNothing(true);
          var controls=Configure(getter);
          int movingPart=-1;
          (int Part,int Seam,int Endpoint) hovered=(-1,-1,-1);
          bool dragging=false;
          CutMove? move=null;
          long refreshed=0;
          try
          {
          getter.MouseMove+=(_,e)=>
          {
            dragging=move is {Pivoting:false}&&e.LeftButtonDown;
            if(move==null&&!e.LeftButtonDown)
            {
              var next=Find(e.Viewport,e.WindowPoint.X,e.WindowPoint.Y);
              if(next!=hovered)
              {
                hovered=next; Hover(next.Part,next.Seam);
                if(next.Part>=0)active=next.Part;
              }
            }
          };
          getter.MouseDown+=(_,e)=>
          {
            var selected=Find(e.Viewport,e.WindowPoint.X,e.WindowPoint.Y);
            movingPart=selected.Part;
            if(movingPart<0) return;
            active=movingPart; var state=states[active];
            if(e.ControlKeyDown)
            {
              ClearHover();
              if(!TryRemoveCut(state,selected.Seam,tolerance))RhinoApp.WriteLine("vPartSplit: split could not be removed; previous preview retained.");
              else ForgetMoves(state);
              return;
            }
            var cut=CachedCutPreviews(state,tolerance)[selected.Seam].Line;
            bool pivoting=selected.Endpoint>=0;
            var grab=selected.Endpoint==0?cut.PointAtStart:selected.Endpoint==1?cut.PointAtEnd:e.Point;
            move?.Dispose();move=new(state,selected.Seam,grab,pivoting,tolerance);
            getter.Constrain(state.Part.Plane,false);ClearHover();
            dragging=!pivoting;
          };
          getter.DynamicDraw+=(_,e)=>
          {
            var now=System.Environment.TickCount64;
            if(dragging&&now-refreshed>=ConfiguredDragRefreshMilliseconds) { refreshed=now;move?.Update(e.CurrentPoint,move.GuideOnlyWhileMoving); }
            DrawBatch(e.Display,doc,states,cplane,anchor,tolerance,labelStyle);
            if(dragging&&move?.GuideOnlyWhileMoving==true)move.DrawGuide(e.Display);
            else if(movingPart>=0&&move!=null)
              foreach(var segment in CachedCutPreviews(states[movingPart],tolerance)[move.Seam].Segments)
                PreviewDisplay.DrawCurve(e.Display,segment,CutPreviewColor);
          };
          var (result,history)=ReadSplitInput(getter,onMouseUp:true); ClearHover();
          if(history is bool redo){move?.Dispose();move=null;ApplyMoveHistory(redo);continue;}
          if(result is GetResult.Option or GetResult.Number) { move?.Dispose();move=null;Change(getter,result,controls);continue; }
          if(result==GetResult.Nothing)break;
          if(result!=GetResult.Point) return Result.Cancel;
          if(move==null)continue;
          if(move.Pivoting)
          {
            var endpointMove=move;
            while(true)
            {
              using var destination=new GetPoint();destination.SetCommandPrompt(endpointMove.Guided?
                "Snap or pick guided split endpoint; Esc cancels":"Split endpoint destination; Shift for Ortho, Esc cancels");
              destination.Constrain(states[movingPart].Part.Plane,false);
              destination.PermitOrthoSnap(false);destination.PermitTabMode(false);destination.PermitElevatorMode(SplitReviewElevatorMode);
              destination.PermitObjectSnap(AllowObjectSnaps);destination.EnableObjectSnapCursors(AllowObjectSnaps);refreshed=0;
              var destinationControls=Configure(destination);
              bool? pickedOrtho=null;
              var axes=cplane;
              bool ShiftPressed()=>(System.Windows.Forms.Control.ModifierKeys&System.Windows.Forms.Keys.Shift)!=0;
              bool UpdateEndpoint(Point3d point,bool ortho,bool previewOnly=false)=>
                ortho?endpointMove.UpdateOrtho(point,axes,previewOnly):endpointMove.Update(point,previewOnly);
              destination.MouseMove+=(_,e)=>axes=e.Viewport.ConstructionPlane();
              destination.MouseDown+=(_,e)=>{pickedOrtho=e.ShiftKeyDown;axes=e.Viewport.ConstructionPlane();};
              destination.DynamicDraw+=(_,e)=>
              {
                long now=System.Environment.TickCount64;
                if(now-refreshed>=ConfiguredDragRefreshMilliseconds){refreshed=now;UpdateEndpoint(e.CurrentPoint,ShiftPressed(),previewOnly:true);}
                DrawBatch(e.Display,doc,states,cplane,anchor,tolerance,labelStyle);
                endpointMove.DrawGuide(e.Display);
                if(endpointMove.Candidate.IsValid)
                {
                  var color=endpointMove.Valid?CutPreviewColor:InvalidCutPreviewColor;
                  if(!endpointMove.Guided&&!endpointMove.Valid&&endpointMove.Pivot.DistanceTo(endpointMove.Candidate)>tolerance)e.Display.DrawLine(endpointMove.Pivot,endpointMove.Candidate,color);
                  e.Display.DrawPoint(endpointMove.Candidate,PointStyle.RoundSimple,ConfiguredPreviewPointSize,color);
                }
              };
              var (destinationResult,destinationHistory)=ReadSplitInput(destination);
              if(destinationHistory is bool redoDestination)
              {move.Dispose();move=null;ApplyMoveHistory(redoDestination);break;}
              if(destinationResult is GetResult.Option or GetResult.Number)
              {move.Dispose();move=null;Change(destination,destinationResult,destinationControls);break;}
              if(destinationResult!=GetResult.Point)break;
              if(destination.Point().IsValid)
              {
                UpdateEndpoint(destination.Point(),pickedOrtho??ShiftPressed());
                if(endpointMove.Accept())break;
              }
              RhinoApp.WriteLine(endpointMove.Guided?"vPartSplit: no valid guided split at that position; choose another point.":
                "vPartSplit: that endpoint cannot preserve valid split geometry; choose another point.");
            }
          }
          else
          {
            move.Update(getter.Point());
            if(!move.Accept(allowLastValid:true)||!move.Valid)RhinoApp.WriteLine("vPartSplit: last valid cut position retained.");
          }
          if(move?.HistoryEntry() is {} edit){undoMoves.Add(edit);redoMoves.Clear();}
          ClearHover();
          }
          finally{move?.Dispose();ClearHover();}
        }
        while(true)
        {
          using var getter=new GetPoint();
          getter.SetCommandPrompt("Place split parts; Enter uses preview location"); getter.AcceptNothing(true);
          var controls=Configure(getter);
          getter.DynamicDraw+=(_,e)=> { anchor=e.CurrentPoint; DrawBatch(e.Display,doc,states,cplane,anchor,tolerance,labelStyle); };
          var (result,history)=ReadSplitInput(getter);
          if(history is bool redo){ApplyMoveHistory(redo);continue;}
          if(result is GetResult.Option or GetResult.Number) { Change(getter,result,controls); continue; }
          if(result is not (GetResult.Point or GetResult.Nothing)) return Result.Cancel;
          if(result==GetResult.Point) anchor=getter.Point();
          if(!ConfirmOversizedParts(states,tolerance,message=>
          {
            using var preview=new PlacementConfirmationPreview(display=>DrawBatch(display,doc,states,cplane,anchor,tolerance,labelStyle)){Enabled=true};
            try
            {
              doc.Views.Redraw();bool create=ConfiguredCreateOversizedDefault;
              return RhinoGet.GetBool(message,true,"BackToSplits","CreateAnyway",ref create)==Result.Success&&create;
            }
            finally{preview.Enabled=false;doc.Views.Redraw();}
          }))break;
          string nextLabel=EnsureLabels(doc,states,labelStyle,tolerance);
          if((_label||_notches)&&states.FirstOrDefault(state=>state.LabelError!=null) is {} invalid)
          { RhinoApp.WriteLine("vPartSplit: {0}",invalid.LabelError); continue; }
          var placements=BatchPlacements(states,cplane,anchor);
          var outputs=new List<Output>();
          beginPlacement?.Invoke(_width);
          foreach(var (state,index) in states.Select((state,index)=>(state,index)))
          {
            if(!Commit(doc,state.Part,state.Proposal,state.Panels,cplane,anchor,tolerance,out var output,placements[index],PanelOrder(state.Panels,state.Proposal,state.Direction),state.Direction,state.Cuts,labelStyle))
            {
              foreach(var created in outputs)
              {
                foreach(var id in created.Added)doc.Objects.Delete(id,true);
                foreach(var group in created.Groups)doc.Groups.Delete(group);
                foreach(string key in created.NestSettings.Keys)doc.Strings.Delete(PartGroupData.NestSection,key);
              }
              return Result.Failure;
            }
            outputs.Add(output!);
          }
          var nestSettings=outputs.SelectMany(output=>output.NestSettings).ToDictionary(pair=>pair.Key,pair=>pair.Value);
          if(nestSettings.Count>0&&doc.CurrentUndoRecordSerialNumber!=0)
            doc.AddCustomUndoEvent("vPartSplit part settings",UndoPartSettings,nestSettings);
          committed=true; SaveOptions();
          if(_label&&!MatchingLabels.Advance(doc,labelStyle.Value,nextLabel))
            RhinoApp.WriteLine("vPartSplit: parts placed, but the shared next label could not be saved; see the diagnostic log.");
          RhinoApp.WriteLine($"vPartSplit: split {CountText.Format(states.Count, "source part")} into {CountText.Format(states.Sum(state=>state.Panels.Count), "grouped part")}; Layout={LayoutNames[_layout]}, Distance={_distance:G6}.");
          doc.Objects.Select(outputs.SelectMany(output=>output.Copies));
          return Result.Success;
        }
        }
      }
      catch(Exception ex) { Log.Write("vPartSplit","failed: {0}",ex); RhinoApp.WriteLine("vPartSplit: {0}",ex.Message); return Result.Failure; }
      finally
      { MatchingLabels.Changed-=RefreshLabels; ClearHover(); foreach(var state in states) state.Dispose(); if(!committed) foreach(var id in ids) doc.Objects.FindId(id)?.Select(true); doc.Views.Redraw(); }
    }

    private static void SetSplitPlanningPrompt(string message,bool progress)
    {
      bool echo=AppearanceSettings.EchoPromptsToHistoryWindow;
      try
      {
        AppearanceSettings.EchoPromptsToHistoryWindow=false;
        if(progress)RhinoApp.SetCommandPromptMessage(message);
        else RhinoApp.SetCommandPrompt(message);
      }
      finally { AppearanceSettings.EchoPromptsToHistoryWindow=echo; }
    }

    private static Plane ProgressFrame(Part part,int samples)
    {
      var parameters=part.Outline.DivideByCount(samples,true);
      if(parameters==null||parameters.Length<3) return part.Plane;
      var points=parameters.Select(part.Outline.PointAt).Select(point=>(X:(point-part.Plane.Origin)*part.Plane.XAxis,Y:(point-part.Plane.Origin)*part.Plane.YAxis)).ToArray();
      double x=points.Average(point=>point.X),y=points.Average(point=>point.Y);
      double xx=points.Sum(point=>(point.X-x)*(point.X-x)),yy=points.Sum(point=>(point.Y-y)*(point.Y-y));
      double xy=points.Sum(point=>(point.X-x)*(point.Y-y));
      double angle=0.5*Math.Atan2(2*xy,xx-yy);
      var along=part.Plane.XAxis*Math.Cos(angle)+part.Plane.YAxis*Math.Sin(angle);
      return new Plane(part.Plane.Origin,Vector3d.CrossProduct(along,part.Plane.Normal),along);
    }

    private static Curve? SplitLine(Part part,PlanarPartSplitter.Proposal proposal,IReadOnlyList<LocalCut>? cuts,int index,double tolerance)
    {
      var boundary=SplitBoundary(part,tolerance);
      if(cuts==null) return PlanarPartSplitter.Seam(boundary,proposal.Frame,proposal.Seams[index],tolerance);
      if(cuts[index] is {Start:{} start,End:{} end})return new LineCurve(start,end);
      return PlanarPartSplitter.Seam(boundary,cuts[index].Frame,0,tolerance);
    }
    private static Curve SplitBoundary(Part part,double tolerance)=>GetSourceDetails(part,tolerance).FinishedBoundary??part.Outline;
    private static double EditingWidth(Panel panel,double tolerance)
    {
      double height=panel.Bounds.Max.Y-panel.Bounds.Min.Y;
      if(height<=_width+tolerance)return height;
      if(panel.EditingFitLimit!=_width||panel.EditingFitTolerance!=tolerance)
      {
        panel.EditingFit=panel.CompactWidth==_width&&panel.CompactRefined&&panel.CompactFit is {} displayed&&
          VerticalWidth(displayed.Bounds)<=_width+tolerance?displayed:PlanarFit.FitCurve(panel.Cut,panel.Frame,_width,tolerance);
        panel.EditingFitLimit=_width;panel.EditingFitTolerance=tolerance;
      }
      return panel.EditingFit is {} accepted?Math.Min(accepted.Width,accepted.Height):height;
    }
    private static bool FitsWidth(State state,double tolerance)=>state.Panels.All(panel=>EditingWidth(panel,tolerance)<=_width+tolerance);
    private static bool ConfirmOversizedParts(IReadOnlyList<State> states,double tolerance,Func<string,bool> confirm)
    {
      var widths=states.SelectMany(state=>state.Panels).Select(panel=>EditingWidth(panel,tolerance)).Where(width=>width>_width+tolerance).ToArray();
      if(widths.Length==0)return true;
      bool accepted=confirm($"{CountText.Format(widths.Length, "piece")} {CountText.Form(widths.Length, "exceeds", "exceed")} Width={_width:G6}; largest measured width={widths.Max():G6}. Create anyway");
      Log.Write("vPartSplit","oversized placement pieces={0} width={1:G6} largest={2:G6} accepted={3}",widths.Length,_width,widths.Max(),accepted);
      return accepted;
    }
    private static PlanarPartSplitter.Settings EditingSettings(State state,double tolerance)=>
      Settings(state.Direction) with{Width=IntermediateWidthLimit};

    private static bool TryPlanSyncedMove(State state,PlanarPartSplitter.Proposal before,IReadOnlyList<LocalCut>? originalCuts,
      IReadOnlyList<Panel> originalPanels,int seam,LocalCut moved,double tolerance,
      out PlanarPartSplitter.Proposal proposal,out List<LocalCut> cuts,out List<Panel> panels,out int active)
    {
      var settings=Settings(state.Direction);
      var editing=settings with{Width=IntermediateWidthLimit};
      var adjusted=originalCuts?.ToList()??before.Seams.Select(position=>new LocalCut(
        new Plane(before.Frame.PointAt(0,position),before.Frame.XAxis,before.Frame.YAxis))).ToList();
      adjusted[seam]=moved;
      cuts=adjusted;
      proposal=before with{Seams=adjusted.Select(cut=>PlanarPartSplitter.FrameY(before.Frame,cut.Frame.Origin)).ToList()};
      panels=[];active=seam;
      var frame=moved.Frame;
      var bounds=state.Part.Outline.GetBoundingBox(frame);
      var next=bounds.IsValid?PlanarPartSplitter.AtPosition(frame,bounds.Min.Y,bounds.Max.Y,settings,0):null;
      int pinned=next?.Seams.IndexOf(0)??-1;
      List<LocalCut>? replanned=null;
      if(next!=null&&pinned>=0)
      {
        replanned=next.Seams.Select(position=>new LocalCut(new Plane(frame.PointAt(0,position),frame.XAxis,frame.YAxis))).ToList();
        replanned[pinned]=moved;
      }

      List<Panel>? TryCandidate(PlanarPartSplitter.Proposal candidate,IReadOnlyList<LocalCut> candidateCuts,bool reuse)
      {
        var trial=BuildLocalPanelsCore(state.Part,candidate,candidateCuts,editing,tolerance,out _,
          reuse&&originalCuts!=null?originalPanels:null,reuse?seam:-1,includeDetails:false);
        try
        {
          if(trial.Count>0&&trial.All(panel=>EditingWidth(panel,tolerance)<=settings.Width+tolerance))
          {
            var source=GetSourceDetails(state.Part,tolerance);
            foreach(var panel in trial)if(!originalPanels.Contains(panel))AddCurveDetails(state.Part,source,panel,tolerance);
            AssignNonCurveDetails(state.Part,trial,tolerance);
            return trial;
          }
        }
        catch(Exception ex){Log.Write("vPartSplit","synced cut rejected: {0}",ex.Message);}
        foreach(var panel in trial)if(!originalPanels.Contains(panel))panel.Dispose();
        return null;
      }

      // Prefer fewer cuts when the pinned station permits it. Otherwise retain fitting neighbors before adding cuts.
      bool tryFewer=replanned!=null&&replanned.Count<adjusted.Count;
      var fitted=tryFewer?TryCandidate(next!,replanned!,false):null;
      if(fitted==null)
      {
        if(TryCandidate(proposal,adjusted,true) is {} unchangedCount)
        {panels=unchangedCount;return true;}
        fitted=!tryFewer&&replanned!=null?TryCandidate(next!,replanned,false):null;
      }
      if(fitted==null)return false;
      proposal=next!;cuts=replanned!;panels=fitted;active=pinned;
      return true;
    }

    private static bool CrossSection(Curve outline,Plane frame,double tolerance,out Point3d a,out Point3d b,out Vector3d along)
    {
      a=b=Point3d.Unset; along=Vector3d.Unset;
      var bounds=outline.GetBoundingBox(frame); double pad=Math.Max(InitialLayoutGap,bounds.Diagonal.Length);
      using var probe=new LineCurve(frame.PointAt(bounds.Min.X-pad,0),frame.PointAt(bounds.Max.X+pad,0));
      using var intersections=Intersection.CurveCurve(outline,probe,tolerance,tolerance);
      if(intersections==null||intersections.Any(hit=>hit.IsOverlap)) return false;
      var hits=intersections.Where(hit=>hit.IsPoint).OrderBy(hit=>hit.ParameterB).Aggregate(new List<IntersectionEvent>(),(values,hit)=>
      { if(values.Count==0||values[^1].PointB.DistanceTo(hit.PointB)>tolerance) values.Add(hit); return values; });
      if(hits.Count!=2) return false;
      a=hits[0].PointB;b=hits[1].PointB;
      if(outline.Contains(a+(b-a)*0.5,frame,tolerance)!=PointContainment.Inside) return false;
      var first=outline.TangentAt(hits[0].ParameterA);var second=outline.TangentAt(hits[1].ParameterA);
      if(!first.Unitize()||!second.Unitize()) return false;
      if(first*second<0)second=-second;
      along=first+second;
      along-=frame.Normal*(along*frame.Normal);
      return along.Unitize();
    }

    private static LocalCut AlignCut(Part part,PlanarPartSplitter.Proposal proposal,double position,double tolerance)
    {
      var frame=new Plane(proposal.Frame.PointAt(0,position),proposal.Frame.XAxis,proposal.Frame.YAxis);
      var boundary=SplitBoundary(part,tolerance);
      if(!CrossSection(boundary,frame,tolerance,out var a,out var b,out _)) return new(frame);
      var center=a+(b-a)*0.5;
      frame=new Plane(center,frame.XAxis,frame.YAxis);
      for(int pass=0;pass<NormalAlignmentPasses;pass++)
      {
        if(!CrossSection(boundary,frame,tolerance,out _,out _,out var along))break;
        if(along*proposal.Frame.YAxis<0)along=-along;
        if(along*proposal.Frame.YAxis<MinimumProgressCosine)break;
        var candidate=new Plane(center,Vector3d.CrossProduct(along,part.Plane.Normal),along);
        if(!CrossSection(boundary,candidate,tolerance,out _,out _,out _))break;
        frame=candidate;
      }
      return new(frame);
    }

    private static Curve? DuplicateSplitGuide(ObjRef reference)
    {
      var curve=reference.Curve();
      if(curve==null)return null;
      if(!curve.IsClosed)return curve.DuplicateCurve();
      // A click on a joined perimeter can choose a side without exploding the source.
      var point=reference.SelectionPoint();
      if(!point.IsValid)return null;
      var segments=curve.DuplicateSegments();
      try
      {
        var closest=segments.Where(segment=>!segment.IsClosed)
          .MinBy(segment=>segment.ClosestPoint(point,out double t)?point.DistanceToSquared(segment.PointAt(t)):double.PositiveInfinity);
        return closest?.DuplicateCurve();
      }
      finally { foreach(var segment in segments)segment.Dispose(); }
    }

    private static Vector3d BalancedCrossDirection(Vector3d first,Vector3d second,Vector3d normal)
    {
      first-=normal*(first*normal);second-=normal*(second*normal);
      if(!first.Unitize()||!second.Unitize())return Vector3d.Unset;
      if(first*second<0)second=-second;
      var across=Vector3d.CrossProduct(first+second,normal);
      return across.Unitize()?across:Vector3d.Unset;
    }

    private static LocalCut? GuidedCrossCut(Curve first,Curve second,Curve boundary,Plane plane,Point3d origin,double tolerance,
      bool? anchoredFirstSide=null,bool anchorOnFinished=false)
    {
      if(!anchoredFirstSide.HasValue&&boundary.Contains(origin,plane,tolerance)!=PointContainment.Inside||
        !first.ClosestPoint(origin,out double a)||!second.ClosestPoint(origin,out double b))return null;
      var normal=plane.Normal;
      var across=BalancedCrossDirection(first.TangentAt(a),second.TangentAt(b),normal);
      if(anchoredFirstSide is bool fromFirst&&across*((fromFirst?second.PointAt(b):first.PointAt(a))-origin)<0)across=-across;
      var best=Vector3d.Unset;double bestError=double.PositiveInfinity;
      for(int pass=0;pass<NormalAlignmentPasses&&across.IsValid;pass++)
      {
        var line=new Line(origin,origin+across);
        using var firstHits=Intersection.CurveLine(first,line,tolerance,tolerance);
        using var secondHits=Intersection.CurveLine(second,line,tolerance,tolerance);
        var firstHit=firstHits?.Where(hit=>hit.IsPoint&&(anchoredFirstSide!=false||(hit.PointB-origin)*across>tolerance))
          .MinBy(hit=>hit.PointB.DistanceToSquared(origin));
        var secondHit=secondHits?.Where(hit=>hit.IsPoint&&(anchoredFirstSide!=true||(hit.PointB-origin)*across>tolerance))
          .MinBy(hit=>hit.PointB.DistanceToSquared(origin));
        if(firstHit==null||secondHit==null)break;
        double spanA=(firstHit.PointB-origin)*across,spanB=(secondHit.PointB-origin)*across;
        if(anchoredFirstSide is bool firstSide)
        {
          if((firstSide?spanB-spanA:spanA-spanB)<=tolerance)break;
        }
        else if(Math.Abs(spanA)<=tolerance||Math.Abs(spanB)<=tolerance||Math.Sign(spanA)==Math.Sign(spanB))break;
        var next=BalancedCrossDirection(first.TangentAt(firstHit.ParameterA),second.TangentAt(secondHit.ParameterA),normal);
        if(!next.IsValid)break;
        double error=Vector3d.CrossProduct(across,next).Length;
        if(error<bestError){bestError=error;best=across;}
        if(error<=RhinoMath.ZeroTolerance)break;
        across=across*next<0?-next:next;
      }
      if(!best.IsValid)return null;

      // Use the adjacent finished-boundary hits, not a chord through another lobe of a concave part.
      using var hits=Intersection.CurveLine(boundary,new Line(origin,origin+best),tolerance,tolerance);
      if(hits==null||hits.Any(hit=>hit.IsOverlap))return null;
      if(anchoredFirstSide.HasValue)
      {
        // Keep a finished-edge snap exact; a cut-edge snap fixes the same line outside the finished boundary.
        double? start=anchorOnFinished?0:null;
        foreach(double end in hits.Where(hit=>hit.IsPoint).Select(hit=>(hit.PointB-origin)*best).Where(value=>value>tolerance).Order())
        {
          if(start is double from)
          {
            if(end-from<=tolerance)continue;
            var middle=origin+best*((from+end)*0.5);
            if(boundary.Contains(middle,plane,tolerance)==PointContainment.Inside)
              return new LocalCut(new Plane(middle,best,Vector3d.CrossProduct(normal,best)))
                {Start=origin+best*from,End=origin+best*end};
            if(anchorOnFinished)return null;
          }
          start=end;
        }
        return null;
      }
      double before=double.NegativeInfinity,after=double.PositiveInfinity;
      foreach(var hit in hits.Where(hit=>hit.IsPoint))
      {
        double station=(hit.PointB-origin)*best;
        if(station<-tolerance)before=Math.Max(before,station);
        if(station>tolerance)after=Math.Min(after,station);
      }
      if(!double.IsFinite(before)||!double.IsFinite(after))return null;
      var frame=new Plane(origin,best,Vector3d.CrossProduct(normal,best));
      return new LocalCut(frame){Start=origin+best*before,End=origin+best*after};
    }

    private static bool OrderedCuts(Part part,IReadOnlyList<LocalCut> cuts,double tolerance)
    {
      var lines=new List<Curve>();
      try
      {
        var boundary=SplitBoundary(part,tolerance);
        foreach(var cut in cuts)
        {
          var line=cut is {Start:{} start,End:{} end}?new LineCurve(start,end):PlanarPartSplitter.Seam(boundary,cut.Frame,0,tolerance);
          if(line==null)return false;
          if(Coincident(line,boundary,tolerance)){line.Dispose();return false;}
          if(cut.Start.HasValue&&cut.End.HasValue)
          {
            var pieces=PlanarPartSplitter.ClipCurve(line,boundary,part.Plane,tolerance);
            try{if(Math.Abs(pieces.Sum(piece=>piece.GetLength())-line.GetLength())>tolerance){line.Dispose();return false;}}
            finally{foreach(var piece in pieces)piece.Dispose();}
          }
          foreach(var other in lines)
          {
            using var hits=Intersection.CurveCurve(line,other,tolerance,tolerance);
            if(hits!=null&&hits.Any(hit=>hit.IsOverlap||boundary.Contains(hit.PointA,part.Plane,tolerance)==PointContainment.Inside))
            {line.Dispose();return false;}
          }
          lines.Add(line);
        }
        return true;
      }
      finally{foreach(var line in lines)line.Dispose();}
    }

    private static Curve[] ClipLocalBand(Curve source,IReadOnlyList<LocalCut> cuts,int band,double allowance,double tolerance)=>
      ClipLocalBand(source,band>0?cuts[band-1]:null,band<cuts.Count?cuts[band]:null,allowance,tolerance);

    private static Curve[] ClipLocalBand(Curve source,LocalCut? lower,LocalCut? upper,double allowance,double tolerance)
    {
      var pieces=new[]{source.DuplicateCurve()};
      try
      {
        foreach(var (cut,isLower) in new[]{(lower,true),(upper,false)})
        {
          if(cut==null)continue;
          var next=new List<Curve>();
          try
          {
            foreach(var piece in pieces)
            {
              var bounds=piece.GetBoundingBox(cut.Frame);
              double pad=Math.Max(InitialLayoutGap,bounds.Diagonal.Length);
              next.AddRange(PlanarPartSplitter.ClipBand(piece,cut.Frame,
                isLower?-allowance:bounds.Min.Y-pad,isLower?bounds.Max.Y+pad:allowance,tolerance));
            }
          }
          catch{foreach(var curve in next)curve.Dispose();throw;}
          foreach(var piece in pieces)piece.Dispose();pieces=next.ToArray();
        }
        var result=pieces;pieces=[];return result;
      }
      finally{foreach(var piece in pieces)piece.Dispose();}
    }

    private static List<Panel> BuildLocalPanels(Part part,PlanarPartSplitter.Proposal proposal,IReadOnlyList<LocalCut> cuts,
      PlanarPartSplitter.Settings settings,double tolerance,out double maximumWidth)
      => BuildLocalPanelsCore(part,proposal,cuts,settings,tolerance,out maximumWidth,null,-1);

    private static List<Panel> BuildLocalPanelsCore(Part part,PlanarPartSplitter.Proposal proposal,IReadOnlyList<LocalCut> cuts,
      PlanarPartSplitter.Settings settings,double tolerance,out double maximumWidth,IReadOnlyList<Panel>? previous,int changedSeam,bool includeDetails=true)
    {
      maximumWidth=0;
      var panels=new List<Panel>();double nominalArea=0;
      try
      {
        if(!OrderedCuts(part,cuts,tolerance))return [];
        var source=GetSourceDetails(part,tolerance);
        var finished=source.FinishedBoundary??part.Outline;
        bool finite=cuts.Any(cut=>NeedsFiniteCut(finished,cut,tolerance));
        if(finite)return BuildEndpointPanels(part,proposal,cuts,settings,tolerance,out maximumWidth,includeDetails);
        if(previous?.Any(panel=>panel.Finite)==true)previous=null;
        for(int band=0;band<=cuts.Count;band++)
        {
          if(previous!=null&&band!=changedSeam&&band!=changedSeam+1)
          {
            foreach(var panel in previous.Where(panel=>panel.BandIndex==band))
            { panels.Add(panel);nominalArea+=panel.NominalArea;maximumWidth=Math.Max(maximumWidth,panel.Bounds.Max.Y-panel.Bounds.Min.Y); }
            continue;
          }
          var nominal=ClipLocalBand(finished,cuts,band,0,tolerance);
          var expanded=ClipLocalBand(part.Outline,cuts,band,settings.Allowance,tolerance);
          try
          {
            double bandArea=0;
            foreach(var outline in nominal){using var mass=AreaMassProperties.Compute(outline);bandArea+=mass?.Area??0;}
            nominalArea+=bandArea;
            int firstPanel=panels.Count;
            var along=band==0?cuts[0].Frame.YAxis:band==cuts.Count?cuts[^1].Frame.YAxis:cuts[band-1].Frame.YAxis+cuts[band].Frame.YAxis;
            if(!along.Unitize())throw new InvalidOperationException("neighboring cut directions are inconsistent");
            var frame=new Plane(part.Plane.Origin,Vector3d.CrossProduct(along,part.Plane.Normal),along);
            foreach(var cut in expanded)
            {
              var matching=nominal.Where(curve=>cut.Contains(curve.PointAtNormalizedLength(0.5),part.Plane,tolerance) is PointContainment.Inside or PointContainment.Coincident)
                .Select(curve=>curve.DuplicateCurve()).ToList();
              if(matching.Count==0)continue;
              var bounds=cut.GetBoundingBox(frame);
              if(!cut.IsClosed)throw new InvalidOperationException("a cross-cut produced an open boundary");
              maximumWidth=Math.Max(maximumWidth,bounds.Max.Y-bounds.Min.Y);
              var panel=new Panel(cut.DuplicateCurve(),bounds,matching,band){Frame=frame};panels.Add(panel);
              foreach(int index in new[]{band-1,band})
              {
                if(index<0||index>=cuts.Count)continue;
                panel.Seams.Add(index);
                using var sew=SplitLine(part,proposal,cuts,index,tolerance);
                if(sew!=null)AddSewLine(part,panel,sew,cuts[index].Frame.YAxis*(index<band?1:-1),settings.Allowance,tolerance);
              }
            }
            if(panels.Count>firstPanel)panels[firstPanel].NominalArea=bandArea;
          }
          finally{foreach(var curve in nominal.Concat(expanded))curve.Dispose();}
        }
        if(panels.Count==0||panels.Count>settings.MaxParts||
          Math.Abs(nominalArea-source.NominalArea)>tolerance*finished.GetLength()*ConfiguredCoverageToleranceFactor)
          throw new InvalidOperationException("cross-cuts do not preserve the complete source area");
        // Trial layouts that fail the width limit never need expensive detail clipping.
        if(includeDetails&&maximumWidth<=settings.Width+tolerance)
        {
          foreach(var panel in panels)
            if(previous==null||!previous.Contains(panel)) AddCurveDetails(part,source,panel,tolerance);
          AssignNonCurveDetails(part,panels,tolerance);
        }
        return panels;
      }
      catch(Exception ex){foreach(var panel in panels)if(previous==null||!previous.Contains(panel))panel.Dispose();Log.Write("vPartSplit","cross-cut layout rejected: {0}",ex.Message);return [];}
    }

    private static bool NeedsFiniteCut(Curve boundary,LocalCut cut,double tolerance)
    {
      if(cut is not {Start:{} start,End:{} end})return false;
      using var full=PlanarPartSplitter.Seam(boundary,cut.Frame,0,tolerance);
      return full==null||Math.Min(full.PointAtStart.DistanceTo(start)+full.PointAtEnd.DistanceTo(end),
        full.PointAtStart.DistanceTo(end)+full.PointAtEnd.DistanceTo(start))>tolerance*ConfiguredBoundaryToleranceFactor;
    }
    private static List<Curve> PartitionBoundary(Curve boundary,IReadOnlyList<Curve> dividers,Plane plane,double tolerance)
    {
      if(dividers.Count==1&&TryTrimBoundaryPair(boundary,dividers[0],tolerance) is {} pair)return pair;
      using var regions=Curve.CreateBooleanRegions(new[]{boundary}.Concat(dividers),plane,false,tolerance);
      if(regions==null)throw new InvalidOperationException("could not partition the finished boundary");
      var loops=new List<Curve>();
      try
      {
        for(int index=0;index<regions.RegionCount;index++)loops.AddRange(regions.RegionCurves(index));
        if(loops.Any(loop=>!loop.IsClosed))throw new InvalidOperationException("a finite cut produced an open region");
        return loops;
      }
      catch{foreach(var loop in loops)loop.Dispose();throw;}
    }

    private static List<Curve>? TryTrimBoundaryPair(Curve boundary,Curve divider,double tolerance)
    {
      if(!boundary.ClosestPoint(divider.PointAtStart,out double start,tolerance)||
        !boundary.ClosestPoint(divider.PointAtEnd,out double end,tolerance)||
        boundary.PointAt(start).DistanceTo(boundary.PointAt(end))<=tolerance)return null;
      var loops=new List<Curve>();
      try
      {
        foreach(var (from,to) in new[]{(start,end),(end,start)})
        {
          using var arc=boundary.Trim(from,to);
          if(arc==null)return null;
          var joined=Curve.JoinCurves([arc,divider],tolerance);
          if(joined.Length!=1||!joined[0].IsClosed||!joined[0].IsValid)
          {foreach(var curve in joined)curve.Dispose();return null;}
          loops.Add(joined[0]);
        }
        var result=loops;loops=[];return result;
      }
      finally{foreach(var loop in loops)loop.Dispose();}
    }

    private static Curve? TryOffsetDividerPiece(Curve outline,Curve divider,Curve seam,Plane plane,Vector3d shift,double tolerance)
    {
      var x=seam.PointAtEnd-seam.PointAtStart;
      if(!x.Unitize())return null;
      var frame=new Plane(seam.PointAtNormalizedLength(0.5)+shift,x,Vector3d.CrossProduct(plane.Normal,x));
      var bounds=outline.GetBoundingBox(frame);
      double pad=Math.Max(InitialLayoutGap,bounds.Diagonal.Length);
      using var probe=new LineCurve(frame.PointAt(bounds.Min.X-pad,0),frame.PointAt(bounds.Max.X+pad,0));
      var sections=PlanarPartSplitter.ClipCurve(probe,outline,plane,tolerance);
      try
      {
        // Keep the span through the original seam, not the next crossing in an unrelated lobe.
        var shifted=sections.FirstOrDefault(section=>section.ClosestPoint(frame.Origin,out _,tolerance));
        if(shifted==null)return null;
        using var hits=Intersection.CurveCurve(shifted,divider,tolerance,tolerance);
        if(hits==null||hits.Count>0)return null;
        var loops=TryTrimBoundaryPair(outline,shifted,tolerance);
        if(loops==null)return null;
        try
        {
          // A disjoint divider on the other side of the seam adds allowance without removing the original piece.
          var point=seam.PointAtNormalizedLength(0.5);
          return loops.FirstOrDefault(loop=>loop.Contains(point,plane,tolerance)==PointContainment.Inside)?.DuplicateCurve();
        }
        finally{foreach(var loop in loops)loop.Dispose();}
      }
      finally{foreach(var section in sections)section.Dispose();}
    }

    private static double CurveArea(Curve curve)
    {using var mass=AreaMassProperties.Compute(curve);return mass?.Area??0;}
    private static Curve AllowanceFootprint(Curve nominal,Plane plane,double allowance,double tolerance)
    {
      var left=nominal.Offset(plane,allowance,tolerance,CurveOffsetCornerStyle.Sharp)??[];
      var right=nominal.Offset(plane,-allowance,tolerance,CurveOffsetCornerStyle.Sharp)??[];
      try
      {
        double area=CurveArea(nominal);
        var outward=left.Concat(right).Where(curve=>curve.IsClosed&&CurveArea(curve)>area+tolerance*tolerance)
          .Where(curve=>curve.Contains(nominal.PointAtNormalizedLength(0.5),plane,tolerance) is PointContainment.Inside or PointContainment.Coincident)
          .OrderByDescending(CurveArea).FirstOrDefault();
        return outward?.DuplicateCurve()??throw new InvalidOperationException("could not extend the split allowance to the original cut edge");
      }
      finally{foreach(var curve in left.Concat(right))curve.Dispose();}
    }

    private static IEnumerable<double> FiniteBooleanTolerances(double preferred,double modelTolerance)
    {
      yield return preferred;
      if(modelTolerance>preferred)yield return modelTolerance;
    }

    private static Curve[] ClipFiniteAllowance(Curve footprint,Curve outline,Plane plane,IEnumerable<Curve> seams,
      double allowance,double preferred,double tolerance,out double usedTolerance)
    {
      usedTolerance=preferred;
      foreach(double trial in FiniteBooleanTolerances(preferred,tolerance))
      {
        var clipped=Curve.CreateBooleanIntersection(footprint,outline,trial)??[];
        if(clipped.Length>0&&clipped.All(loop=>loop.IsValid&&loop.IsClosed))
        { usedTolerance=trial;return clipped; }
        foreach(var loop in clipped)loop.Dispose();
      }

      usedTolerance=tolerance;
      // A near-tangent offset can leave the ordinary Boolean without a crossing to start from.
      var relation=Curve.PlanarClosedCurveRelationship(footprint,outline,plane,tolerance);
      if(relation==RegionContainment.AInsideB)return [footprint.DuplicateCurve()];
      if(relation==RegionContainment.BInsideA)return [outline.DuplicateCurve()];

      var samples=new List<Point3d>();
      foreach(var seam in seams)
      {
        var across=seam.PointAtEnd-seam.PointAtStart;
        if(!across.Unitize())continue;
        var offset=Vector3d.CrossProduct(plane.Normal,across)*(allowance*0.5);
        for(int index=1;index<ConfiguredBoundarySamples;index++)
        {
          var center=seam.PointAtNormalizedLength((double)index/ConfiguredBoundarySamples);
          foreach(var point in new[]{center+offset,center-offset})
            if(outline.Contains(point,plane,tolerance)==PointContainment.Inside&&
              footprint.Contains(point,plane,tolerance)==PointContainment.Inside)samples.Add(point);
        }
      }
      if(samples.Count==0)return [];
      using var regions=Curve.CreateBooleanRegions([footprint,outline],plane,samples,true,tolerance);
      if(regions==null)return [];
      var loops=new List<Curve>();
      foreach(int index in Enumerable.Range(0,regions.PointCount).Select(regions.RegionPointIndex)
        .Where(index=>index>=0&&index<regions.RegionCount).Distinct())
      {
        var boundaries=regions.RegionCurves(index);
        if(boundaries.Length==1&&boundaries[0].IsValid&&boundaries[0].IsClosed)loops.Add(boundaries[0]);
        else
        {
          foreach(var curve in boundaries.Concat(loops))curve.Dispose();
          return [];
        }
      }
      if(loops.Count>0)Log.Write("vPartSplit","recovered corner allowance using {0} closed regions",loops.Count);
      return loops.ToArray();
    }

    private static Curve FiniteSplitPath(Curve outline,Curve finished,Curve seam,Plane plane,double tolerance,LocalCut? cut=null)
    {
      Point3d OuterEnd(Point3d point,Point3d opposite,Point3d? anchor)
      {
        bool Clear(Point3d end)
        {
          for(int sample=1;sample<ConfiguredBoundarySamples;sample++)
            if(finished.Contains(point+(end-point)*sample/ConfiguredBoundarySamples,plane,tolerance)==PointContainment.Inside)return false;
          return true;
        }
        if(anchor.HasValue&&Clear(anchor.Value))return anchor.Value;
        if(!anchor.HasValue&&outline.ClosestPoint(point,out double parameter))
        {
          var closest=outline.PointAt(parameter);
          if(Clear(closest))return closest;
          var direction=point-opposite;
          if(direction.Unitize())
          {
            // At a dart tip the closest edge can be across a flank. Try directions on either side of the seam continuation.
            for(int index=0;index<ConnectorRayDivisions;index++)
            {
              int step=index%2==0?-index/2:(index+1)/2;
              var ray=direction;
              ray.Rotate(step*(2*Math.PI/ConnectorRayDivisions),plane.Normal);
              using var hits=Intersection.CurveLine(outline,new Line(point,point+ray),tolerance,tolerance);
              var hit=hits?.Where(hit=>hit.IsPoint&&(hit.PointA-point)*ray>tolerance).MinBy(hit=>hit.PointA.DistanceToSquared(point));
              if(hit!=null&&Clear(hit.PointA))return hit.PointA;
            }
          }
        }
        throw new InvalidOperationException("the split's allowance connector would cross finished material");
      }
      var points=new[]{OuterEnd(seam.PointAtStart,seam.PointAtEnd,cut?.OuterStart),seam.PointAtStart,seam.PointAtEnd,
        OuterEnd(seam.PointAtEnd,seam.PointAtStart,cut?.OuterEnd)}
        .Aggregate(new List<Point3d>(),(values,point)=>{if(values.Count==0||values[^1].DistanceTo(point)>tolerance)values.Add(point);return values;});
      return new PolylineCurve(points);
    }

    private static List<Panel> BuildEndpointPanels(Part part,PlanarPartSplitter.Proposal proposal,IReadOnlyList<LocalCut> cuts,
      PlanarPartSplitter.Settings settings,double tolerance,out double maximumWidth,bool includeDetails)
    {
      maximumWidth=0;var panels=new List<Panel>();var seams=new List<Curve>();var paths=new List<Curve>();
      var nominal=new List<Curve>();var outer=new List<Curve>();
      try
      {
        var source=GetSourceDetails(part,tolerance);var finished=source.FinishedBoundary??part.Outline;
        double booleanTolerance=Math.Max(RhinoMath.ZeroTolerance,tolerance*Math.Clamp(ConfiguredAllowanceBooleanToleranceFactor,RhinoMath.ZeroTolerance,1));
        foreach(int index in Enumerable.Range(0,cuts.Count))
        {
          var seam=SplitLine(part,proposal,cuts,index,tolerance)??throw new InvalidOperationException("finite split has no endpoints");seams.Add(seam);
          paths.Add(FiniteSplitPath(part.Outline,finished,seam,part.Plane,tolerance,cuts[index]));
        }
        nominal=PartitionBoundary(finished,seams,part.Plane,tolerance);
        double areaTolerance=tolerance*finished.GetLength()*ConfiguredCoverageToleranceFactor;
        if(nominal.Count!=cuts.Count+1||nominal.Count>settings.MaxParts||Math.Abs(nominal.Sum(CurveArea)-source.NominalArea)>areaTolerance)
          throw new InvalidOperationException("finite splits do not preserve the complete finished area");
        nominal=nominal.OrderBy(loop=>PlanarPartSplitter.FrameY(proposal.Frame,loop.GetBoundingBox(true).Center)).ToList();
        using var firstCut=cuts.Count==1&&settings.Allowance>tolerance?
          TryOffsetDividerPiece(part.Outline,paths[0],seams[0],part.Plane,cuts[0].Frame.YAxis*settings.Allowance,tolerance):null;
        using var secondCut=firstCut!=null?
          TryOffsetDividerPiece(part.Outline,paths[0],seams[0],part.Plane,-cuts[0].Frame.YAxis*settings.Allowance,tolerance):null;
        if(firstCut!=null&&secondCut!=null)
        {
          var seam=seams[0];
          var across=cuts[0].Frame.YAxis;
          var middle=seam.PointAtNormalizedLength(0.5);
          var probe=middle+across*(tolerance*ConfiguredBoundaryToleranceFactor);
          bool firstIsPositive=nominal[0].Contains(probe,part.Plane,tolerance)==PointContainment.Inside;
          bool secondIsPositive=nominal[1].Contains(probe,part.Plane,tolerance)==PointContainment.Inside;
          if(firstIsPositive!=secondIsPositive)
          {
            for(int region=0;region<nominal.Count;region++)
            {
              bool positive=region==0?firstIsPositive:secondIsPositive;
              var cut=(positive?secondCut:firstCut).DuplicateCurve();
              var frame=cuts[0].Frame;
              var bounds=cut.GetBoundingBox(frame);
              var panel=new Panel(cut,bounds,[nominal[region].DuplicateCurve()],region){Frame=frame,NominalArea=CurveArea(nominal[region]),Finite=true};
              panels.Add(panel);panel.Seams.Add(0);
              maximumWidth=Math.Max(maximumWidth,bounds.Max.Y-bounds.Min.Y);
              AddSewLine(part,panel,seam,positive?across:-across,settings.Allowance,tolerance);
              if(includeDetails)AddCurveDetails(part,source,panel,tolerance);
            }
            if(includeDetails)AssignNonCurveDetails(part,panels,tolerance);
            return panels;
          }
        }
        outer=PartitionBoundary(part.Outline,paths,part.Plane,tolerance);
        var assigned=nominal.Select(_=>new List<Curve>()).ToArray();
        foreach(var piece in outer)
        {
          var scores=nominal.Select(loop=>
          {
            var shared=Curve.CreateBooleanIntersection(loop,piece,tolerance)??[];
            try{return shared.Sum(CurveArea);}finally{foreach(var curve in shared)curve.Dispose();}
          }).ToArray();
          int owner=Array.IndexOf(scores,scores.Max());
          if(scores[owner]<=tolerance*tolerance)
          {
            var point=piece.GetBoundingBox(true).Center;
            owner=nominal.Select((loop,index)=>(index,Distance:loop.ClosestPoint(point,out double t)?loop.PointAt(t).DistanceToSquared(point):double.PositiveInfinity))
              .MinBy(value=>value.Distance).index;
          }
          assigned[owner].Add(piece);
        }
        for(int region=0;region<nominal.Count;region++)
        {
          var touching=seams.Select((line,index)=>(line,index)).Where(value=>Coincident(value.line,nominal[region],tolerance)).Select(value=>value.index).ToArray();
          Curve[] extra=[];
          Curve[] joined=[];
          try
          {
            double joinTolerance=booleanTolerance;
            // Offset the finished piece, not its bent allowance connectors, to keep the new cut edge straight.
            if(settings.Allowance>tolerance)
            {
              using var footprint=AllowanceFootprint(nominal[region],part.Plane,settings.Allowance,tolerance);
              extra=ClipFiniteAllowance(footprint,part.Outline,part.Plane,touching.Select(index=>seams[index]),
                settings.Allowance,booleanTolerance,tolerance,out joinTolerance);
              if(extra.Length==0)throw new InvalidOperationException("split allowance could not be intersected with the original cutting boundary");
            }
            foreach(double trial in FiniteBooleanTolerances(joinTolerance,tolerance))
            {
              var merged=Curve.CreateBooleanUnion(assigned[region].Concat(extra),trial)??[];
              if(merged.Length==1&&merged[0].IsValid&&merged[0].IsClosed){joined=merged;break;}
              foreach(var curve in merged)curve.Dispose();
            }
          }
          finally{foreach(var curve in extra)curve.Dispose();}
          if(joined.Length!=1){foreach(var curve in joined)curve.Dispose();throw new InvalidOperationException("finite split part is disconnected");}
          var along=touching.Aggregate(Vector3d.Zero,(sum,index)=>sum+cuts[index].Frame.YAxis);
          if(!along.Unitize())along=proposal.Frame.YAxis;
          var frame=new Plane(part.Plane.Origin,Vector3d.CrossProduct(along,part.Plane.Normal),along);var bounds=joined[0].GetBoundingBox(frame);
          var panel=new Panel(joined[0],bounds,[nominal[region].DuplicateCurve()],region){Frame=frame,NominalArea=CurveArea(nominal[region]),Finite=true};panels.Add(panel);
          panel.Seams.UnionWith(touching);maximumWidth=Math.Max(maximumWidth,bounds.Max.Y-bounds.Min.Y);
          foreach(int index in touching)
          {
            var seam=seams[index];
            var inward=SeamInward(part,panel,seam.PointAtNormalizedLength(0.5),cuts[index].Frame.YAxis,tolerance);
            AddSewLine(part,panel,seam,inward,settings.Allowance,tolerance);
          }
          if(includeDetails)AddCurveDetails(part,source,panel,tolerance);
        }
        if(includeDetails)AssignNonCurveDetails(part,panels,tolerance);
        return panels;
      }
      catch(Exception ex){foreach(var panel in panels)panel.Dispose();Log.Write("vPartSplit","finite split rejected: {0}",ex.Message);return [];}
      finally{foreach(var curve in seams.Concat(paths).Concat(nominal).Concat(outer))curve.Dispose();}
    }
    private static SourceDetails GetSourceDetails(Part part,double tolerance) => SourceCache.GetValue(part,source=>
    {
      using var mass=AreaMassProperties.Compute(source.Outline);
      double area=mass?.Area??throw new InvalidOperationException("source area could not be measured");
      var sewItems=source.Items.Where(item=>item.Geometry is Curve&&!IsNotch(item)&&IsSewBoundaryCandidate(item)).ToArray();
      var loops=GroupBoundaryTopology.PlanarRegions(sewItems.Select(item=>(Curve)item.Geometry).ToArray(),tolerance,tolerance);
      try
      {
        var finished=loops.Where(loop=>loop.IsClosed&&loop.IsInPlane(source.Plane,tolerance))
          .Select(loop=>{using var properties=AreaMassProperties.Compute(loop);return (Loop:loop,Area:properties?.Area??0);})
          .Where(candidate=>candidate.Area<=area+tolerance*source.Outline.GetLength()&&
            (candidate.Area>=area*ConfiguredMinimumFinishedAreaRatio||sewItems.Any(item=>item.Attributes.GetUserString("vSeam.sourceRoot")!=null)))
          .Where(candidate=>Coincident(candidate.Loop,source.Outline,tolerance)||
            source.Outline.Contains(candidate.Loop.PointAtNormalizedLength(0.5),source.Plane,tolerance) is PointContainment.Inside or PointContainment.Coincident)
          .OrderByDescending(candidate=>candidate.Area).FirstOrDefault().Loop;
        var items=new List<SourceItem>();
        foreach(var item in source.Items)
        {
          if(item.Geometry is not Curve curve)continue;
          bool notch=IsNotch(item);
          bool cutEdge=!notch&&item.Attributes.LayerIndex==source.Attributes.LayerIndex;
          if(cutEdge&&Coincident(curve,source.Outline,tolerance))continue;
          bool finishedEdge=!notch&&IsSewBoundaryCandidate(item)&&Coincident(curve,finished??source.Outline,tolerance);
          items.Add(new(item,curve.GetBoundingBox(source.Plane),cutEdge,finishedEdge));
        }
        using var finishedMass=finished==null?null:AreaMassProperties.Compute(finished);
        return new(items,area,finished?.DuplicateCurve()){NominalArea=finishedMass?.Area??area,Tolerance=tolerance};
      }
      finally {foreach(var loop in loops)loop.Dispose();}
    });

    private static bool BoundsOverlap(BoundingBox a,BoundingBox b,double tolerance) =>
      a.Max.X>=b.Min.X-tolerance&&b.Max.X>=a.Min.X-tolerance&&a.Max.Y>=b.Min.Y-tolerance&&b.Max.Y>=a.Min.Y-tolerance;

    private static void ReplacePanels(State state,List<Panel> panels)
      =>ReplacePanelsCore(state,panels,null);
    private static void ReplacePanelsCore(State state,List<Panel> panels,IReadOnlyCollection<Panel>? retained)
    {
      foreach(var panel in panels.Where(panel=>!state.Panels.Contains(panel)))
      {
        var center=panel.Frame.PointAt(panel.Bounds.Center.X,panel.Bounds.Center.Y,panel.Bounds.Center.Z);
        var previous=state.Panels.Where(old=>old.BandIndex==panel.BandIndex&&old.CompactFit!=null)
          .OrderBy(old=>old.Frame.PointAt(old.Bounds.Center.X,old.Bounds.Center.Y,old.Bounds.Center.Z).DistanceToSquared(center)).FirstOrDefault();
        if(previous?.CompactFit is {} fit)panel.CompactSeed=fit.Plane;
      }
      foreach(var panel in state.Panels)if(!panels.Contains(panel)&&retained?.Contains(panel)!=true)panel.Dispose();
      state.Panels=panels;
    }

    private static LocalCut ReverseCut(LocalCut cut)=>
      cut with{Frame=new Plane(cut.Frame.Origin,-cut.Frame.XAxis,-cut.Frame.YAxis),Start=cut.End,End=cut.Start,OuterStart=cut.OuterEnd,OuterEnd=cut.OuterStart};

    private static bool TryInsertCut(State state,LocalCut candidate,double tolerance)
    {
      var proposal=state.Proposal;
      var cuts=state.Cuts?.ToList()??proposal.Seams.Select(position=>new LocalCut(new Plane(proposal.Frame.PointAt(0,position),proposal.Frame.XAxis,proposal.Frame.YAxis))).ToList();
      if(candidate.Frame.YAxis*proposal.Frame.YAxis<0)
        candidate=ReverseCut(candidate);
      double position=PlanarPartSplitter.FrameY(proposal.Frame,candidate.Frame.Origin);
      if(position<=proposal.MinY+tolerance||position>=proposal.MaxY-tolerance||
        cuts.Any(cut=>Math.Abs(PlanarPartSplitter.FrameY(proposal.Frame,cut.Frame.Origin)-position)<=tolerance))return false;
      cuts.Add(candidate);cuts=cuts.OrderBy(cut=>PlanarPartSplitter.FrameY(proposal.Frame,cut.Frame.Origin)).ToList();
      var next=proposal with{Seams=cuts.Select(cut=>PlanarPartSplitter.FrameY(proposal.Frame,cut.Frame.Origin)).ToList()};
      var panels=BuildLocalPanels(state.Part,next,cuts,EditingSettings(state,tolerance),tolerance,out _);
      if(panels.Count<=state.Panels.Count)
      { foreach(var panel in panels)panel.Dispose();return false; }
      ReplacePanels(state,panels);state.Cuts=cuts;state.Proposal=next;
      Log.Write("vPartSplit","manual cross-cut added cuts={0} parts={1}",cuts.Count,panels.Count);
      return true;
    }
    private static bool TryRemoveCut(State state,int index,double tolerance)
    {
      var cuts=state.Cuts?.ToList()??state.Proposal.Seams.Select(position=>new LocalCut(new Plane(state.Proposal.Frame.PointAt(0,position),state.Proposal.Frame.XAxis,state.Proposal.Frame.YAxis))).ToList();
      if(index<0||index>=cuts.Count)return false;
      cuts.RemoveAt(index);
      var proposal=state.Proposal with{Seams=cuts.Select(cut=>PlanarPartSplitter.FrameY(state.Proposal.Frame,cut.Frame.Origin)).ToList()};
      var settings=Settings(state.Direction) with{Width=IntermediateWidthLimit};
      var panels=cuts.Count==0?BuildPanels(state.Part,proposal,settings,tolerance):BuildLocalPanels(state.Part,proposal,cuts,settings,tolerance,out _);
      if(panels.Count==0)return false;
      ReplacePanels(state,panels);state.Proposal=proposal;state.Cuts=cuts;state.ActiveCut=Math.Min(index,Math.Max(0,cuts.Count-1));
      Log.Write("vPartSplit","manual cross-cut removed cuts={0} parts={1}",cuts.Count,panels.Count);return true;
    }

    private static IReadOnlyList<CutPreview> CachedCutPreviews(State state,double tolerance)
    {
      if(ReferenceEquals(state.CachedProposal,state.Proposal)&&ReferenceEquals(state.CachedCuts,state.Cuts))return state.CutPreviews;
      foreach(var cut in state.CutPreviews)cut.Dispose();state.CutPreviews.Clear();
      bool finite=state.Panels.Any(panel=>panel.Finite);
      for(int index=0;index<state.Proposal.Seams.Count;index++)
      {
        var line=SplitLine(state.Part,state.Proposal,state.Cuts,index,tolerance);
        if(line==null)throw new InvalidOperationException("split has no boundary intersections");
        state.CutPreviews.Add(new(line,ReferenceSplitSegments(state.Part,line,finite,tolerance,state.Cuts?[index])));
      }
      state.CachedProposal=state.Proposal;state.CachedCuts=state.Cuts;
      return state.CutPreviews;
    }

    private static bool TryFittedCrossCuts(Part part,PlanarPartSplitter.Settings settings,double tolerance,
      out PlanarPartSplitter.Proposal proposal,out List<LocalCut>? cuts,out List<Panel> panels,CutGuides? guides,LocalCut? pinned=null)
    {
      proposal=null!;cuts=null;panels=[];
      var whole=PlanarFit.FitCurve(part.Outline,part.Plane,IntermediateWidthLimit,tolerance);
      if(whole==null)return false;
      bool minimizeMaterial=_autoGoal==AutoGoal.MinimumMaterial;
      var frame=guides?.Frame(part.Plane)??whole.Plane;
      if(!frame.IsValid)return false;
      if(guides==null&&whole.Width>whole.Height)frame.Rotate(Math.PI/2,frame.Normal);
      PlanarFit.Fit? fittingWhole=minimizeMaterial?PlanarFit.FitCurveByRollLength(part.Outline,frame,settings.Width,tolerance):
        VerticalWidth(whole.Bounds)<=settings.Width+tolerance?whole:PlanarFit.FitCurve(part.Outline,part.Plane,settings.Width,tolerance);
      if(guides!=null)return TryFittedDirection(part,settings,tolerance,frame,fittingWhole,settings.MaxParts,minimizeMaterial,
        out proposal,out cuts,out panels,guides,pinned);
      var progress=ProgressFrame(part,settings.Samples).YAxis;
      foreach(var axis in new[]{frame,new Plane(frame.Origin,-frame.YAxis,frame.XAxis)})
      {
        if(!minimizeMaterial&&panels.Count is >0 and <=2)break; // The whole-part fit is independent of cut direction.
        var oriented=axis.YAxis*progress<0?new Plane(axis.Origin,-axis.XAxis,-axis.YAxis):axis;
        int maxParts=!minimizeMaterial&&panels.Count>0?panels.Count-1:settings.MaxParts;
        if(!TryFittedDirection(part,settings,tolerance,oriented,fittingWhole,maxParts,minimizeMaterial,
          out var candidate,out var local,out var built))continue;
        bool better=panels.Count==0||!minimizeMaterial||
          candidate.MaterialLength<proposal.MaterialLength-tolerance||
          Math.Abs(candidate.MaterialLength-proposal.MaterialLength)<=tolerance&&built.Count<panels.Count;
        if(!better){foreach(var panel in built)panel.Dispose();continue;}
        foreach(var panel in panels)panel.Dispose();
        proposal=candidate;cuts=local;panels=built;
      }
      return panels.Count>0;
    }

    private static bool TryFittedDirection(Part part,PlanarPartSplitter.Settings settings,double tolerance,Plane frame,
      PlanarFit.Fit? fittingWhole,int maxParts,bool minimizeMaterial,out PlanarPartSplitter.Proposal proposal,out List<LocalCut>? cuts,out List<Panel> panels,
      CutGuides? guides=null,LocalCut? pinned=null)
    {
      proposal=null!;cuts=null;panels=[];
      if(!PlanarFit.TryBounds(part.Outline,frame,out var bounds))return false;
      // Guide stations measure progress along both curves, not the common projected Y of parallel strips.
      double min=guides==null?bounds.Min.Y:0,max=guides?.Length??bounds.Max.Y;
      double span=max-min;if(!double.IsFinite(span)||span<=tolerance)return false;
      double? fixedStation=pinned?.GuideStation;
      if(pinned!=null&&(guides==null||fixedStation is not double pin||!double.IsFinite(pin)||pin<=min+tolerance||pin>=max-tolerance))return false;
      var started=Stopwatch.GetTimestamp();
      long clipTicks=0,fitTicks=0,panelTicks=0,detailTicks=0;
      int clipCalls=0,fitCalls=0,panelTrials=0,reusedWidthFits=0,detailTrials=0;
      double Milliseconds(long ticks)=>ticks*(1000.0/Stopwatch.Frequency);
      PlanarFit.Fit? Fit(Curve curve,Plane seedFrame)
      {
        var start=Stopwatch.GetTimestamp();
        var result=minimizeMaterial?PlanarFit.FitCurveByRollLength(curve,seedFrame,settings.Width,tolerance):
          PlanarFit.FitCurve(curve,seedFrame,settings.Width,tolerance);
        Interlocked.Add(ref fitTicks,Stopwatch.GetTimestamp()-start);
        Interlocked.Increment(ref fitCalls);
        return result;
      }
      var seed=PlanarPartSplitter.AtPosition(frame,min,max,settings,null);
      int divisions=Math.Clamp(Math.Max(ConfiguredAutoFitStations,seed?.Seams.Count+1??1),MinimumAutoFitStations,MaximumAutoFitStations);
      var finished=SplitBoundary(part,tolerance);
      var finishedBounds=finished.GetBoundingBox(frame);
      var clipBounds=guides==null?part.Outline.GetBoundingBox(frame):BoundingBox.Empty;
      var guideCuts=new Dictionary<double,LocalCut?>();
      if(fixedStation is double required)guideCuts.Add(required,pinned);
      LocalCut? GuideCut(double position)
      {
        if(guides==null||position<=min+tolerance||position>=max-tolerance)return null;
        if(!guideCuts.TryGetValue(position,out var cut))guideCuts[position]=cut=guides.At(position,finished,part.Plane,tolerance);
        return cut;
      }
      var intervalCache=new Dictionary<(double Lower,double Upper),FittedInterval?>();
      FittedInterval? MeasureInterval(Curve outline,double lower,double upper,LocalCut? lowerCut,LocalCut? upperCut,bool widthOnly,out bool widthConfirmed)
      {
        widthConfirmed=false;
        if(fixedStation is double at&&lower<at&&upper>at)return null;
        FittedInterval? result=null;
        if(lower==min&&upper==max)
        {
          if(fittingWhole!=null)result=new(fittingWhole,MaterialLength(fittingWhole.Bounds,settings.Width,tolerance));
        }
        else if(guides==null?Math.Min(upper,finishedBounds.Max.Y)-Math.Max(lower,finishedBounds.Min.Y)>tolerance:
          (lower==min||lowerCut!=null)&&(upper==max||upperCut!=null))
        {
          var clipStart=Stopwatch.GetTimestamp();
          var loops=guides!=null?ClipLocalBand(outline,lowerCut,upperCut,settings.Allowance,tolerance):
            PlanarPartSplitter.ClipBand(outline,frame,clipBounds,lower-(lower>min?settings.Allowance:0),upper+(upper<max?settings.Allowance:0),tolerance);
          Interlocked.Add(ref clipTicks,Stopwatch.GetTimestamp()-clipStart);
          Interlocked.Increment(ref clipCalls);
          try
          {
            if(loops.Length==1&&loops[0].IsClosed)
            {
              var loop=loops[0];
              // Keep the original yes/no width check. In MinimumMaterial the same clip can also supply its scored fit.
              if(widthOnly&&PlanarFit.TryBounds(loop,frame,out var measured)&&VerticalWidth(measured)<=settings.Width)
              {
                widthConfirmed=true;
                if(!minimizeMaterial)return null;
              }
              if(Fit(loop,frame) is {} fit)result=new(fit,MaterialLength(fit.Bounds,settings.Width,tolerance));
            }
          }
          finally{foreach(var loop in loops)loop.Dispose();}
        }
        return result;
      }
      var widthOnlyFits=new Dictionary<(double Lower,double Upper),FittedInterval?>();
      bool PromoteWidthFit((double Lower,double Upper) key)
      {
        // Do not replace the affirmative width check until a caller actually needs a scored result.
        if(!minimizeMaterial||!widthOnlyFits.Remove(key,out var fit))return false;
        intervalCache.Add(key,fit);
        reusedWidthFits++;
        return true;
      }
      FittedInterval? FitInterval(double lower,double upper)
      {
        var key=(lower,upper);
        if(intervalCache.TryGetValue(key,out var result))return result;
        if(PromoteWidthFit(key))return intervalCache[key];
        intervalCache[key]=result=MeasureInterval(part.Outline,lower,upper,GuideCut(lower),GuideCut(upper),false,out _);
        return result;
      }
      bool FitsInterval(double lower,double upper)
      {
        var key=(lower,upper);
        if(intervalCache.TryGetValue(key,out var cached))return cached!=null;
        if(widthOnlyFits.ContainsKey(key))return true;
        var result=MeasureInterval(part.Outline,lower,upper,GuideCut(lower),GuideCut(upper),true,out bool widthConfirmed);
        if(widthConfirmed){widthOnlyFits.Add(key,result);return true;}
        intervalCache[key]=result;
        return result!=null;
      }
      var stationCache=new Dictionary<double,bool>();
      bool IsStation(double value)
      {
        if(guides!=null)return GuideCut(value)!=null;
        if(!stationCache.TryGetValue(value,out bool result))
          stationCache[value]=result=CrossSection(finished,new Plane(frame.PointAt(0,value),frame.XAxis,frame.YAxis),tolerance,out _,out _,out _);
        return result;
      }
      var candidates=new List<double>{min,max};
      if(fixedStation is double pinnedPosition)candidates.Add(pinnedPosition);
      if(fittingWhole==null||minimizeMaterial||fixedStation.HasValue)
      {
        candidates.AddRange(Enumerable.Range(1,divisions-1).Select(index=>min+span*index/divisions));
        candidates.AddRange(seed?.Seams??[]);
      }
      if(fittingWhole==null||fixedStation.HasValue)
      {
        // Width frontiers add feasible cut positions between grid stations, from both ends.
        var ranges=fixedStation is double station?new[]{(min,station),(station,max)}:new[]{(min,max)};
        foreach(var (start,stop) in ranges)
        foreach(bool reverse in new[]{false,true})
        {
          double cursor=reverse?stop:start,end=reverse?start:stop;
          for(int piece=0;piece<maxParts-1;piece++)
          {
            if(FitInterval(Math.Min(cursor,end),Math.Max(cursor,end))!=null)break;
            double near=0,far=Math.Abs(end-cursor);double? best=null;
            for(int pass=0;pass<Math.Clamp(ConfiguredAutoFitRefinementPasses,1,MaximumAutoFitRefinementPasses)&&far-near>tolerance;pass++)
            {
              double distance=(near+far)/2,position=cursor+(reverse?-distance:distance);
            if(IsStation(position)&&FitsInterval(Math.Min(cursor,position),Math.Max(cursor,position)))
              {near=distance;best=position;}
              else far=distance;
            }
            if(best==null||Math.Abs(best.Value-cursor)<=tolerance)break;
            candidates.Add(best.Value);cursor=best.Value;
          }
        }
      }
      var positions=candidates.Where(value=>value==min||value==max||IsStation(value))
        .Where(value=>fixedStation is not double at||value==at||Math.Abs(value-at)>tolerance)
        .Order().Aggregate(new List<double>(),(values,value)=>
          {if(values.Count==0||value-values[^1]>tolerance)values.Add(value);return values;});
      void ReportTimings(int selectedParts)
      {
        // Clip and fit work can overlap across workers; only elapsedMs is wall time.
        Log.Write("vPartSplit","fit timing goal={0} direction={1} width={2:G6} guided={3} stations={4} selectedParts={5} workers={6} " +
          "elapsedMs={7:F1} clipCalls={8} clipWorkMs={9:F1} fitCalls={10} fitWorkMs={11:F1} panelTrials={12} panelBuildMs={13:F1} reusedWidthFits={14} detailTrials={15} detailBuildMs={16:F1}",
          _autoGoal,settings.Direction,settings.Width,guides!=null,positions.Count,selectedParts,ConfiguredFitWorkers,
          Stopwatch.GetElapsedTime(started).TotalMilliseconds,clipCalls,Milliseconds(clipTicks),fitCalls,Milliseconds(fitTicks),
          panelTrials,Milliseconds(panelTicks),reusedWidthFits,detailTrials,Milliseconds(detailTicks));
      }
      void CacheLayer(IEnumerable<(int Lower,int Upper)> reachable)
      {
        if(ConfiguredFitWorkers==1)return;
        var pending=reachable.Select(pair=>(Lower:positions[pair.Lower],Upper:positions[pair.Upper]))
          .Where(pair=>!intervalCache.ContainsKey(pair)&&!PromoteWidthFit(pair))
          .Select(pair=>(pair.Lower,pair.Upper,LowerCut:GuideCut(pair.Lower),UpperCut:GuideCut(pair.Upper))).ToArray();
        if(pending.Length<2)return;
        int workers=Math.Min(pending.Length,ConfiguredFitWorkers);
        var copies=new List<Curve>(workers);
        try
        {
          // Workers only use private geometry. Merge results on the command thread before scoring the layout.
          for(int worker=0;worker<workers;worker++)copies.Add(part.Outline.DuplicateCurve());
          var results=new FittedInterval?[pending.Length];
          int next=-1;
          Parallel.For(0,workers,new ParallelOptions{MaxDegreeOfParallelism=workers},worker=>
          {
            for(int index=Interlocked.Increment(ref next);index<pending.Length;index=Interlocked.Increment(ref next))
            {
              var pair=pending[index];
              results[index]=MeasureInterval(copies[worker],pair.Lower,pair.Upper,pair.LowerCut,pair.UpperCut,false,out _);
            }
          });
          for(int index=0;index<pending.Length;index++)intervalCache.Add((pending[index].Lower,pending[index].Upper),results[index]);
        }
        finally{foreach(var copy in copies)copy.Dispose();}
      }
      var trials=minimizeMaterial?MinimumMaterialStations(positions,maxParts,settings,tolerance,
        (lower,upper)=>FitInterval(lower,upper)?.Length??double.PositiveInfinity,CacheLayer):
        FewestSplitStations(positions,maxParts,settings,tolerance,IsStation,FitsInterval,
          (lower,upper)=>FitInterval(lower,upper)?.Length??double.PositiveInfinity,CacheLayer);
      foreach(var stations in trials)
      {
        if(fixedStation is double at&&!stations.Contains(at))continue;
        int count=stations.Length-1;
        var seams=stations.Skip(1).Take(count-1).ToList();
        double length=settings.Gap*(count-1);
        var local=guides==null?seams.Select(position=>new LocalCut(new Plane(frame.PointAt(0,position),frame.XAxis,frame.YAxis))).ToList():
          seams.Select(position=>GuideCut(position)!).ToList();
        var next=new PlanarPartSplitter.Proposal(frame,bounds.Min.Y,bounds.Max.Y,
          guides==null?seams:local.Select(cut=>PlanarPartSplitter.FrameY(frame,cut.Frame.Origin)).ToList(),0);
        var editing=settings with{Width=IntermediateWidthLimit};
        var panelsStarted=Stopwatch.GetTimestamp();
        var built=guides!=null&&local.Count>0?
          BuildLocalPanelsCore(part,next,local,editing,tolerance,out _,null,-1,includeDetails:false):
          BuildPanels(part,next,editing,tolerance,includeDetails:false);
        panelTicks+=Stopwatch.GetTimestamp()-panelsStarted;
        panelTrials++;
        bool valid=built.Count==count&&Math.Abs(built.Sum(panel=>panel.NominalArea)-GetSourceDetails(part,tolerance).NominalArea)
          <=tolerance*finished.GetLength()*ConfiguredCoverageToleranceFactor;
        if(!valid){foreach(var panel in built)panel.Dispose();continue;}
        foreach(var panel in built)
        {
          var expected=FitInterval(stations[panel.BandIndex],stations[panel.BandIndex+1])?.Fit;
          if(expected==null){valid=false;break;}
          if(!PlanarFit.TryBounds(panel.Cut,expected.Plane,out var measured)){valid=false;break;}
          var fitted=new PlanarFit.Fit(expected.Plane,measured,expected.Angle);
          if(VerticalWidth(measured)>settings.Width+tolerance)
          {fitted=Fit(panel.Cut,panel.Frame);if(fitted==null){valid=false;break;}}
          length+=MaterialLength(fitted.Bounds,settings.Width,tolerance);
          panel.CompactFit=fitted;panel.CompactWidth=settings.Width;panel.CompactRefined=true;
          panel.EditingFit=fitted;panel.EditingFitLimit=settings.Width;panel.EditingFitTolerance=tolerance;
        }
        if(!valid){foreach(var panel in built)panel.Dispose();continue;}
        var detailsStarted=Stopwatch.GetTimestamp();
        try
        {
          var source=GetSourceDetails(part,tolerance);
          foreach(var panel in built)AddCurveDetails(part,source,panel,tolerance);
          AssignNonCurveDetails(part,built,tolerance);
        }
        catch(Exception ex)
        {
          foreach(var panel in built)panel.Dispose();
          Log.Write("vPartSplit","fitted split details rejected: {0}",ex.Message);
          continue;
        }
        finally{detailTicks+=Stopwatch.GetTimestamp()-detailsStarted;detailTrials++;}
        proposal=next with{MaterialLength=length};cuts=local.Count>0?local:null;panels=built;
        ReportTimings(count);
        Log.Write("vPartSplit","fitted split direction={0} goal={1} parts={2} stations={3} width={4:G6} materialLength={5:G6} intervalTests={6} guided={7}",
          settings.Direction,_autoGoal,count,positions.Count-1,settings.Width,length,intervalCache.Count,guides!=null);
        return true;
      }
      ReportTimings(0);
      return false;
    }

    private static IEnumerable<(int Lower,int Upper)> ReachableIntervals(double[,] costs,int used,int firstUpper,int lastUpper)
    {
      for(int upper=firstUpper;upper<=lastUpper;upper++)for(int lower=used-1;lower<upper;lower++)
        if(double.IsFinite(costs[used-1,lower]))yield return (lower,upper);
    }

    private static IEnumerable<double[]> FewestSplitStations(IReadOnlyList<double> positions,int maxParts,PlanarPartSplitter.Settings settings,
      double tolerance,Func<double,bool> isStation,Func<double,double,bool> fits,Func<double,double,double> length,
      Action<IEnumerable<(int Lower,int Upper)>> cacheLayer)
    {
      int last=positions.Count-1;
      double span=positions[last]-positions[0];
      for(int count=1;count<=Math.Min(maxParts,last);count++)
      {
        var costs=new double[count+1,last+1];var ties=new double[count+1,last+1];var previous=new int[count+1,last+1];
        for(int used=0;used<=count;used++)for(int node=0;node<=last;node++)costs[used,node]=double.PositiveInfinity;
        costs[0,0]=0;
        var ranks=BandOrder(count,settings.Direction).Select((band,rank)=>(band,rank)).ToDictionary(pair=>pair.band,pair=>pair.rank);
        bool maxWidth=settings.Spacing==PlanarPartSplitter.SpacingMode.MaxWidth;
        double balance=settings.Spacing==PlanarPartSplitter.SpacingMode.Even?Math.Max(0,PlanarPartSplitter.ConfiguredEvenBalanceWeight)*count/span:0;
        for(int used=1;used<=count;used++)
        {
          // Measure only reachable bands that leave at least one station for each remaining piece.
          int firstUpper=used==count?last:used;
          int lastUpper=last-(count-used);
          var reachable=ReachableIntervals(costs,used,firstUpper,lastUpper);
          cacheLayer(reachable);
          foreach(var (lower,upper) in reachable)
          {
            double materialLength=length(positions[lower],positions[upper]);
            if(!double.IsFinite(materialLength))continue;
            double width=positions[upper]-positions[lower];
            double cost=costs[used-1,lower]+materialLength+settings.Gap+balance*width*width;
            double tie=ties[used-1,lower]-width*Math.Pow(1.0/(last+1),ranks[used-1]);
            if(double.IsFinite(costs[used,upper]))
            {
              bool better=maxWidth&&tie!=ties[used,upper]?tie<ties[used,upper]:
                cost<costs[used,upper]-tolerance||Math.Abs(cost-costs[used,upper])<=tolerance&&tie<ties[used,upper];
              if(!better)continue;
            }
            costs[used,upper]=cost;ties[used,upper]=tie;previous[used,upper]=lower;
          }
        }
        if(!double.IsFinite(costs[count,last]))continue;
        var nodes=new int[count+1];nodes[count]=last;
        for(int used=count;used>0;used--)nodes[used-1]=previous[used,nodes[used]];
        var chosen=nodes.Select(node=>positions[node]).ToArray();
        var centered=maxWidth&&settings.Direction==SplitDirection.Outward&&count>1?
          CenteredFittedStations(positions,count,tolerance,isStation,fits):null;
        if(centered!=null&&!centered.SequenceEqual(chosen))yield return centered;
        yield return chosen;
      }
    }

    private static IEnumerable<double[]> MinimumMaterialStations(IReadOnlyList<double> positions,int maxParts,PlanarPartSplitter.Settings settings,
      double tolerance,Func<double,double,double> length,Action<IEnumerable<(int Lower,int Upper)>> cacheLayer)
    {
      int last=positions.Count-1,limit=Math.Min(maxParts,last);
      var costs=new double[limit+1,last+1];var ties=new double[limit+1,last+1];var previous=new int[limit+1,last+1];
      for(int used=0;used<=limit;used++)for(int node=0;node<=last;node++)costs[used,node]=double.PositiveInfinity;
      costs[0,0]=0;
      bool even=settings.Spacing==PlanarPartSplitter.SpacingMode.Even;
      var results=new List<(double Length,double[] Stations)>();
      // One interval graph finds the shortest roll length for each piece count.
      for(int used=1;used<=limit;used++)
      {
        var reachable=ReachableIntervals(costs,used,used,last);
        cacheLayer(reachable);
        foreach(var (lower,upper) in reachable)
        {
          double cost=costs[used-1,lower]+length(positions[lower],positions[upper])+(used>1?settings.Gap:0);
          if(!double.IsFinite(cost))continue;
          double span=positions[upper]-positions[lower];
          double tie=ties[used-1,lower]+(even?span*span:0);
          if(cost>=costs[used,upper]-tolerance&&(cost>costs[used,upper]+tolerance||tie>=ties[used,upper]))continue;
          costs[used,upper]=cost;ties[used,upper]=tie;previous[used,upper]=lower;
        }
        if(!double.IsFinite(costs[used,last]))continue;
        var stations=new double[used+1];stations[used]=positions[last];
        int node=last;
        for(int band=used;band>0;band--){node=previous[band,node];stations[band-1]=positions[node];}
        results.Add((costs[used,last],stations));
      }
      double best=results.Count==0?double.PositiveInfinity:results.Min(result=>result.Length);
      return results.OrderBy(result=>result.Length<=best+tolerance?0:result.Length-best)
        .ThenBy(result=>result.Stations.Length).Select(result=>result.Stations);
    }

    private static double[]? CenteredFittedStations(IReadOnlyList<double> positions,int count,double tolerance,
      Func<double,bool> isStation,Func<double,double,bool> fits)
    {
      double start=positions[0],end=positions[^1],middle=start+(end-start)/2;
      bool even=count%2==0;
      if(even&&!isStation(middle))return null;
      double Mirror(double point)=>point==start?end:point==middle?middle:end-(point-start);
      bool IsPairStation(double point)=>isStation(point)&&isStation(Mirror(point));
      bool FitsPair(double lower,double upper)=>fits(lower,upper)&&fits(Mirror(upper),Mirror(lower));
      // Add the actual width frontier for the central band(s), rather than relying only on grid stations.
      double low=start,high=middle;
      double? frontier=null;
      for(int pass=0;pass<Math.Clamp(ConfiguredAutoFitRefinementPasses,1,MaximumAutoFitRefinementPasses)&&high-low>tolerance;pass++)
      {
        double cut=(low+high)/2;
        if(IsPairStation(cut)&&(even?FitsPair(cut,middle):fits(cut,Mirror(cut))))
        {frontier=cut;high=cut;}
        else low=cut;
      }
      var half=positions.Where(point=>point>start&&point<end).Select(point=>point<=middle?point:start+(end-point))
        .Concat(frontier is double value?new[]{value}:[]).Where(point=>point-start>tolerance&&middle-point>tolerance&&IsPairStation(point))
        .Append(start).Append(middle).Distinct().Order().ToArray();
      var impossible=new HashSet<(int Pairs,int Upper)>();
      List<double>? OuterPairs(int pairs,int upper)
      {
        if(pairs==0)return upper==0?[start]:null;
        if(impossible.Contains((pairs,upper)))return null;
        for(int lower=pairs-1;lower<upper;lower++)
        {
          if(half[upper]-half[lower]<=tolerance||!FitsPair(half[lower],half[upper]))continue;
          var outer=OuterPairs(pairs-1,lower);
          if(outer==null)continue;
          outer.Add(half[upper]);return outer;
        }
        impossible.Add((pairs,upper));return null;
      }
      // Search from the center out, keeping paired stations and accepting only two fitting sides.
      for(int inner=even?half.Length-1:count/2;inner<half.Length-(even?0:1);inner++)
      {
        if(!even&&!fits(half[inner],Mirror(half[inner])))continue;
        var left=OuterPairs(count/2,inner);
        if(left!=null)return left.Concat(left.Take(left.Count-(even?1:0)).Reverse().Select(Mirror)).ToArray();
      }
      return null;
    }

    private static bool PlanCrossCuts(Part part,PlanarPartSplitter.Proposal? initial,PlanarPartSplitter.Settings settings,double tolerance,bool automatic,
      out PlanarPartSplitter.Proposal proposal,out List<LocalCut>? cuts,out List<Panel> panels,CutGuides? guides=null)
    {
      if(TryFittedCrossCuts(part,settings,tolerance,out proposal,out cuts,out panels,guides))return true;
      if(guides!=null)return false;
      if(initial==null&&!PlanarPartSplitter.TryPropose(part.Outline,part.Plane,settings,out initial))return false;
      proposal=initial;
      if(initial.Seams.Count==0){panels=BuildPanels(part,initial,settings,tolerance);return panels.Count>0;}
      var frame=automatic?ProgressFrame(part,settings.Samples):initial.Frame;
      var bounds=part.Outline.GetBoundingBox(frame);
      var effective=settings;
      var seed=PlanarPartSplitter.AtPosition(frame,bounds.Min.Y,bounds.Max.Y,effective,null);
      if(seed==null)return false;
      for(int count=seed.Seams.Count+1;count<=settings.MaxParts;count++)
      {
        proposal=settings.Spacing==PlanarPartSplitter.SpacingMode.Even
          ?new(frame,bounds.Min.Y,bounds.Max.Y,Enumerable.Range(1,count-1).Select(index=>bounds.Min.Y+(bounds.Max.Y-bounds.Min.Y)*index/count).ToList(),0)
          :PlanarPartSplitter.AtPosition(frame,bounds.Min.Y,bounds.Max.Y,effective,null)!;
        if(proposal==null||proposal.Seams.Count==0)return false;
        var current=proposal;
        cuts=current.Seams.Select(position=>AlignCut(part,current,position,tolerance)).ToList();
        panels=BuildLocalPanels(part,proposal,cuts,settings,tolerance,out double span);
        if(panels.Count==0)return false;
        if(span<=settings.Width+tolerance)return true;
        foreach(var panel in panels)panel.Dispose();panels=[];
        effective=effective with{Width=Math.Max(2*settings.Allowance+tolerance,effective.Width*Math.Min(LocalWidthReduction,settings.Width/span))};
      }
      cuts=null;return false;
    }

    private static bool Coincident(Curve curve, Curve boundary, double tolerance) =>
      Enumerable.Range(0, ConfiguredBoundarySamples).All(index =>
      {
        var point = curve.PointAtNormalizedLength((double)index/(ConfiguredBoundarySamples-1));
        return boundary.ClosestPoint(point, out var parameter) && point.DistanceTo(boundary.PointAt(parameter)) <= tolerance*ConfiguredBoundaryToleranceFactor;
      });

    private static List<Panel> BuildPanels(Part part, PlanarPartSplitter.Proposal proposal, PlanarPartSplitter.Settings settings,
      double tolerance,bool includeDetails=true)
    {
      var panels = new List<Panel>();
      var splitLines = new Dictionary<int,Curve?>();
      try
      {
        var source=GetSourceDetails(part,tolerance);
        var finished=source.FinishedBoundary??part.Outline;
        var cutBounds=part.Outline.GetBoundingBox(proposal.Frame);
        var finishedBounds=ReferenceEquals(finished,part.Outline)?cutBounds:finished.GetBoundingBox(proposal.Frame);
        for (int index = 0; index <= proposal.Seams.Count; index++)
        {
          var (lower,upper) = PlanarPartSplitter.Band(proposal,index,settings.Allowance);
          var nominal = PlanarPartSplitter.Band(proposal,index,0);
          var previews = PlanarPartSplitter.ClipBand(finished, proposal.Frame, finishedBounds, nominal.Lower, nominal.Upper, tolerance);
          var cuts = PlanarPartSplitter.ClipBand(part.Outline, proposal.Frame, cutBounds, lower, upper, tolerance);
          try
          {
            foreach (var cut in cuts)
            {
              var bounds = cut.GetBoundingBox(proposal.Frame);
              var matching = previews.Where(curve => cut.Contains(curve.PointAtNormalizedLength(0.5),proposal.Frame,tolerance) is PointContainment.Inside or PointContainment.Coincident)
                .Select(curve => curve.DuplicateCurve()).ToList();
              if (matching.Count == 0) continue;
              if (!cut.IsClosed || bounds.Max.Y-bounds.Min.Y > settings.Width+tolerance) throw new InvalidOperationException("seam allowance exceeds material width");
              var panel = new Panel(cut.DuplicateCurve(), bounds, matching, index){Frame=proposal.Frame,NominalArea=matching.Sum(CurveArea)};
              panels.Add(panel);
              foreach(var seamIndex in new[] { index-1,index })
              {
                if(seamIndex<0 || seamIndex>=proposal.Seams.Count) continue;
                panel.Seams.Add(seamIndex);
                if(!splitLines.TryGetValue(seamIndex,out var sew))
                  splitLines.Add(seamIndex,sew=SplitLine(part,proposal,null,seamIndex,tolerance));
                if(sew!=null)AddSewLine(part,panel,sew,proposal.Frame.YAxis*(seamIndex<index?1:-1),settings.Allowance,tolerance);
              }
              if(includeDetails)AddCurveDetails(part,source,panel,tolerance);
            }
          }
          finally { foreach (var curve in cuts.Concat(previews)) curve.Dispose(); }
        }
        if (panels.Count == 0 || panels.Count > settings.MaxParts) throw new InvalidOperationException("no valid split panels");
        if(includeDetails)AssignNonCurveDetails(part,panels,tolerance);
        return panels;
      }
      catch (Exception ex)
      { foreach (var panel in panels) panel.Dispose(); Log.Write("vPartSplit","layout rejected: {0}",ex.Message); return []; }
      finally { foreach(var line in splitLines.Values)line?.Dispose(); }
    }

    private static bool IsNotch(Item item)=>string.Equals(item.Attributes.Name,NotchName,StringComparison.OrdinalIgnoreCase)||
      item.Attributes.GetUserString(NotchRoleKey)=="notch";

    private static bool IsSewBoundaryCandidate(Item item)=>string.Equals(item.LayerPath.Split("::").Last(),SewLayer,StringComparison.OrdinalIgnoreCase)||
      string.Equals(item.Attributes.Name,SewName,StringComparison.OrdinalIgnoreCase)||item.Attributes.GetUserString("vSeam.sourceRoot")!=null||
      item.Attributes.GetUserString("vShade.role") is "boundary" or "perpendicular" or "connection" or "scallop";

    private static Vector3d SeamInward(Part part,Panel panel,Point3d midpoint,Vector3d across,double tolerance)
    {
      var probe=midpoint+across*tolerance*ConfiguredBoundaryToleranceFactor;
      return panel.Preview.Any(outline=>outline.Contains(probe,part.Plane,tolerance)==PointContainment.Inside)?across:-across;
    }

    private static void AddSewLine(Part part,Panel panel,Curve line,Vector3d inward,double cutAllowance,double tolerance)
    {
      if(_trimFinishedLines)panel.FinishedTrimDividers.Add(new Line(line.PointAtStart,line.PointAtEnd));
      double inset=SewInset(cutAllowance);
      var shift=inward*inset;
      bool trimOtherDetails=_trimToSewLine==SeamTrim.All&&cutAllowance>tolerance;
      foreach(var piece in ClipSewLine(part,line,panel.Cut,tolerance,shift))
      {
        if(!_extendNewSewLinesToCut)
        {
          try
          {
            var finished=SplitBoundary(part,tolerance);
            foreach(var retained in PlanarPartSplitter.ClipCurve(piece,finished,part.Plane,tolerance))
            {
              if(retained.GetLength()>tolerance)panel.SewLines.Add(retained);
              else retained.Dispose();
            }
          }
          finally
          {
            if(trimOtherDetails)panel.DetailSewTrims.Add((piece,inward));
            else piece.Dispose();
          }
        }
        else
        {
          panel.SewLines.Add(piece);
          if(trimOtherDetails)panel.DetailSewTrims.Add((piece.DuplicateCurve(),inward));
        }
      }
      if(!_trimFinishedLines&&_trimToSewLine==SeamTrim.Seam&&inset>tolerance)panel.OffsetSewOrigins.Add(line.DuplicateCurve());
    }

    private static IEnumerable<Curve> ClipSewLine(Part part,Curve line,Curve cut,double tolerance,Vector3d shift=default)
    {
      var boundary=GetSourceDetails(part,tolerance).FinishedBoundary??part.Outline;
      var direction=line.PointAtEnd-line.PointAtStart;
      if(!direction.Unitize())yield break;
      var frame=new Plane(line.PointAtStart+shift,direction,Vector3d.CrossProduct(part.Plane.Normal,direction));
      var nominal=PlanarPartSplitter.ClipCurve(line,boundary,part.Plane,tolerance);
      try
      {
        if(nominal.Count==0)yield break;
        (double Start,double End) Span(Curve curve)
        {
          double a=(curve.PointAtStart-frame.Origin)*direction,b=(curve.PointAtEnd-frame.Origin)*direction;
          return (Math.Min(a,b),Math.Max(a,b));
        }
        var anchors=nominal.Select(Span).ToArray();
        var bounds=cut.GetBoundingBox(frame);
        double pad=Math.Max(InitialLayoutGap,bounds.Diagonal.Length);
        using var probe=new LineCurve(frame.PointAt(bounds.Min.X-pad,0),frame.PointAt(bounds.Max.X+pad,0));
        // A concave cut may cross the same line in an unrelated arm. Keep only spans reached by the nominal split.
        foreach(var piece in PlanarPartSplitter.ClipCurve(probe,cut,part.Plane,tolerance))
        {
          var span=Span(piece);
          if(anchors.Any(anchor=>Math.Min(span.End,anchor.End)-Math.Max(span.Start,anchor.Start)>tolerance))
            yield return piece;
          else piece.Dispose();
        }
      }
      finally{foreach(var piece in nominal)piece.Dispose();}
    }

    private static List<Curve> ReferenceSplitSegments(Part part,Curve line,bool finite,double tolerance,LocalCut? cut) =>
      finite ? [FiniteSplitPath(part.Outline,SplitBoundary(part,tolerance),line,part.Plane,tolerance,cut)] :
        ClipSewLine(part,line,part.Outline,tolerance).ToList();

    private static bool SharesSpan(Curve edge,Curve divider,double tolerance)
    {
      using var hits=Intersection.CurveCurve(edge,divider,tolerance,tolerance);
      return hits?.Any(hit=>hit.IsOverlap&&edge.GetLength(hit.OverlapA)>tolerance)==true;
    }

    private static bool IsOutsideDetailSewLine(Curve region,Panel panel,Plane plane,double tolerance)
    {
      var orientation=region.ClosedCurveOrientation(plane);
      if(orientation==CurveOrientation.Undefined)return false;
      double side=orientation==CurveOrientation.CounterClockwise?1:-1;
      // A divided region is in the allowance if its interior is on the outward side of a shared sew edge.
      foreach(var (line,inward) in panel.DetailSewTrims)
      {
        using var hits=Intersection.CurveCurve(region,line,tolerance,tolerance);
        if(hits?.Any(hit=>hit.IsOverlap&&region.GetLength(hit.OverlapA)>tolerance&&
          side*(Vector3d.CrossProduct(plane.Normal,region.TangentAt(hit.OverlapA.Mid))*inward)<0)==true)return true;
      }
      return false;
    }

    private static IEnumerable<Curve> TrimFinishedCurve(Curve curve,Panel panel,Plane plane,double tolerance)
    {
      var domain=curve.Domain;
      var stations=new SortedSet<double>{domain.T0,domain.T1};
      void AddStation(double parameter)
      {
        if(parameter>domain.T0&&parameter<domain.T1)stations.Add(parameter);
      }
      void IntersectAt(Curve boundary)
      {
        using var hits=Intersection.CurveCurve(curve,boundary,tolerance,tolerance);
        if(hits==null)return;
        foreach(var hit in hits)
          if(hit.IsPoint)AddStation(hit.ParameterA);
          else if(hit.IsOverlap){AddStation(hit.OverlapA.T0);AddStation(hit.OverlapA.T1);}
      }
      foreach(var region in panel.Preview)IntersectAt(region);
      // Intersect the split itself: clipping against an outline that also follows this curve can miss the crossing.
      foreach(var divider in panel.FinishedTrimDividers)
      {
        var extension=divider.UnitTangent*tolerance;
        using var line=new LineCurve(divider.From-extension,divider.To+extension);
        IntersectAt(line);
      }
      var parameters=stations.ToArray();
      double? start=null;
      Curve? Retain(double from,double to)
      {
        var fragment=from==domain.T0&&to==domain.T1?curve.DuplicateCurve():curve.Trim(from,to);
        if(fragment==null||fragment.GetLength()>tolerance)return fragment;
        fragment.Dispose();return null;
      }
      for(int index=1;index<parameters.Length;index++)
      {
        double from=parameters[index-1],to=parameters[index];
        var interval=new Interval(from,to);
        if(panel.Preview.Any(region=>region.Contains(curve.PointAt(interval.Mid),plane,tolerance) is PointContainment.Inside or PointContainment.Coincident))
        {start??=from;continue;}
        if(start is double first&&Retain(first,from) is {} piece)yield return piece;
        start=null;
      }
      if(start is double last&&Retain(last,domain.T1) is {} tail)yield return tail;
    }

    private static void AddCurveDetails(Part part,SourceDetails source,Panel panel,double tolerance)
    {
      var cutBounds=panel.Cut.GetBoundingBox(part.Plane);
      Curve[] untrimmed=[panel.Cut];
      List<Curve>? trimmed=null;
      try
      {
        foreach(var detail in source.Items)
        {
          if(!BoundsOverlap(detail.Bounds,cutBounds,tolerance))continue;
          var curve=(Curve)detail.Item.Geometry;
          if(_trimFinishedLines&&(detail.FinishedEdge||!IsNotch(detail.Item)&&detail.Item.Attributes.GetUserString("vSeam.sourceRoot")!=null))
          {
            foreach(var piece in TrimFinishedCurve(curve,panel,part.Plane,tolerance))
              if(detail.CutEdge&&Coincident(piece,part.Outline,tolerance))piece.Dispose();
              else panel.Details.Add(detail.Item with{Geometry=piece});
            continue;
          }
          IEnumerable<Curve> boundaries=untrimmed;
          if(_trimToSewLine==SeamTrim.All&&panel.DetailSewTrims.Count>0&&!IsNotch(detail.Item))
          {
            if(trimmed==null)
            {
              trimmed=PartitionBoundary(panel.Cut,panel.DetailSewTrims.Select(trim=>trim.Line).ToArray(),part.Plane,tolerance);
              for(int index=trimmed.Count-1;index>=0;index--)
                if(IsOutsideDetailSewLine(trimmed[index],panel,part.Plane,tolerance))
                {trimmed[index].Dispose();trimmed.RemoveAt(index);}
            }
            boundaries=trimmed;
          }
          else if(_trimToSewLine==SeamTrim.Seam&&detail.FinishedEdge)
          {
            if(panel.OffsetSewOrigins.Count>0&&trimmed==null)
            {
              trimmed=[];
              // Cut the nominal regions at the actual sew lines, then discard the strips touching the old split.
              foreach(var outline in panel.Preview)
                trimmed.AddRange(PartitionBoundary(outline,panel.SewLines,part.Plane,tolerance));
              for(int index=trimmed.Count-1;index>=0;index--)
                if(panel.OffsetSewOrigins.Any(origin=>SharesSpan(trimmed[index],origin,tolerance)))
                { trimmed[index].Dispose();trimmed.RemoveAt(index); }
            }
            boundaries=trimmed??panel.Preview;
          }
          foreach(var boundary in boundaries)
            foreach(var piece in PlanarPartSplitter.ClipCurve(curve,boundary,part.Plane,tolerance))
              if(detail.CutEdge&&Coincident(piece,part.Outline,tolerance))piece.Dispose();
              else panel.Details.Add(detail.Item with{Geometry=piece});
        }
      }
      finally{if(trimmed!=null)foreach(var boundary in trimmed)boundary.Dispose();}
    }

    private static void AssignNonCurveDetails(Part part,IReadOnlyList<Panel> panels,double tolerance)
    {
      var assigned=panels.SelectMany(panel=>panel.Details).Where(item=>item.Geometry is not Curve).Select(item=>item.Id).ToHashSet();
      foreach(var item in part.Items.Where(item=>item.Geometry is not Curve&&!assigned.Contains(item.Id)))
      {
        var point=part.Plane.ClosestPoint(RepresentativePoint(item.Geometry));
        if(!point.IsValid)throw new InvalidOperationException("a part label or point has no valid location");
        // Grouped labels may sit outside the outline; keep them with the nearest nominal piece.
        var owner=panels.FirstOrDefault(panel=>panel.Preview.Any(outline=>outline.Contains(point,part.Plane,tolerance) is PointContainment.Inside or PointContainment.Coincident))
          ??panels.OrderBy(panel=>panel.Preview.Min(outline=>outline.ClosestPoint(point,out var parameter)?point.DistanceToSquared(outline.PointAt(parameter)):double.PositiveInfinity)).First();
        owner.Details.Add(item with {Geometry=item.Geometry.Duplicate()});
        assigned.Add(item.Id);
      }
    }

    private static Point3d RepresentativePoint(GeometryBase geometry) => geometry switch
    {
      Rhino.Geometry.Point point => point.Location,
      TextDot dot => dot.Point,
      AnnotationBase annotation => annotation.Plane.Origin,
      _ => geometry.GetBoundingBox(true).Center
    };

    private static bool BetterHit(CutHit hit,CutHit? current)=>current==null||
      hit.Endpoint>=0&&current.Endpoint<0||(hit.Endpoint>=0)==(current.Endpoint>=0)&&hit.Distance<current.Distance;

    private static CutHit? HitCut(Point2d cursor,Point2d a,Point2d b,int index)
    {
      double start=cursor.DistanceTo(a),end=cursor.DistanceTo(b);
      double endpoint=Math.Min(start,end);
      if(endpoint<=ConfiguredEndpointPickRadius)return new(index,start<=end?0:1,endpoint);
      double dx=b.X-a.X,dy=b.Y-a.Y,length=dx*dx+dy*dy;
      if(length<=0)return null;
      double fraction=Math.Clamp(((cursor.X-a.X)*dx+(cursor.Y-a.Y)*dy)/length,0,1);
      double distance=cursor.DistanceTo(new Point2d(a.X+fraction*dx,a.Y+fraction*dy));
      return distance<=ConfiguredPickRadius?new(index,-1,distance):null;
    }

    private static CutHit? FindCutHit(RhinoViewport viewport, int x, int y, IReadOnlyList<CutPreview> cuts)
    {
      CutHit? nearest=null;
      for (int index=0; index<cuts.Count; index++)
      {
        var cut=cuts[index].Line;
        var a=viewport.WorldToClient(cut.PointAtStart); var b=viewport.WorldToClient(cut.PointAtEnd);
        var hit=HitCut(new Point2d(x,y),a,b,index);
        if(hit!=null&&BetterHit(hit,nearest))nearest=hit;
      }
      return nearest;
    }

    private static bool PreferReverse(Plane frame,Plane targetPlane) =>
      frame.XAxis*targetPlane.XAxis+frame.YAxis*targetPlane.YAxis<0;

    private static double OriginalBandSpread(int band,double seam,double distance) => band*(2*seam+distance);

    private static Vector3d[] OriginalSpreads(State state)
    {
      double allowance=CutAllowance(_seam,_seamType);
      if(state.Spacing is {} cached&&ReferenceEquals(cached.Panels,state.Panels)&&cached.Seam==allowance&&cached.Distance==_distance)
        return cached.Offsets;
      var offsets=state.Panels.Select(panel=>state.Cuts==null?state.Proposal.Frame.YAxis*OriginalBandSpread(panel.BandIndex,allowance,_distance)
        :state.Cuts.Take(panel.BandIndex).Aggregate(Vector3d.Zero,(sum,cut)=>sum+cut.Frame.YAxis*(2*allowance+_distance))).ToArray();
      if(!state.Panels.Any(panel=>panel.Finite))return offsets;
      double tolerance=Math.Max(GetSourceDetails(state.Part,RhinoMath.SqrtEpsilon).Tolerance,RhinoMath.ZeroTolerance);
      var placed=new List<Curve>();
      try
      {
        // A finite corner cut can leave material past its endpoint, outside the usual numbered bands.
        for(int index=0;index<state.Panels.Count;index++)
        {
          var panel=state.Panels[index];
          using var original=panel.Cut.DuplicateCurve();original.Translate(offsets[index]);
          bool Clear(double distance,Vector3d axis)
          {
            using var moved=original.DuplicateCurve();moved.Translate(axis*distance);
            foreach(var other in placed)
            {
              var overlap=Curve.CreateBooleanIntersection(moved,other,tolerance)??[];
              try{if(overlap.Any(curve=>CurveArea(curve)>tolerance*tolerance))return false;}
              finally{foreach(var curve in overlap)curve.Dispose();}
              if(!moved.ClosestPoints(other,out var a,out var b)||a.DistanceTo(b)<_distance-tolerance)return false;
            }
            return true;
          }
          if(placed.Count>0&&!Clear(0,Vector3d.Zero))
          {
            int neighbor=Enumerable.Range(0,index).OrderByDescending(other=>panel.Seams.Intersect(state.Panels[other].Seams).Count())
              .ThenBy(other=>panel.Cut.GetBoundingBox(true).Center.DistanceToSquared(state.Panels[other].Cut.GetBoundingBox(true).Center)).First();
            var axis=panel.Frame.YAxis;
            var away=panel.Cut.GetBoundingBox(true).Center-state.Panels[neighbor].Cut.GetBoundingBox(true).Center;
            if(away*axis<0)axis=-axis;
            var frame=new Plane(state.Part.Plane.Origin,Vector3d.CrossProduct(axis,state.Part.Plane.Normal),axis);
            double high=Math.Max(0,placed.Max(curve=>curve.GetBoundingBox(frame).Max.Y)-original.GetBoundingBox(frame).Min.Y+_distance+tolerance);
            if(!Clear(high,axis))throw new InvalidOperationException("could not separate the finite split copies");
            double low=0;
            for(int pass=0;pass<Math.Clamp(ConfiguredOriginalSpacingPasses,1,64)&&high-low>tolerance;pass++)
            {
              double middle=low+(high-low)/2;
              if(Clear(middle,axis))high=middle;else low=middle;
            }
            var shift=axis*high;offsets[index]+=shift;original.Translate(shift);
          }
          placed.Add(original.DuplicateCurve());
        }
        state.Spacing=new(state.Panels,allowance,_distance,offsets);return offsets;
      }
      finally{foreach(var curve in placed)curve.Dispose();}
    }

    internal static int[] BandOrder(int count,SplitDirection direction)
    {
      var bands=Enumerable.Range(0,count);
      double middle=(count-1)/2.0;
      return direction switch {
        SplitDirection.End=>bands.Reverse().ToArray(),
        SplitDirection.Inward=>bands.OrderByDescending(index=>Math.Abs(index-middle)).ThenBy(index=>index).ToArray(),
        SplitDirection.Outward=>bands.OrderBy(index=>Math.Abs(index-middle)).ThenBy(index=>index).ToArray(),
        _=>bands.ToArray() };
    }

    private static int[] PanelOrder(IReadOnlyList<Panel> panels,PlanarPartSplitter.Proposal proposal,SplitDirection direction)
    {
      var ranks=BandOrder(proposal.Seams.Count+1,direction).Select((band,rank)=>(band,rank)).ToDictionary(item=>item.band,item=>item.rank);
      return Enumerable.Range(0,panels.Count).OrderBy(index=>ranks[panels[index].BandIndex]).ThenBy(index=>panels[index].Bounds.Min.X).ToArray();
    }

    private static Transform Placement(Plane frame, Plane targetPlane, Point3d anchor, BoundingBox bounds, double x)
    {
      bool widthX=MaterialWidthIsX(bounds,_width,RhinoMath.SqrtEpsilon);
      var axisX=widthX?targetPlane.YAxis:targetPlane.XAxis;
      var axisY=widthX?-targetPlane.XAxis:targetPlane.YAxis;
      if(frame.XAxis*axisX+frame.YAxis*axisY<0) { axisX=-axisX; axisY=-axisY; }
      var target=new Plane(anchor,axisX,axisY);
      var projected=BoundingBox.Empty;
      foreach(var corner in bounds.GetCorners())
      {
        var point=axisX*corner.X+axisY*corner.Y;
        projected.Union(new Point3d(point*targetPlane.XAxis,point*targetPlane.YAxis,corner.Z));
      }
      return Transform.Translation(targetPlane.XAxis*(x-projected.Min.X)-targetPlane.YAxis*projected.Min.Y)*Transform.PlaneToPlane(frame,target);
    }

    private static double VerticalWidth(BoundingBox bounds)=>Math.Min(bounds.Max.X-bounds.Min.X,bounds.Max.Y-bounds.Min.Y);
    private static bool MaterialWidthIsX(BoundingBox bounds,double width,double tolerance)
    {
      double x=bounds.Max.X-bounds.Min.X,y=bounds.Max.Y-bounds.Min.Y;
      bool xFits=x<=width+tolerance,yFits=y<=width+tolerance;
      return xFits&&yFits?x>=y:xFits!=yFits?xFits:x<=y;
    }
    private static double MaterialLength(BoundingBox bounds,double width,double tolerance)=>MaterialWidthIsX(bounds,width,tolerance)?
      bounds.Max.Y-bounds.Min.Y:bounds.Max.X-bounds.Min.X;

    private static PlanarFit.Fit CompactLayout(Panel panel,bool refine)
    {
      if(panel.EditingFitLimit==_width&&panel.EditingFit is {} accepted)return accepted;
      if(panel.CompactWidth!=_width)
      { panel.CompactFit=null;panel.CompactRefined=false;panel.CompactWidth=_width; }
      if(panel.CompactFit==null)
      {
        var frame=panel.CompactSeed.IsValid?panel.CompactSeed:panel.Frame;
        if(!PlanarFit.TryBounds(panel.Cut,frame,out var bounds)||VerticalWidth(bounds)>_width+RhinoMath.SqrtEpsilon)
        {
          frame=panel.Frame;
          if(!PlanarFit.TryBounds(panel.Cut,frame,out bounds))throw new InvalidOperationException("could not measure the split part for layout");
        }
        panel.CompactFit=new(frame,bounds,0);
      }
      if(refine&&!panel.CompactRefined)
      {
        var fit=PlanarFit.FitCurve(panel.Cut,panel.Frame,_width,RhinoMath.SqrtEpsilon);
        if(fit!=null&&(VerticalWidth(panel.CompactFit.Bounds)>_width+RhinoMath.SqrtEpsilon||fit.Area<=panel.CompactFit.Area))panel.CompactFit=fit;
        panel.CompactRefined=true;
      }
      return panel.CompactFit;
    }

    private static Transform[] PartPlacements(State state,Plane cplane,Point3d anchor)
    {
      var transforms=new Transform[state.Panels.Count];
      if(_layout==OriginalLayoutIndex)
      {
        var sourceBounds=state.Part.Outline.GetBoundingBox(state.Part.Plane);
        var sourceBase=state.Part.Plane.PointAt(sourceBounds.Min.X,sourceBounds.Min.Y);
        var spreads=OriginalSpreads(state);
        for(int index=0;index<state.Panels.Count;index++)
        {
          transforms[index]=Transform.Translation(anchor-sourceBase+spreads[index]);
        }
        return transforms;
      }
      var order=PanelOrder(state.Panels,state.Proposal,state.Direction);
      double x=0;
      foreach(var index in order)
      {
        var panel=state.Panels[index];
        var fit=CompactLayout(panel,!state.Dragging);
        transforms[index]=Placement(fit.Plane,cplane,anchor,fit.Bounds,x);
        x+=MaterialLength(fit.Bounds,_width,RhinoMath.SqrtEpsilon)+_distance;
      }
      return transforms;
    }

    private static Transform[][] BatchPlacements(IReadOnlyList<State> states,Plane cplane,Point3d anchor)
    {
      var result=new Transform[states.Count][];
      double y=0;
      for(int source=0;source<states.Count;source++)
      {
        var state=states[source];
        var placements=PartPlacements(state,cplane,anchor);
        var box=BoundingBox.Empty;
        for(int index=0;index<state.Panels.Count;index++)
        {
          var panel=state.Panels[index];
          var fit=_layout==OriginalLayoutIndex?null:CompactLayout(panel,!state.Dragging);
          foreach(var corner in (fit?.Bounds??panel.Bounds).GetCorners())
          {
            var world=placements[index]*(fit?.Plane??panel.Frame).PointAt(corner.X,corner.Y,corner.Z)-anchor;
            box.Union(new Point3d(world*cplane.XAxis,world*cplane.YAxis,world*cplane.Normal));
          }
        }
        var shift=Transform.Translation(-cplane.XAxis*box.Min.X+cplane.YAxis*(y-box.Min.Y));
        result[source]=placements.Select(transform=>shift*transform).ToArray();
        y+=box.Max.Y-box.Min.Y+_distance;
      }
      return result;
    }

    private static void ClearLabels(State state)
    {
      foreach(var panel in state.Panels)
      { foreach(var label in panel.Labels) label.Text.Dispose(); panel.Labels.Clear();foreach(var marker in panel.Markers)marker.Dispose();panel.Markers.Clear(); }
    }

    private static double[] SeamNotchPositions(double length,double start,double end,double unitsPerInch,double tolerance)
    {
      double lower=Math.Clamp(start,0,length),upper=Math.Clamp(length-end,0,length),available=upper-lower;
      if(available<=tolerance)return [length*.5];
      int intervals=1;
      if(available>ConfiguredMiddleNotchThresholdInches*unitsPerInch+tolerance)
      {
        double minimum=Math.Max(tolerance,ConfiguredMinimumNotchSpacingInches*unitsPerInch);
        double maximum=Math.Max(minimum,ConfiguredMaximumNotchSpacingInches*unitsPerInch);
        intervals=Math.Max(2,(int)Math.Ceiling((available-tolerance)/maximum));
        intervals=Math.Min(intervals,Math.Max(1,(int)Math.Floor((available+tolerance)/minimum)));
      }
      return Enumerable.Range(0,intervals+1).Select(index=>lower+available*index/intervals).ToArray();
    }

    private static Point3d OverlapNotchAnchor(Panel panel,Point3d station,Vector3d outward,double allowance,double tolerance)
    {
      var expected=station+outward*allowance;
      if(!panel.Cut.ClosestPoint(expected,out var parameter))
        throw new InvalidOperationException("an overlap notch could not reach its cut edge.");
      var closest=panel.Cut.PointAt(parameter);
      if(closest.DistanceTo(expected)<=tolerance)return closest;
      // A corner-ending split may meet the original perimeter before reaching its parallel cut edge.
      double reach=panel.Bounds.Diagonal.Length+allowance;
      using var cross=new LineCurve(station-outward*reach,station+outward*reach);
      using var hits=Intersection.CurveCurve(cross,panel.Cut,tolerance,tolerance);
      return hits?.Where(hit=>hit.IsPoint).Select(hit=>hit.PointB).DefaultIfEmpty(closest)
        .MinBy(point=>point.DistanceToSquared(expected))??closest;
    }

    private static string EnsureLabels(RhinoDoc doc,IReadOnlyList<State> states,MatchingLabels.Style style,double tolerance)
    {
      string next=style.Value;
      var notchStyle=MatchingNotches.Read(doc) with{Type=SeamNotchType};
      double unitsPerInch=RhinoMath.UnitScale(UnitSystem.Inches,doc.ModelUnitSystem);
      int notchLayer=LayerSelector.IsCurrentLayerValue(notchStyle.Layer,MatchingNotches.CurrentLayer)?doc.Layers.CurrentLayerIndex:doc.Layers.FindByFullPath(notchStyle.Layer,-1);
      var notchColor=notchLayer>=0?doc.Layers[notchLayer].Color:DefaultSewColor;
      foreach(var state in states)
      {
        if(state.LabelPanels==state.Panels&&state.LabelStyle==(_label?style:null)&&state.LabelStart==next&&state.MarkerStyle==notchStyle&&state.MarkerNotches==_notches)
        { next=state.NextLabel; continue; }
        ClearLabels(state);
        state.MarkerStyle=notchStyle;state.MarkerNotches=_notches;
        state.LabelPanels=state.Panels;state.LabelStyle=_label?style:null;state.LabelStart=next;state.LabelError=null;
        string start=next;
        try
        {
          if((_label||_notches)&&state.Proposal.Seams.Count>0)
          {
            if(_label&&string.IsNullOrWhiteSpace(style.Value))
              throw new InvalidOperationException("enter a label value in vNotches, or use Label=No.");
            if(_label&&(!double.IsFinite(style.Height)||style.Height<=tolerance))
              throw new InvalidOperationException("set a positive label size in vNotches, or use Label=No.");
            if(_notches&&notchStyle.Length<=tolerance)throw new InvalidOperationException("set a positive notch length in vNotches, or use Notches=No.");
            for(int seam=0;seam<state.Proposal.Seams.Count;seam++)
            {
              using var line=SplitLine(state.Part,state.Proposal,state.Cuts,seam,tolerance);
              if(line==null) throw new InvalidOperationException("a seam has no matching label location.");
              var pieces=PlanarPartSplitter.ClipCurve(line,SplitBoundary(state.Part,tolerance),state.Part.Plane,tolerance);
              try
              {
                var frame=state.Cuts is {Count:>0}?state.Cuts[seam].Frame:state.Proposal.Frame;
                int segment=0;
                foreach(var piece in pieces.OrderBy(curve=>(curve.PointAtNormalizedLength(0.5)-frame.Origin)*frame.XAxis))
                {
                  if(piece.GetLength()<=tolerance) continue;
                  if(piece.TangentAtStart*frame.XAxis<0)piece.Reverse();
                  var midpoint=piece.PointAtNormalizedLength(0.5);
                  var mates=state.Panels.Where(panel=>panel.Seams.Contains(seam)&&
                    panel.Preview.Any(outline=>outline.Contains(midpoint,state.Part.Plane,tolerance) is PointContainment.Inside or PointContainment.Coincident)).ToArray();
                  if(mates.Length!=2)
                    throw new InvalidOperationException($"cannot identify both mating edges of seam {seam+1} for labeling.");
                  var positions=_notches?SeamNotchPositions(piece.GetLength(),notchStyle.StartEnabled?notchStyle.Start:0,
                    notchStyle.EndEnabled?notchStyle.End:0,unitsPerInch,tolerance):new[]{piece.GetLength()*.5};
                  foreach(double position in positions)
                  {
                    bool labelHere=_label&&(!_notches||segment==0);
                    var point=MatchingNotches.PointAtLength(piece,position);
                    var match=Guid.NewGuid();
                    foreach(var panel in mates)
                    {
                      var inward=SeamInward(state.Part,panel,midpoint,frame.YAxis,tolerance);
                      bool allowance=_seam>tolerance;
                      var offsetDirection=allowance?-inward:inward;
                      bool overlap=_seamType==SeamType.Overlap;
                      double labelAllowance=overlap?CutAllowance(_seam,_seamType):allowance?_seam:0;
                      var cutAnchor=overlap?OverlapNotchAnchor(panel,point,-inward,labelAllowance,tolerance):(Point3d?)null;
                      var geometry=_notches?MatchingNotches.StraightGeometry(cutAnchor??point,frame.XAxis,
                        overlap?inward:offsetDirection,notchStyle.Length,overlap?0:labelAllowance,notchStyle.Type,notchStyle.Width):[];
                      var marker=new SeamMarker(seam,segment,labelHere?next:string.Empty,match,piece.DuplicateCurve(),position,offsetDirection,geometry,notchStyle,notchColor)
                        {CutAnchor=cutAnchor};
                      panel.Markers.Add(marker);
                      if(!labelHere)continue;
                      var (plane,_,_)=MatchingLabels.Layout(doc,piece,position,offsetDirection,frame.XAxis,labelAllowance,
                        _notches?geometry:null,next,style.Height,notchStyle.LabelOffset,notchStyle.LabelOffsetY,notchStyle.TowardStart?"Left":"Right",style.Prefix);
                      if(allowance)plane.Origin+=offsetDirection*labelAllowance*(ConfiguredAllowanceLabelPositionFactor-AllowanceLabelPositionFactor);
                      else plane=MatchingLabels.FacingPlane(doc,plane.Origin+inward*style.Height*ConfiguredLabelInsetHeightFactor,
                        frame.XAxis,offsetDirection,point);
                      if(!plane.IsValid) throw new InvalidOperationException("a seam label has no valid facing direction.");
                      var text=MatchingLabels.CreateText(plane,next,style.Height);
                      text.PlainText=MatchingLabels.FormatNotchLabel(next,style.Prefix,plane,point);
                      text.DrawForward=false;
                      panel.Labels.Add(new SeamLabel(seam,segment,next,text){Marker=marker});
                    }
                    if(labelHere)next=MatchingLabels.Next(next,style.AutoAdvance);
                    segment++;
                  }
                }
              }
              finally { foreach(var piece in pieces) piece.Dispose(); }
            }
          }
        }
        catch(Exception ex)
        { ClearLabels(state);next=start;state.LabelError=ex.Message;Log.Write(Section,"label preview rejected: {0}",ex.Message); }
        state.NextLabel=next;
      }
      return next;
    }

    private static void DrawBatch(DisplayPipeline display,RhinoDoc doc,IReadOnlyList<State> states,Plane cplane,Point3d anchor,double tolerance,MatchingLabels.Style labelStyle)
    {
      EnsureLabels(doc,states,labelStyle,tolerance);
      var transforms=BatchPlacements(states,cplane,anchor);
      int plot=doc.Layers.FindByFullPath(SewLayer,-1);
      var plotColor=plot>=0?doc.Layers[plot].Color:DefaultSewColor;
      int reference=doc.Layers.FindByFullPath(ReferenceLayer,-1);
      var referenceColor=reference>=0?doc.Layers[reference].Color:CutPreviewColor;
      for(int index=0;index<states.Count;index++)
        Draw(display,states[index].Part,states[index].Panels,transforms[index],plotColor,referenceColor,CachedCutPreviews(states[index],tolerance));
    }

    private static void Draw(DisplayPipeline display, Part part,IReadOnlyList<Panel> panels,
      IReadOnlyList<Transform> transforms,Color plotColor,Color referenceColor,IReadOnlyList<CutPreview> cuts)
    {
      foreach(var cut in cuts)
      {
        foreach(var segment in cut.Segments)PreviewDisplay.DrawCurve(display,segment,CutPreviewColor);
        display.DrawPoint(cut.Line.PointAtStart,PointStyle.RoundSimple,ConfiguredEndpointHandleSize,CutPreviewColor);
        display.DrawPoint(cut.Line.PointAtEnd,PointStyle.RoundSimple,ConfiguredEndpointHandleSize,CutPreviewColor);
      }
      foreach(var label in panels.SelectMany(panel=>panel.Labels))
        display.DrawAnnotation(label.Text,Color.FromArgb(ConfiguredPreviewAlpha,referenceColor));
      foreach(var marker in panels.SelectMany(panel=>panel.Markers))
        foreach(var geometry in marker.Geometry)PreviewDisplay.DrawCurve(display,geometry,Color.FromArgb(ConfiguredPreviewAlpha,referenceColor));
      for(int index=0;index<panels.Count;index++)
      {
        var panel=panels[index];
        display.PushModelTransform(transforms[index]);
        try
        {
          var color=Color.FromArgb(ConfiguredPreviewAlpha,part.Items.First(item=>item.Attributes.LayerIndex==part.Attributes.LayerIndex).Color);
          PreviewDisplay.DrawCurve(display,panel.Cut,color);
          foreach(var sew in panel.SewLines) PreviewDisplay.DrawCurve(display,sew,Color.FromArgb(ConfiguredPreviewAlpha,plotColor));
          foreach(var label in panel.Labels) display.DrawAnnotation(label.Text,Color.FromArgb(ConfiguredPreviewAlpha,plotColor));
          foreach(var marker in panel.Markers)
            foreach(var geometry in marker.Geometry)PreviewDisplay.DrawCurve(display,geometry,Color.FromArgb(ConfiguredPreviewAlpha,marker.Color));
          foreach(var item in panel.Details)
          {
            var faded=Color.FromArgb(ConfiguredPreviewAlpha,item.Color);
            switch(item.Geometry)
            {
              case Curve curve: PreviewDisplay.DrawCurve(display,curve,faded); break;
              case AnnotationBase text: display.DrawAnnotation(text,faded); break;
              case Rhino.Geometry.Point point: display.DrawPoint(point.Location,PointStyle.RoundSimple,ConfiguredPreviewPointSize,faded); break;
              case TextDot dot: display.DrawDot(dot.Point,dot.Text,faded,Color.White); break;
            }
          }
        }
        finally { display.PopModelTransform(); }
      }
    }

    private static void AddMatchingMarkers(RhinoDoc doc,IEnumerable<SeamMarker> markers,IReadOnlyList<SeamLabel> labels,
      IReadOnlyList<(Curve Curve,Guid Id)> sources,Transform transform,Vector3d normal,int notchLayer,int labelLayer,
      string labelName,string session,double tolerance,MatchingLabels.Style? style,Func<GeometryBase,ObjectAttributes,string?,Guid> emit,
      (Curve Curve,Guid Id)? cutSource=null)
    {
      foreach(var marker in markers)
      {
        bool bindCut=marker.CutAnchor!=null&&cutSource.HasValue;
        var point=bindCut?marker.CutAnchor!.Value:MatchingNotches.PointAtLength(marker.Source,marker.Length);
        IEnumerable<(Curve Curve,Guid Id)> candidates=bindCut?[cutSource!.Value]:sources;
        var source=candidates.Select(item=>
        {
          bool found=item.Curve.ClosestPoint(point,out double parameter);
          return (item.Curve,item.Id,Parameter:parameter,Distance:found?point.DistanceTo(item.Curve.PointAt(parameter)):double.MaxValue);
        }).OrderBy(item=>item.Distance).FirstOrDefault();
        if(source.Curve==null||source.Distance>tolerance*ConfiguredBoundaryToleranceFactor)
          throw new InvalidOperationException("a matching notch has no committed source curve.");
        var label=labels.FirstOrDefault(item=>ReferenceEquals(item.Marker,marker));
        var tangent=source.Curve.TangentAt(source.Parameter);
        var direction=bindCut?-marker.Direction:marker.Direction;
        if(bindCut&&_seam<=tolerance)direction=marker.Direction;
        string side=Vector3d.CrossProduct(normal,tangent)*direction>=0?"Left":"Right";
        double length=source.Parameter<=source.Curve.Domain.T0?0:source.Parameter>=source.Curve.Domain.T1?source.Curve.GetLength():
          source.Curve.GetLength(new Interval(source.Curve.Domain.T0,source.Parameter));
        using var transformed=source.Curve.DuplicateCurve();transformed.Transform(transform);tangent.Transform(transform);
        double offset=bindCut?0:marker.CutAnchor!=null?CutAllowance(_seam,_seamType):_seam;
        using var attributes=MatchingNotches.Attributes(transformed,source.Id,marker.Seam,"length",length,marker.Style.Length,offset,
          marker.Style.Type,marker.Style.Width,side,label!=null,marker.Value,style?.Height??0,marker.Style.LabelOffset,marker.Style.LabelOffsetY,
          marker.Style.TowardStart?"Left":"Right",doc.Layers[notchLayer].FullPath,doc.Layers[labelLayer].FullPath,tangent,notchLayer);
        MatchingNotches.BindReference(doc,attributes,transformed,length);
        attributes.SetUserString(MatchingNotches.Prefix+"label_prefix",style?.Prefix??string.Empty);
        attributes.SetUserString(MatchingNotches.Prefix+"both_sides","0");
        attributes.SetUserString(MetadataPrefix+"session",session);
        attributes.SetUserString(MetadataPrefix+"labelValue",marker.Value);
        attributes.SetUserString(MetadataPrefix+"labelPair",$"{session}:{marker.Seam}:{marker.Segment}");
        Guid Add(GeometryBase geometry,string role,string name,Guid notchId,int layer)
        {
          using var current=attributes.Duplicate();current.LayerIndex=layer;
          MatchingNotches.SetMember(current,Guid.NewGuid(),marker.Match,role,notchId);
          var id=emit(geometry,current,name);
          if(id!=current.ObjectId)
          {
            using var actual=doc.Objects.FindId(id)!.Attributes.Duplicate();MatchingNotches.SetMember(actual,id,marker.Match,role,notchId);
            if(!doc.Objects.ModifyAttributes(id,actual,true))throw new InvalidOperationException("could not bind matching notch metadata.");
          }
          return id;
        }
        string components=marker.Geometry.Count>1?Guid.NewGuid().ToString("N"):string.Empty;
        Guid primary=Guid.Empty;
        for(int index=0;index<marker.Geometry.Count;index++)
        {
          if(components.Length>0)
          {
            attributes.SetUserString(MatchingNotches.Prefix+"component_set",components);
            attributes.SetUserString(MatchingNotches.Prefix+"component_index",index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            attributes.SetUserString(MatchingNotches.Prefix+"component_count",marker.Geometry.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
          }
          var id=Add(marker.Geometry[index],"notch",NotchName,Guid.Empty,notchLayer);if(index==0)primary=id;
        }
        attributes.SetUserString(MatchingNotches.Prefix+"component_set",null);attributes.SetUserString(MatchingNotches.Prefix+"component_index",null);attributes.SetUserString(MatchingNotches.Prefix+"component_count",null);
        if(label!=null)Add(label.Text,"label",labelName,primary,labelLayer);
      }
    }

    private static void UndoPartSettings(object? sender,CustomUndoEventArgs e)
    {
      if(e.Tag is not Dictionary<string,string> settings||e.Document is not {} doc)return;
      doc.AddCustomUndoEvent("vPartSplit part settings",UndoPartSettings,settings);
      foreach(var (key,value) in settings)
        if(doc.RedoActive)doc.Strings.SetString(PartGroupData.NestSection,key,value);
        else doc.Strings.Delete(PartGroupData.NestSection,key);
    }

    private static bool Commit(RhinoDoc doc, Part part, PlanarPartSplitter.Proposal proposal,
      IReadOnlyList<Panel> panels, Plane cplane, Point3d anchor, double tolerance,
      out Output? output,IReadOnlyList<Transform> transforms,IReadOnlyList<int>? order=null,SplitDirection direction=DefaultDirection,IReadOnlyList<LocalCut>? localCuts=null,MatchingLabels.Style? labelStyle=null)
    {
      output=null;
      var added=new List<Guid>(); var groups=new List<int>(); var session=Guid.NewGuid().ToString("N");
      var nestSettings=new Dictionary<string,string>();
      var referenceSources=new List<(Curve Curve,Guid Id)>();
      try
      {
        var plot=doc.Layers.FindByFullPath(SewLayer,-1);
        if(plot<0) plot=UzipCommon.EnsureLayer(doc,SewLayer,DefaultSewColor);
        var sourceDetails=GetSourceDetails(part,tolerance);
        var originalItems=part.Items.ToDictionary(item=>item.Id);
        var perimeterSew=vSeam.SplitPerimeterAllowanceSources(doc,part.Outline,originalItems.Keys);
        var inheritedSew=sourceDetails.Items.Where(detail=>!IsNotch(detail.Item)&&
          (detail.FinishedEdge||perimeterSew.Contains(detail.Item.Id))).Select(detail=>detail.Item.Id).ToHashSet();
        using var seamProfile=vSeam.ReadSplitAllowanceProfile(doc,sourceDetails.FinishedBoundary??part.Outline,inheritedSew);
        order??=PanelOrder(panels,proposal,direction);
        for(int number=0; number<order.Count; number++)
        {
          int index=order[number];
          var panel=panels[index]; var transform=transforms[index];
          var group=doc.Groups.Add(GroupPrefix+session+"_"+(number+1));
          if(group<0) throw new InvalidOperationException("could not create a part group");
          groups.Add(group);
          Guid Add(GeometryBase geometry,ObjectAttributes source,string? name)
          {
            using var copy=geometry.Duplicate(); copy.Transform(transform);
            using var attributes=source.Duplicate(); attributes.RemoveFromAllGroups(); attributes.AddToGroup(group);
            NestWorkflow.ClearPlacedPartIdentity(attributes);
            vSeam.ClearSplitAllowanceLink(attributes);
            if(name!=null) attributes.Name=name;
            attributes.SetUserString(MetadataPrefix+"session",session);
            attributes.SetUserString(MetadataPrefix+"source",part.Attributes.ObjectId.ToString());
            attributes.SetUserString(MetadataPrefix+"part",(number+1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            attributes.SetUserString(MetadataPrefix+"direction",direction.ToString());
            attributes.SetUserString(MetadataPrefix+"width",_width.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
            attributes.SetUserString(MetadataPrefix+"seam",_seam.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
            attributes.SetUserString(MetadataPrefix+"seamType",_seamType.ToString());
            attributes.SetUserString(MetadataPrefix+"layout",LayoutNames[_layout]);
            attributes.SetUserString(MetadataPrefix+"distance",_distance.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
            var id=doc.Objects.Add(copy,attributes);
            if(id==Guid.Empty) throw new InvalidOperationException("could not add split geometry");
            added.Add(id);
            return id;
          }
          var boundaryId=Add(panel.Cut,part.Attributes,BoundaryName);
          if(NestWorkflow.InheritSplitSettings(doc,part,group,boundaryId,transform) is {} inherited)
            nestSettings.Add(inherited.Key,inherited.Value);
          var inheritedSources=new List<Guid>();
          var intact=new Dictionary<Guid,Guid>();
          foreach(var item in panel.Details)
          {
            var id=Add(item.Geometry,item.Attributes,null);
            if(item.Geometry is Curve&&inheritedSew.Contains(item.Id))inheritedSources.Add(id);
            else if(item.Geometry is Curve&&vSeam.HasCopyLink(item.Attributes)&&
                GeometryBase.GeometryEquals(item.Geometry,originalItems[item.Id].Geometry))intact.TryAdd(item.Id,id);
          }
          vSeam.PreserveUncutSplitAllowances(doc,intact,transform);
          using var sewAttributes=new ObjectAttributes {LayerIndex=plot,Name=SewName};
          var sewSources=new List<(Curve Curve,Guid Id)>();
          foreach(var sew in panel.SewLines)sewSources.Add((sew,Add(sew,sewAttributes,SewName)));
          vSeam.RegisterSplitPanelAllowance(doc,boundaryId,inheritedSources,sewSources.Select(source=>source.Id).ToArray(),
            _seam,transform,seamProfile);
          if(panel.Markers.Count>0)
          {
            if(panel.Labels.Count>0&&labelStyle==null) throw new InvalidOperationException("label settings are unavailable");
            string layer=labelStyle?.Layer??SewLayer;
            int labelLayer=string.IsNullOrWhiteSpace(layer)||LayerSelector.IsCurrentLayerValue(layer,DuplicateCommandSupport.CurrentLayerOption)
              ?doc.Layers.CurrentLayerIndex:UzipCommon.EnsureLayer(doc,layer);
            if(labelLayer<0) throw new InvalidOperationException("could not create the seam label layer");
            string notchLayerName=panel.Markers[0].Style.Layer;
            int notchLayer=string.IsNullOrWhiteSpace(notchLayerName)||LayerSelector.IsCurrentLayerValue(notchLayerName,MatchingNotches.CurrentLayer)?
              doc.Layers.CurrentLayerIndex:UzipCommon.EnsureLayer(doc,notchLayerName);
            if(notchLayer<0)throw new InvalidOperationException("could not create the seam notch layer");
            AddMatchingMarkers(doc,panel.Markers,panel.Labels,sewSources,transform,part.Plane.Normal,notchLayer,labelLayer,SeamLabelName,session,tolerance,labelStyle,Add,(panel.Cut,boundaryId));
          }
        }
        var cuts=new List<Guid>();
        var reference=UzipCommon.EnsureLayer(doc,ReferenceLayer);
        bool finite=panels.Any(panel=>panel.Finite);
        for(int seam=0;seam<proposal.Seams.Count;seam++)
        {
          using var cut=SplitLine(part,proposal,localCuts,seam,tolerance);
          if(cut==null) continue;
          var segments=ReferenceSplitSegments(part,cut,finite,tolerance,localCuts?[seam]);
          try
          {
            foreach(var segment in segments)
            {
              var attributes=new ObjectAttributes { LayerIndex=reference,Name=CutName };
              attributes.SetUserString(MetadataPrefix+"session",session);
              var id=doc.Objects.AddCurve(segment,attributes);
              if(id==Guid.Empty) throw new InvalidOperationException("could not add source split cuts");
              added.Add(id); cuts.Add(id);
              referenceSources.Add((segment.DuplicateCurve(),id));
            }
          }
          finally{foreach(var segment in segments)segment.Dispose();}
        }
        Guid AddReference(GeometryBase geometry,ObjectAttributes source,string? name)
        {
          using var attributes=source.Duplicate();attributes.LayerIndex=reference;attributes.Name=name??ReferenceLabelName;
          attributes.SetUserString(MetadataPrefix+"source",part.Attributes.ObjectId.ToString());
          var id=doc.Objects.Add(geometry,attributes);
          if(id==Guid.Empty)throw new InvalidOperationException("could not add source matching notches or labels.");
          added.Add(id);cuts.Add(id);return id;
        }
        foreach(var panel in panels)AddMatchingMarkers(doc,panel.Markers,panel.Labels,referenceSources,Transform.Identity,part.Plane.Normal,
          reference,reference,ReferenceLabelName,session,tolerance,labelStyle,AddReference);
        if(cuts.Count>0)
        {
          var common=part.Items[0].Attributes.GetGroupList()?.ToHashSet()??[];
          foreach(var item in part.Items.Skip(1)) common.IntersectWith(item.Attributes.GetGroupList()??[]);
          int group=common.OrderBy(value=>doc.Groups.GroupObjectCount(value)).FirstOrDefault(-1);
          if(group<0) { group=doc.Groups.Add(GroupPrefix+session+"_source"); groups.Add(group); doc.Groups.AddToGroup(group,part.Items.Select(item=>item.Id)); }
          doc.Groups.AddToGroup(group,cuts);
        }
        Log.Write("vPartSplit","committed session={0} parts={1} objects={2} source preserved=True",session,panels.Count,added.Count);
        output=new Output(added,groups,added.Except(cuts).ToList()){NestSettings=nestSettings};
        return true;
      }
      catch(Exception ex)
      {
        foreach(string key in nestSettings.Keys)doc.Strings.Delete(PartGroupData.NestSection,key);
        foreach(var id in added) doc.Objects.Delete(id,true);
        foreach(var group in groups) doc.Groups.Delete(group);
        Log.Write("vPartSplit","commit rolled back: {0}",ex);
        RhinoApp.WriteLine("vPartSplit: creation failed; original part preserved.");
        return false;
      }
      finally{foreach(var source in referenceSources)source.Curve.Dispose();}
    }
  }
}
