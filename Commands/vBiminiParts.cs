using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;
using Rhino.Input;
using Rhino.Input.Custom;

namespace vTools.Commands;

/// <summary>
/// Generates bimini pattern parts (Finished/Seam boundary, FacingP/FacingS, main/secondary pockets)
/// from a selected closed boundary curve (or a set of open curves that form one).
///
/// Workflow:
///   Stage 1 — select boundary; detect or create Finished (PLOT) and Seam (CUT1) curves;
///             break both at corners → 4 segments each.
///   Stage 2 — pick 1–2 Main pocket curve(s).
///   Stage 3 — pick 0–2 Secondary pocket curve(s) (skipped if 2 Main selected).
///   Stage 4 — create FacingP / FacingS from side seam segments offset 3" inward.
///   Stage 5 — create Main pocket: zipper offset, side offsets, perpendicular lines.
/// </summary>
public sealed class vBiminiParts : vToolsCommand
{
  // Defaults
  [CommandDefault(SectionName, "vTools.Commands.vBiminiParts.DefaultMaterialWidth", "Usable fabric width in inches for facing and pocket splits; positive.", OptionKeys = MaterialWidthKey, ApplyOnNextUse = true)]
  private const double DefaultMaterialWidth = 60.0; // Usable stock width in inches; greater than zero.
  [CommandDefault(SectionName, "vTools.Commands.vBiminiParts.DefaultSplit", "On: fit facings and pockets across the material width, shortening a secondary pocket to fit or splitting the part when necessary.\nOff: keep the original unsplit parts.", OptionKeys = SplitKey, ApplyOnNextUse = true)]
  private const bool DefaultSplit = false; // True enables width fitting; false leaves facing and pocket sizes unchanged.
  [CommandDefault(SectionName, "vTools.Commands.vBiminiParts.DefaultPocketSizeTolerance", "Maximum excess over material width in inches for shortening a secondary pocket to fit the material. Zero disables shortening.", OptionKeys = PocketSizeToleranceKey, ApplyOnNextUse = true)]
  private const double DefaultPocketSizeTolerance = 3.0; // Nonnegative inch tolerance for shortening a secondary pocket to fit.
  [CommandDefault(SectionName, "vTools.Commands.vBiminiParts.DefaultGrain", "On: add a centered grain guide to each generated facing or pocket.\nOff: do not create new grain guides.", OptionKeys = GrainKey, ApplyOnNextUse = true)]
  private const bool DefaultGrain = true; // True adds a guide to each generated cut piece; false preserves existing marks without creating guides.
  [CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultReinforcements", "Create zipper reinforcement blanks for pockets and lay them below the covers.", OptionKeys = ReinforcementsKey)]
  private const bool DefaultReinforcements = true; // True adds a reinforcement pile for built pockets; false omits it.
  [CommandDefault(SectionName,"vTools.Commands.vBiminiParts.DefaultBinding","On: create binding strips from the inner edge of each completed main pocket, plus one strip per completed secondary pocket.\nOff: do not create binding strips.",OptionKeys=BindingKey,ApplyOnNextUse=true)]
  private const bool DefaultBinding = false; // True adds binding for completed main and secondary pockets; false omits it.
  [CommandDefault(SectionName,"vTools.Commands.vBiminiParts.DefaultFlap","On: create two sets of flap strips based on the outer edge of each built main pocket.\nOff: do not create flap strips.",OptionKeys=FlapKey,ApplyOnNextUse=true)]
  private const bool DefaultFlap = false; // True adds flap for completed main pockets; false omits it.
  private const double StripExtraLengthInches = 1.0; // Positive inches added to Material Width for each binding or flap strip.
  [CommandDefault(SectionName,"vTools.Commands.vBiminiParts.BindingWidthInches","Binding strip width in inches; greater than zero.",ApplyOnNextUse=true)]
  private const double BindingWidthInches = 1.5; // Positive finished-cut strip width in inches.
  [CommandDefault(SectionName,"vTools.Commands.vBiminiParts.FlapWidthInches","Flap strip width in inches; greater than zero.",ApplyOnNextUse=true)]
  private const double FlapWidthInches = 3.0; // Positive finished-cut strip width in inches.
  private static double ConfiguredBindingWidthInches => CommandDefaults.Get(SectionName,"vTools.Commands.vBiminiParts.BindingWidthInches",BindingWidthInches);
  private static double ConfiguredFlapWidthInches => CommandDefaults.Get(SectionName,"vTools.Commands.vBiminiParts.FlapWidthInches",FlapWidthInches);
  private const int FlapSetsPerPocket = 2; // Whole sets per pocket, after rounding up its outer-edge strip count.
  private const int MaximumStripsPerStack = 10000; // Positive safety limit on the number of generated strips in one part.
  private static readonly ReinforcementStyle MainZipReinforcement = new("MAIN ZIP", 6, 5, true); // Width and height in inches; keep a closed perimeter with a separate middle line.
  private static readonly ReinforcementStyle SecondaryZipReinforcement = new("SEC ZIP", 3, 3, false); // Width and height in inches; no middle line.
  private static readonly ReinforcementStyle SecondarySalvageReinforcement = new("SEC REINF SALVAGE", 9, 7, true); // Width and height in inches; keep a closed perimeter with a separate middle line.
  private const double FittedReferenceLabelFill = 0.9; // Fraction of each fitting dimension available to the label.
  private const double FacingJoinToleranceFactor = 2.1; // Positive multiple of document tolerance for joining the four facing edges.
  private const double MinimumFinishedNotchTangentDot = 0.99; // Minimum absolute tangent dot product, in [0,1], for a clipped notch source.
  private const double ZipperSizeStepInches = 6.0; // Increment between available secondary-pocket zipper sizes, in inches.
  private const double ZipperLengthClearanceInches = 2.0; // Minimum extra length over half the main seam when choosing the original secondary-pocket size, in inches.
  private const double SplitPieceGapInches = 1.0; // Clear distance between successive cut pieces in the drawing, in inches.
  private const int PocketFitSteps = 24; // Maximum cut-outline evaluations when fitting a secondary pocket to width.
  private const int PocketClearanceSamples = 128; // Whole number of equally spaced outline samples used for pocket clearance.
  private const int PocketClearanceSteps = 24; // Bisection steps for the outward clearance search; positive.
  private const double PocketClearanceTravel = 100; // Upper bound of the outward clearance search, in model units.
  private const string PocketClearanceExport = "VToolsBimini_PocketClearance"; // ABI: curve, XYZ samples and direction, search settings, solved distance and check count.
  private const double SecondaryFoldInset = 1.0; // Positive distance in model units from each pocket end to its fold mark.
  private const int SecondaryEdgeSamples = 17; // Odd sample count, including both endpoints, for comparing finished pocket edges by arc length.
  private const double SecondaryMatchToleranceInches = 0.125; // Positive minimum shape-match tolerance in inches for flattened mating edges.
  private const double SecondaryMatchRelativeTolerance = 0.005; // Maximum chord-length fraction allowed as shape deviation on long mated edges.
  private const double SecondaryUnrollLengthToleranceInches = 0.0625; // Minimum finished-length tolerance in inches for the unmarked unroll fallback.
  private const double SecondaryUnrollLengthRelativeTolerance = 0.001; // Additional finished-length tolerance as a fraction of the longer edge.
  private const double SecondaryUnrollShapeRelativeTolerance = 0.01; // Shape tolerance as a fraction of chord length when finished lengths agree.
  private const double SecondaryMarkerSnapInches = 0.05; // Maximum marker-to-finished-edge distance in inches, or model tolerance if larger.
  private const double SecondaryFoldStationToleranceInches = 0.0625; // Maximum along-edge discrepancy for reusing an existing fold notch, in inches.
  private const double SecondaryFoldCrossToleranceFraction = 0.25; // Fraction of the station tolerance allowed across the same cut edge.
  private const double PocketCenterToleranceInches = 0.125; // Maximum along-pocket distance from the picked center or cut to a source notch, in inches.
  private const double CoverCenterSpanToleranceInches = 0.125; // Maximum endpoint-pick discrepancy for recognizing an untagged cover center guide, in inches.
  private const double CoverCenterGuideRange = 0.15; // A straight guide must meet each finished edge within this fraction of its midpoint.
  private const double CoverCenterGuideEndSlack = 0.15; // Fraction of guide length its ends may stop short of or extend past the two cover edges.
  private const double PocketLabelFill = 0.9; // Fraction of the new allowance height or seam length the copied label may occupy, from zero to one.
  private const string SecondaryFoldNotchType = "U"; // vNotches profile identifier for the internal C/Castle notch.

  private const string SectionName = "vBiminiParts";
  private const string PipeSizeKey = "pipeSizeIdx";
  private const string MaterialWidthKey = "materialWidth";
  private const string SplitKey = "split";
  private const string PocketSizeToleranceKey = "pocketSizeTolerance";
  private const string GrainKey = "grain";
  private const string ReinforcementsKey = "reinforcements";
  private const string BindingKey = "binding";
  private const string FlapKey = "flap";
  private const string ToolsConfigFileName = "vTools.config.json"; // Relative shared configuration filename beside the DLL.
  private const string PocketDataKey = "vBiminiPkt";
  private const string PocketSourceMarkKey = "vBiminiPkt.sourceFold"; // Tag keeps source-only fold points/notches out of generated part copies.
  private const string PocketCenterReferenceKey = "vBiminiPkt.sourceCenter";
  private const string PocketFinishEndKey = "vBiminiPkt.finishEnd";
  private const string PocketReinforcementKey = "vBiminiPkt.reinforcement"; // Identifies generated reinforcement blanks independently of their display name.

  private const string PreviousSecondaryLengthKey = "previousSecondaryPocketLength";
  private const string PreviousSecondaryTargetLengthKey = "previousSecondaryPocketTargetLength";
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPlotLayer", "Rhino layer name or full layer path.")] private const string DefaultPlotLayer = "PLOT"; // Rhino layer name or full layer path.

  private static readonly string ConfiguredDefaultPlotLayer = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPlotLayer", DefaultPlotLayer); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultCutLayer", "Rhino layer name or full layer path.")] private const string DefaultCutLayer = "CUT1"; // Rhino layer name or full layer path.

  private static readonly string ConfiguredDefaultCutLayer = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultCutLayer", DefaultCutLayer); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultReferenceLayer", "Rhino layer name or full layer path.")] private const string DefaultReferenceLayer = "Reference"; // Rhino layer name or full layer path.

  private static readonly string ConfiguredDefaultReferenceLayer = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultReferenceLayer", DefaultReferenceLayer); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPlotLayerColorHex", "RGB color in #RRGGBB format.")] private const string DefaultPlotLayerColorHex = "#0F8A8A"; // RGB color in #RRGGBB format.

  private static readonly string ConfiguredDefaultPlotLayerColorHex = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPlotLayerColorHex", DefaultPlotLayerColorHex); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultCutLayerColorHex", "RGB color in #RRGGBB format.")] private const string DefaultCutLayerColorHex = "#CC3333"; // RGB color in #RRGGBB format.

  private static readonly string ConfiguredDefaultCutLayerColorHex = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultCutLayerColorHex", DefaultCutLayerColorHex); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultReferenceLayerColorHex", "RGB color in #RRGGBB format.")] private const string DefaultReferenceLayerColorHex = "#00B43C"; // RGB color in #RRGGBB format.

  private static readonly string ConfiguredDefaultReferenceLayerColorHex = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultReferenceLayerColorHex", DefaultReferenceLayerColorHex); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultSeamAllowance", "Seam allowance in model units; zero or greater.")] private const double DefaultSeamAllowance = 0.5; // Seam allowance in model units; zero or greater.

  private static readonly double ConfiguredDefaultSeamAllowance = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultSeamAllowance", DefaultSeamAllowance); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultFacingInset", "Facing inset in model units; zero or greater.")] private const double DefaultFacingInset = 3.0; // Facing inset in model units; zero or greater.

  private static readonly double ConfiguredDefaultFacingInset = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultFacingInset", DefaultFacingInset); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultSidePocketOutward", "Side-pocket offset in model units; zero or greater.")] private const double DefaultSidePocketOutward = 2.5; // Side-pocket offset in model units; zero or greater.

  private static readonly double ConfiguredDefaultSidePocketOutward = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultSidePocketOutward", DefaultSidePocketOutward); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultCornerAngleDegrees", "Corner threshold in degrees; 0 through 180.")] private const double DefaultCornerAngleDegrees = 30.0; // Corner threshold in degrees; 0 through 180.

  private static readonly double ConfiguredDefaultCornerAngleDegrees = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultCornerAngleDegrees", DefaultCornerAngleDegrees); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultFacingMoveOut", "Facing movement in model units; zero or greater.")] private const double DefaultFacingMoveOut = 4.0; // Facing movement in model units; zero or greater.

  private static readonly double ConfiguredDefaultFacingMoveOut = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultFacingMoveOut", DefaultFacingMoveOut); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPocketSeamClearance", "Pocket clearance in model units; zero or greater.")] private const double DefaultPocketSeamClearance = 4.0; // Pocket clearance in model units; zero or greater.

  private static readonly double ConfiguredDefaultPocketSeamClearance = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPocketSeamClearance", DefaultPocketSeamClearance); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultMainPocketDepth", "Main-pocket depth in model units; greater than zero.")] private const double DefaultMainPocketDepth = 4.0; // Main-pocket depth in model units; greater than zero.

  private static readonly double ConfiguredDefaultMainPocketDepth = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultMainPocketDepth", DefaultMainPocketDepth); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultSecondaryPocketDepth", "Secondary-pocket depth in model units; greater than zero.")] private const double DefaultSecondaryPocketDepth = 4.5; // Secondary-pocket depth in model units; greater than zero.

  private static readonly double ConfiguredDefaultSecondaryPocketDepth = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultSecondaryPocketDepth", DefaultSecondaryPocketDepth); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultLargeMainPocketDepth", "Large main-pocket depth in model units; greater than zero.")] private const double DefaultLargeMainPocketDepth = 5.0; // Large main-pocket depth in model units; greater than zero.

  private static readonly double ConfiguredDefaultLargeMainPocketDepth = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultLargeMainPocketDepth", DefaultLargeMainPocketDepth); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultLargeSecondaryPocketDepth", "Large secondary-pocket depth in model units; greater than zero.")] private const double DefaultLargeSecondaryPocketDepth = 5.5; // Large secondary-pocket depth in model units; greater than zero.

  private static readonly double ConfiguredDefaultLargeSecondaryPocketDepth = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultLargeSecondaryPocketDepth", DefaultLargeSecondaryPocketDepth); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultExtraRectangleHeight", "Extra rectangle height in model units; greater than zero.")] private const double DefaultExtraRectangleHeight = 1.5; // Extra rectangle height in model units; greater than zero.

  private static readonly double ConfiguredDefaultExtraRectangleHeight = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultExtraRectangleHeight", DefaultExtraRectangleHeight); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultExtraRectangleLength", "Extra rectangle extension in model units; zero or greater.")] private const double DefaultExtraRectangleLength = 1.0; // Extra rectangle extension in model units; zero or greater.

  private static readonly double ConfiguredDefaultExtraRectangleLength = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultExtraRectangleLength", DefaultExtraRectangleLength); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPipeSize", "Pipe diameter in model units; greater than zero.", OptionKeys = "pipeSizeIdx")] private const double DefaultPipeSize = 1.0; // Pipe diameter in model units; greater than zero.

  private static readonly double ConfiguredDefaultPipeSize = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPipeSize", DefaultPipeSize); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPipeLabel", "Plain display label for the pipe preset.")] private const string DefaultPipeLabel = "1"; // Plain display label for the pipe preset.

  private static readonly string ConfiguredDefaultPipeLabel = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPipeLabel", DefaultPipeLabel); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultSmallPipeSize", "Pipe diameter in model units; greater than zero.")] private const double DefaultSmallPipeSize = 0.875; // Pipe diameter in model units; greater than zero.

  private static readonly double ConfiguredDefaultSmallPipeSize = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultSmallPipeSize", DefaultSmallPipeSize); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultSmallPipeLabel", "Plain display label for the pipe preset.")] private const string DefaultSmallPipeLabel = "7/8"; // Plain display label for the pipe preset.

  private static readonly string ConfiguredDefaultSmallPipeLabel = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultSmallPipeLabel", DefaultSmallPipeLabel); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultLargePipeSize", "Pipe diameter in model units; greater than zero.")] private const double DefaultLargePipeSize = 1.25; // Pipe diameter in model units; greater than zero.

  private static readonly double ConfiguredDefaultLargePipeSize = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultLargePipeSize", DefaultLargePipeSize); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultLargePipeLabel", "Plain display label for the pipe preset.")] private const string DefaultLargePipeLabel = "1-1/4"; // Plain display label for the pipe preset.

  private static readonly string ConfiguredDefaultLargePipeLabel = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultLargePipeLabel", DefaultLargePipeLabel); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultExtraLargePipeSize", "Pipe diameter in model units; greater than zero.")] private const double DefaultExtraLargePipeSize = 1.5; // Pipe diameter in model units; greater than zero.

  private static readonly double ConfiguredDefaultExtraLargePipeSize = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultExtraLargePipeSize", DefaultExtraLargePipeSize); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultExtraLargePipeLabel", "Plain display label for the pipe preset.")] private const string DefaultExtraLargePipeLabel = "1-1/2"; // Plain display label for the pipe preset.

  private static readonly string ConfiguredDefaultExtraLargePipeLabel = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultExtraLargePipeLabel", DefaultExtraLargePipeLabel); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPipeSizeIndex", "Zero-based index into the default pipe preset list.")] private const int DefaultPipeSizeIndex = 1; // Zero-based index into the default pipe preset list.

  private static readonly int ConfiguredDefaultPipeSizeIndex = global::vTools.CommandDefaults.Get("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPipeSizeIndex", DefaultPipeSizeIndex); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPlotLayerColor", "RGB fallback matching DefaultPlotLayerColorHex.", "#FF0F8A8A")] private static readonly Color DefaultPlotLayerColor = global::vTools.CommandDefaults.GetColor("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultPlotLayerColor", Color.FromArgb(15, 138, 138)); // RGB fallback matching DefaultPlotLayerColorHex.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultCutLayerColor", "RGB fallback matching DefaultCutLayerColorHex.", "#FFCC3333")] private static readonly Color DefaultCutLayerColor = global::vTools.CommandDefaults.GetColor("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultCutLayerColor", Color.FromArgb(204, 51, 51)); // RGB fallback matching DefaultCutLayerColorHex.
  [global::vTools.CommandDefault("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultReferenceLayerColor", "RGB fallback matching DefaultReferenceLayerColorHex.", "#FF00B43C")] private static readonly Color DefaultReferenceLayerColor = global::vTools.CommandDefaults.GetColor("vBiminiParts", "vTools.Commands.vBiminiParts.DefaultReferenceLayerColor", Color.FromArgb(0, 180, 60)); // RGB fallback matching DefaultReferenceLayerColorHex.
  private static readonly JsonSerializerOptions JsonOptions = new()
  {
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
  };

  // ── Config POCO types ────────────────────────────────────────────────────────

  private sealed class BiminiLayerEntry
  {
    public string? Name  { get; set; }
    public string? Color { get; set; }
  }

  private sealed class BiminiLayersConfig
  {
    public BiminiLayerEntry? Plot      { get; set; }
    public BiminiLayerEntry? Cut1      { get; set; }
    public BiminiLayerEntry? Reference { get; set; }
  }

  private sealed class ExtraRectConfig
  {
    public double Height      { get; set; } = ConfiguredDefaultExtraRectangleHeight;
    public double LengthExtra { get; set; } = ConfiguredDefaultExtraRectangleLength;
  }

  private sealed class PipeSizeConfig
  {
    public double  Size         { get; set; } = ConfiguredDefaultPipeSize;
    public string  Label        { get; set; } = ConfiguredDefaultPipeLabel;
    public double  MainPktDepth { get; set; } = ConfiguredDefaultMainPocketDepth;
    public double  SecPktDepth  { get; set; } = ConfiguredDefaultSecondaryPocketDepth;
    public ExtraRectConfig? ExtraRect { get; set; }
  }

  private sealed class BiminiConfigSection
  {
    public BiminiLayersConfig   Layers          { get; set; } = new();
    public double SeamAllowance    { get; set; } = ConfiguredDefaultSeamAllowance;
    public double FacingInset      { get; set; } = ConfiguredDefaultFacingInset;
    public double SidePktOutward   { get; set; } = ConfiguredDefaultSidePocketOutward;
    public double CornerAngleDeg   { get; set; } = ConfiguredDefaultCornerAngleDegrees;
    public double FacingMoveOut    { get; set; } = ConfiguredDefaultFacingMoveOut;
    public double PktSeamClearance { get; set; } = ConfiguredDefaultPocketSeamClearance;
    public List<PipeSizeConfig> PipeSizes { get; set; } = new();
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
  }

  private sealed class BiminiToolsConfigRoot
  {
    public BiminiConfigSection? VBiminiParts { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalSections { get; set; }
  }

  // ── Runtime fields (populated from config each run) ─────────────────────────

  private static string _layerPlot = ConfiguredDefaultPlotLayer;
  private static string _layerCut1 = ConfiguredDefaultCutLayer;
  private static string _layerRef = ConfiguredDefaultReferenceLayer;
  private static Color _layerPlotColor = DefaultPlotLayerColor;
  private static Color _layerCut1Color = DefaultCutLayerColor;
  private static Color _layerRefColor = DefaultReferenceLayerColor;

  private static double _seamAllowance = ConfiguredDefaultSeamAllowance;
  private static double _facingInset = ConfiguredDefaultFacingInset;
  private static double _sidePktOutward = ConfiguredDefaultSidePocketOutward;
  private static double _cornerAngleDeg = ConfiguredDefaultCornerAngleDegrees;
  private static double _facingMoveOut = ConfiguredDefaultFacingMoveOut;
  private static double _pktSeamClearance = ConfiguredDefaultPocketSeamClearance;
  private static double _mainPktDepth = ConfiguredDefaultMainPocketDepth;
  private static double _secPktDepth = ConfiguredDefaultSecondaryPocketDepth;
  private static ExtraRectConfig? _extraRect;

  // ── Persisted state ─────────────────────────────────────────────────────────

  private static int _pipeSizeIdx = ConfiguredDefaultPipeSizeIndex;

  // ── Debug logging ──────────────────────────────────────────────────────────

  private static void L(string message) => vTools.Log.Write("vBiminiParts", message);

  public override string EnglishName => "vBiminiParts";

  // ── Persistence ─────────────────────────────────────────────────────────────

  private static void LoadOptions()
  {
    ToolsOptionStore.Read<int>(SectionName, section =>
    {
      if (ToolsOptionStore.TryGetDouble(section, PipeSizeKey, out var ps))
        _pipeSizeIdx = (int)Math.Round(ps);
      return 0;
    });
  }

  private static void SaveOptions() =>
    ToolsOptionStore.Update(SectionName, section => { section[PipeSizeKey] = (double)_pipeSizeIdx; });

  private sealed class WidthOptions(double width, bool split, double pocketTolerance, bool grain, bool reinforcements,bool binding,bool flap)
  {
    private OptionDouble _width = new(width, true, RhinoMath.ZeroTolerance);
    private OptionToggle _split = new(split, "No", "Yes");
    private OptionDouble _pocketTolerance = new(pocketTolerance, true, 0.0);
    private OptionToggle _grain = new(grain, "No", "Yes");
    private OptionToggle _reinforcements = new(reinforcements, "No", "Yes");
    private OptionToggle _binding = new(binding,"No","Yes");
    private OptionToggle _flap = new(flap,"No","Yes");
    internal bool Reinforcements => _reinforcements.CurrentValue;

    public static WidthOptions Load() => ToolsOptionStore.Read(SectionName, section =>
    {
      static bool ValidLength(double value, bool allowZero) =>
        double.IsFinite(value) && (allowZero ? value >= 0 : value > RhinoMath.ZeroTolerance);
      double ReadLength(string option, string key, double factory, bool allowZero)
      {
        if (ToolsOptionStore.TryGetDouble(section, option, out var saved) && ValidLength(saved, allowZero))
          return saved;
        var configured = CommandDefaults.Get(SectionName, key, factory);
        return ValidLength(configured, allowZero) ? configured : factory;
      }

      return new WidthOptions(
        ReadLength(MaterialWidthKey, "vTools.Commands.vBiminiParts.DefaultMaterialWidth", DefaultMaterialWidth, false),
        ToolsOptionStore.TryGetBool(section, SplitKey, out var split)
          ? split : CommandDefaults.Get(SectionName, "vTools.Commands.vBiminiParts.DefaultSplit", DefaultSplit),
        ReadLength(PocketSizeToleranceKey, "vTools.Commands.vBiminiParts.DefaultPocketSizeTolerance", DefaultPocketSizeTolerance, true),
        ToolsOptionStore.TryGetBool(section, GrainKey, out var grain)
          ? grain : CommandDefaults.Get(SectionName, "vTools.Commands.vBiminiParts.DefaultGrain", DefaultGrain),
        ToolsOptionStore.TryGetBool(section, ReinforcementsKey, out var reinforcements)
          ? reinforcements : CommandDefaults.Get(SectionName, "vTools.Commands.vBiminiParts.DefaultReinforcements", DefaultReinforcements),
        ToolsOptionStore.TryGetBool(section,BindingKey,out var binding)
          ?binding:CommandDefaults.Get(SectionName,"vTools.Commands.vBiminiParts.DefaultBinding",DefaultBinding),
        ToolsOptionStore.TryGetBool(section,FlapKey,out var flap)
          ?flap:CommandDefaults.Get(SectionName,"vTools.Commands.vBiminiParts.DefaultFlap",DefaultFlap));
    });

    public void AddTo(GetBaseClass getter)
    {
      getter.AddOptionDouble("MaterialWidth", ref _width, "Usable material width in inches");
      getter.AddOptionToggle("Split", ref _split);
      getter.AddOptionDouble("PocketSizeTolerance", ref _pocketTolerance, "Maximum excess in inches for shortening a secondary pocket to fit");
      getter.AddOptionToggle("Grain", ref _grain);
      getter.AddOptionToggle("Reinforcements", ref _reinforcements);
      getter.AddOptionToggle("Binding",ref _binding);
      getter.AddOptionToggle("Flap",ref _flap);
    }

    public void Save() => ToolsOptionStore.Update(SectionName, section =>
    {
      section[MaterialWidthKey] = _width.CurrentValue;
      section[SplitKey] = _split.CurrentValue;
      section[PocketSizeToleranceKey] = _pocketTolerance.CurrentValue;
      section[GrainKey] = _grain.CurrentValue;
      section[ReinforcementsKey] = _reinforcements.CurrentValue;
      section[BindingKey] = _binding.CurrentValue;
      section[FlapKey] = _flap.CurrentValue;
    });

    public WidthFit ForDocument(RhinoDoc doc)
    {
      var scale = RhinoMath.UnitScale(UnitSystem.Inches, doc.ModelUnitSystem);
      if (!double.IsFinite(scale) || scale <= 0) scale = 1.0;
      return new WidthFit(_split.CurrentValue, _width.CurrentValue * scale,
        _pocketTolerance.CurrentValue * scale, scale, _grain.CurrentValue,_binding.CurrentValue,_flap.CurrentValue);
    }
  }

  private sealed record WidthFit(bool Enabled, double Width, double PocketTolerance, double UnitsPerInch, bool Grain,bool Binding,bool Flap);

  // ── Config file helpers ──────────────────────────────────────────────────────

  private static string GetConfigPath()
  {
    return PluginPaths.ResolveFile(ToolsConfigFileName);
  }

  private static BiminiToolsConfigRoot LoadConfig(string path)
  {
    try
    {
      if (File.Exists(path))
      {
        var json = File.ReadAllText(path);
        if (!string.IsNullOrWhiteSpace(json))
        {
          var loaded = JsonSerializer.Deserialize<BiminiToolsConfigRoot>(json, JsonOptions);
          if (loaded != null) return loaded;
        }
      }
    }
    catch { }
    return new BiminiToolsConfigRoot();
  }

  private static void SaveConfig(string path, BiminiToolsConfigRoot root)
  {
    try
    {
      var json = JsonSerializer.Serialize(root, JsonOptions);
      var tmp  = path + ".tmp";
      File.WriteAllText(tmp, json);
      File.Copy(tmp, path, overwrite: true);
      File.Delete(tmp);
    }
    catch { }
  }

  private static List<PipeSizeConfig> DefaultPipeSizes() => new()
  {
    new() { Size = ConfiguredDefaultSmallPipeSize, Label = ConfiguredDefaultSmallPipeLabel },
    new() { Size = ConfiguredDefaultPipeSize, Label = ConfiguredDefaultPipeLabel },
    new() { Size = ConfiguredDefaultLargePipeSize, Label = ConfiguredDefaultLargePipeLabel,
            MainPktDepth = ConfiguredDefaultLargeMainPocketDepth,
            SecPktDepth = ConfiguredDefaultLargeSecondaryPocketDepth },
    new() { Size = ConfiguredDefaultExtraLargePipeSize, Label = ConfiguredDefaultExtraLargePipeLabel,
            MainPktDepth = ConfiguredDefaultLargeMainPocketDepth,
            SecPktDepth = ConfiguredDefaultLargeSecondaryPocketDepth,
            ExtraRect = new() },
  };

  private static BiminiConfigSection EnsureSection(BiminiToolsConfigRoot root)
  {
    root.VBiminiParts ??= new BiminiConfigSection();
    var s = root.VBiminiParts!;
    if (s.PipeSizes == null || s.PipeSizes.Count == 0)
      s.PipeSizes = DefaultPipeSizes();
    s.Layers ??= new BiminiLayersConfig();
    s.Layers.Plot ??= new BiminiLayerEntry
      { Name = ConfiguredDefaultPlotLayer, Color = ConfiguredDefaultPlotLayerColorHex };
    s.Layers.Cut1 ??= new BiminiLayerEntry
      { Name = ConfiguredDefaultCutLayer, Color = ConfiguredDefaultCutLayerColorHex };
    s.Layers.Reference ??= new BiminiLayerEntry
      { Name = ConfiguredDefaultReferenceLayer, Color = ConfiguredDefaultReferenceLayerColorHex };
    return s;
  }

  private static Color ParseHexColor(string? hex, Color fallback)
  {
    if (string.IsNullOrWhiteSpace(hex)) return fallback;
    var h = hex.TrimStart('#');
    if (h.Length == 6 && int.TryParse(h, NumberStyles.HexNumber, null, out var rgb))
      return Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    return fallback;
  }

  private static void ApplyConfig(BiminiConfigSection s, int idx)
  {
    _layerPlot = string.IsNullOrWhiteSpace(s.Layers?.Plot?.Name)
      ? ConfiguredDefaultPlotLayer : s.Layers!.Plot!.Name!;
    _layerCut1 = string.IsNullOrWhiteSpace(s.Layers?.Cut1?.Name)
      ? ConfiguredDefaultCutLayer : s.Layers!.Cut1!.Name!;
    _layerRef = string.IsNullOrWhiteSpace(s.Layers?.Reference?.Name)
      ? ConfiguredDefaultReferenceLayer : s.Layers!.Reference!.Name!;
    _layerPlotColor = ParseHexColor(s.Layers?.Plot?.Color, DefaultPlotLayerColor);
    _layerCut1Color = ParseHexColor(s.Layers?.Cut1?.Color, DefaultCutLayerColor);
    _layerRefColor = ParseHexColor(s.Layers?.Reference?.Color, DefaultReferenceLayerColor);
    _seamAllowance    = s.SeamAllowance;
    _facingInset      = s.FacingInset;
    _sidePktOutward   = s.SidePktOutward;
    _cornerAngleDeg   = s.CornerAngleDeg;
    _facingMoveOut    = s.FacingMoveOut;
    _pktSeamClearance = s.PktSeamClearance;
    var i  = Math.Max(0, Math.Min(idx, s.PipeSizes.Count - 1));
    var ps = s.PipeSizes[i];
    _mainPktDepth = ps.MainPktDepth;
    _secPktDepth  = ps.SecPktDepth;
    _extraRect    = ps.ExtraRect;
  }

  // ── Command ──────────────────────────────────────────────────────────────────

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    LoadOptions();
    var configPath = GetConfigPath();
    var configRoot = LoadConfig(configPath);
    var section    = EnsureSection(configRoot);
    ApplyConfig(section, _pipeSizeIdx);
    var tol = Math.Max(doc.ModelAbsoluteTolerance, RhinoMath.ZeroTolerance);
    var widthOptions = WidthOptions.Load();

    // ── Stage 1: Select bimini boundary ─────────────────────────────────────

    using var go = new GetObject();
    go.EnableTransparentCommands(true);
    go.SetCommandPrompt("Select bimini covers or closed sets of boundary curves. Press Enter when done");
    go.GeometryFilter = ObjectType.Curve | ObjectType.Annotation | ObjectType.Point | ObjectType.TextDot;
    go.SubObjectSelect = false;
    go.GroupSelect = true;
    go.EnablePreSelect(true, true);
    go.EnableClearObjectsOnEntry(false);
    go.EnableUnselectObjectsOnExit(false);
    go.DeselectAllBeforePostSelect = false;
    go.AcceptNothing(false);

    var pipeSizeLabels = section.PipeSizes
        .Select(p => p.Label.Replace("/", "_").Replace("-", "_")
                            .Replace(".", "_").Replace(" ", "") + "in")
        .ToArray();
    var pipeSizeOptIdx = go.AddOptionList("PipeSize", pipeSizeLabels, _pipeSizeIdx);
    widthOptions.AddTo(go);

    while (true)
    {
      var r = go.GetMultiple(1, 0);
      if (r == GetResult.Option)
      {
        if (go.OptionIndex() == pipeSizeOptIdx)
        {
          var opt = go.Option();
          if (opt != null)
          {
            _pipeSizeIdx = opt.CurrentListOptionIndex;
            ApplyConfig(section, _pipeSizeIdx);
            SaveOptions();
          }
        }
        else widthOptions.Save();
        continue;
      }
      if (r != GetResult.Object) return Result.Cancel;
      break;
    }

    var currentConfig = LoadConfig(configPath);
    EnsureSection(currentConfig);
    SaveConfig(configPath, currentConfig);

    var selected = go.Objects().Select(reference => reference.Object()).OfType<RhinoObject>()
      .Where(obj => !obj.IsDeleted && PlanarPartSelection.Supported(obj.Geometry)).DistinctBy(obj => obj.Id).ToArray();
    if (!selected.Any(obj => obj.Geometry is Curve)) return Result.Cancel;
    var plotIdx = EnsureLayer(doc, _layerPlot, _layerPlotColor);
    var cut1Idx = EnsureLayer(doc, _layerCut1, _layerCut1Color);
    var refIdx = EnsureLayer(doc, _layerRef, _layerRefColor);
    var sections = CaptureCoverSections(doc, selected, tol);
    if (sections.Count == 0)
    {
      RhinoApp.WriteLine("vBiminiParts: select complete closed covers or their boundary edges.");
      return Result.Failure;
    }
    var covers = new List<CoverWork>();
    try
    {
      var sourceInventory = doc.Objects.GetObjectList(ObjectType.Curve | ObjectType.Annotation | ObjectType.Point | ObjectType.TextDot)
        .Where(obj => !obj.IsDeleted).ToArray();
      foreach (var sectionPick in sections)
      {
        var cover = PrepareCover(doc, sectionPick, sourceInventory, plotIdx, cut1Idx, tol);
        if (cover == null) return Result.Failure;
        covers.Add(cover);
      }
      var candidates = covers.SelectMany(cover => AddPocketPickerCurves(doc, cover, plotIdx, cut1Idx)).ToArray();
      doc.Objects.UnselectAll();
      doc.Views.Redraw();
      var usedSides = new HashSet<(CoverWork Cover, int Side)>();
      double unitsPerInch = widthOptions.ForDocument(doc).UnitsPerInch;
      foreach (var cover in covers)
      {
        cover.CenterGuide = FindCoverCenterGuide(doc, cover, sourceInventory, Math.Max(tol, CoverCenterSpanToleranceInches * unitsPerInch));
        if (cover.CenterGuide is {} guide) cover.SourceIds.Add(guide.Id);
      }
      if (!PickPocketCurves("Select main pocket edges (pick a center if no guide)", doc, candidates, sourceInventory, widthOptions, usedSides, secondary: false, tol) ||
          !PickPocketCurves("Select remaining secondary pocket edges (pick a center if no guide)", doc, candidates, sourceInventory, widthOptions, usedSides, secondary: true, tol))
        return Result.Cancel;

      var resolvedLengths = new Dictionary<double, double>();
      foreach (var cover in covers)
      {
        if (cover.Secondary.Count == 0) continue;
        double proposed = CalculateSecondaryPocketLength(cover.Secondary, cover.Main, unitsPerInch);
        if (!resolvedLengths.TryGetValue(proposed, out double length))
        {
          if (!TryResolveSecondaryPocketLength(doc, proposed, tol, widthOptions, out length)) return Result.Cancel;
          resolvedLengths.Add(proposed, length);
        }
        cover.SecondaryLength = length;
      }

      var allSourceIds = covers.SelectMany(cover => cover.SourceIds).ToHashSet();
      var allTemporaryIds = covers.SelectMany(cover => cover.TemporaryIds).ToHashSet();
      var previouslyGenerated = new HashSet<Guid>();
      var fit=widthOptions.ForDocument(doc);
      bool anyBuilt = false;
      foreach (var cover in covers)
      {
        var output = new HashSet<Guid>();
        void OnAdded(object? sender, RhinoObjectEventArgs args)
        {
          if (args.TheObject.Document?.RuntimeSerialNumber == doc.RuntimeSerialNumber) output.Add(args.TheObject.Id);
        }
        RhinoDoc.AddRhinoObject += OnAdded;
        try
        {
          anyBuilt |= BuildCover(doc, cover, plotIdx, cut1Idx, refIdx, fit, tol,
            allSourceIds, allTemporaryIds, previouslyGenerated);
        }
        finally { RhinoDoc.AddRhinoObject -= OnAdded; }
        cover.OutputIds.UnionWith(output.Where(id => doc.Objects.FindId(id) is { IsDeleted: false }));
        previouslyGenerated.UnionWith(cover.OutputIds);
      }
      if (anyBuilt && covers.Count > 1)
        SpaceCoverSectionsDown(doc, covers, Math.Max(tol, SplitPieceGapInches * unitsPerInch));
      if(anyBuilt&&(widthOptions.Reinforcements||fit.Binding||fit.Flap))
      {
        var footprint=AccessoryFootprint(doc,covers);
        if(footprint.IsValid)
        {
          double gap=SplitPieceGapInches*fit.UnitsPerInch;
          var upperLeft=new Point3d(footprint.Min.X,footprint.Min.Y-gap,footprint.Min.Z);
          if(widthOptions.Reinforcements)upperLeft=BuildReinforcementPile(doc,covers,cut1Idx,refIdx,fit,upperLeft,gap);
          BuildStripStacks(doc,covers,cut1Idx,refIdx,fit,upperLeft,gap);
        }
      }
      return anyBuilt ? Result.Success : Result.Failure;
    }
    finally
    {
      foreach (var cover in covers)
      {
        RemoveTemporarySegments(doc, cover.TemporaryIds);
        cover.Dispose();
      }
      foreach (var sectionPick in sections) sectionPick.Outline?.Dispose();
      doc.Views.Redraw();
    }
  }

  private static CoverWork? PrepareCover(RhinoDoc doc, CoverSelection selection, IReadOnlyList<RhinoObject> inventory,
    int plotIdx, int cut1Idx, double tol)
  {
    var selectedCurveObjects = selection.Objects.Where(obj => obj.Geometry is Curve).ToList();
    if (selectedCurveObjects.Count == 0) return null;
    var selIds = selectedCurveObjects.Select(obj => obj.Id).ToHashSet();
    var linkedBoundaries = vSeam.ReadCoverAllowanceBoundaries(doc, selectedCurveObjects, allowPartDetails: true);
    if (linkedBoundaries.Length > 1)
    {
      RhinoApp.WriteLine("vBiminiParts: more than one linked seam matches the selection. Select one cover.");
      return null;
    }
    var linked = linkedBoundaries.SingleOrDefault();
    using var linkedFinished = linked == null ? null : JoinExactCover(
      linked.Finished.Select(obj => (Curve)obj.Geometry), linked.JoinTolerance);
    using var linkedCut = linked == null ? null : JoinExactCover(
      linked.Cut.Select(obj => (Curve)obj.Geometry), linked.JoinTolerance);
    if (linked != null && (linkedFinished == null || linkedCut == null))
    {
      RhinoApp.WriteLine("vBiminiParts: the linked vSeam edges do not form complete boundaries; the existing seam was left unchanged.");
      return null;
    }
    if (linked != null)
    {
      var perimeterIds = linked.Finished.Concat(linked.Cut).Select(obj => obj.Id).ToHashSet();
      selectedCurveObjects.RemoveAll(obj => !perimeterIds.Contains(obj.Id));
      selIds.IntersectWith(perimeterIds);
    }

    // Join the picked edges, or resolve the perimeter independently of the details in a preselected group.
    using var pickedBoundary = linkedFinished != null ? null :
      JoinExactCover(selectedCurveObjects.Select(obj => (Curve)obj.Geometry), tol);
    using var groupBoundary = linkedFinished == null && pickedBoundary == null
      ? ReadCoverPerimeter(doc, selectedCurveObjects, selIds, selection.Outline, tol) : null;
    var boundary = linkedFinished ?? pickedBoundary ?? groupBoundary;
    if (boundary == null)
    {
      RhinoApp.WriteLine("vBiminiParts: selected curves do not identify one closed cover boundary.");
      return null;
    }

    // Centroid drives offset direction
    using var amp = AreaMassProperties.Compute(boundary);
    if (amp == null)
    {
      RhinoApp.WriteLine("vBiminiParts: cannot compute boundary centroid.");
      return null;
    }
    var centroid = amp.Centroid;

    // Determine Finished vs Seam.
    // Existing document curves are read-only inputs: duplicate their geometry in memory only;
    // never delete, replace, join, or relayer the original document objects.
    Curve finishedCrv, seamCrv;
    bool finishedIsExisting;
    bool seamIsExisting;

    var sourceGroupIndices = selectedCurveObjects
      .SelectMany(o => o.Attributes.GetGroupList() ?? Array.Empty<int>())
      .Where(groupIndex => groupIndex >= 0)
      .Distinct()
      .ToArray();
    var selectedHasPlotCurve = selectedCurveObjects.Any(o => o.Attributes.LayerIndex == plotIdx);
    var selectedIsCut = !selectedHasPlotCurve && selectedCurveObjects.Any(o => o.Attributes.LayerIndex == cut1Idx);

    var boundaryPlane = Plane.WorldXY;
    boundaryPlane.Origin = boundary.PointAtStart;
    using var inwardCandidate = linked != null || selectedHasPlotCurve ? null : OffsetClosedCover(boundary, boundaryPlane, _seamAllowance, tol, true);
    using var outwardCandidate = linked != null || selectedIsCut ? null : OffsetClosedCover(boundary, boundaryPlane, _seamAllowance, tol, false);

    // If selected boundary is the outside seam, the inside finished curve should be near inwardCandidate.
    var existingFinPieces = linked?.Finished.ToList() ?? (inwardCandidate != null
      ? FindNearCurves(doc, inwardCandidate, selIds, tol * 50.0, tol, plotIdx)
      : new List<RhinoObject>());

    // If selected boundary is the inside finished curve, the outside seam should be near outwardCandidate.
    var existingSeamPieces = linked?.Cut.ToList() ?? (outwardCandidate != null
      ? FindNearCurves(doc, outwardCandidate, selIds, tol * 50.0, tol, cut1Idx)
      : new List<RhinoObject>());

    using var joinedFin = linked != null ? null : SelectClosedCover(existingFinPieces.Select(o => (Curve)o.Geometry), tol,
      curve => IsCoverOffset(boundary, curve, boundaryPlane, _seamAllowance, tol, true));
    using var joinedSeam = linked != null ? null : SelectClosedCover(existingSeamPieces.Select(o => (Curve)o.Geometry), tol,
      curve => IsCoverOffset(boundary, curve, boundaryPlane, _seamAllowance, tol, false));

    bool reuseExistingFin = linkedFinished != null || joinedFin != null;
    if (linkedFinished != null && linkedCut != null)
    {
      finishedCrv = linkedFinished;
      seamCrv = linkedCut;
      finishedIsExisting = true;
      seamIsExisting = true;
      L($"Reused linked vSeam contours: {existingFinPieces.Count} finished and {existingSeamPieces.Count} cut objects.");
    }
    else if (joinedFin != null)
    {
      // Selected boundary is treated as the existing seam; use duplicated existing finished geometry.
      seamCrv = boundary;
      finishedCrv = joinedFin;
      finishedIsExisting = true;
      seamIsExisting = true;
    }
    else if (joinedSeam != null)
    {
      // Selected boundary is treated as the existing finished curve; use duplicated existing seam geometry.
      finishedCrv = boundary;
      seamCrv = joinedSeam;
      finishedIsExisting = true;
      seamIsExisting = true;
    }
    else if (existingFinPieces.Count > 0 || existingSeamPieces.Count > 0 ||
             selectedCurveObjects.Any(obj => vSeam.HasCopyLink(obj.Attributes)))
    {
      RhinoApp.WriteLine("vBiminiParts: could not recover the existing cut and finished outlines without changing their shape. The original seam was left unchanged.");
      return null;
    }
    else if (selectedIsCut && inwardCandidate != null)
    {
      seamCrv = boundary;
      finishedCrv = inwardCandidate;
      finishedIsExisting = false;
      seamIsExisting = true;
    }
    else if (!selectedIsCut && outwardCandidate != null)
    {
      // No existing seam was identified, so generate the missing boundary.
      finishedCrv = boundary;
      seamCrv = outwardCandidate;
      finishedIsExisting = selectedHasPlotCurve;
      seamIsExisting = false;
    }
    else
    {
      RhinoApp.WriteLine(selectedIsCut
        ? "vBiminiParts: could not form a closed finished boundary inside the selected cut outline."
        : "vBiminiParts: could not form a closed cut boundary outside the selected finished outline.");
      return null;
    }
    // Break both curves at corners → 4 open segments each
    var finSegs  = BreakAtCorners(finishedCrv, _cornerAngleDeg);
    var seamSegs = BreakAtCorners(seamCrv, _cornerAngleDeg,
      seamIsExisting && finSegs.Count == 4 ? finSegs.Select(curve => curve.PointAtStart).ToArray() : null);

    // Exclude selected inputs and existing boundary pieces from reuse/interior checks.
    var toExclude = new HashSet<Guid>(selIds);
    foreach (var o in existingFinPieces) toExclude.Add(o.Id);
    foreach (var o in existingSeamPieces) toExclude.Add(o.Id);
    var coverMaterial = NestWorkflow.ReadAssignedPartMaterial(doc, reuseExistingFin ? existingFinPieces : selectedCurveObjects);
    if (coverMaterial == null && reuseExistingFin)
      coverMaterial = NestWorkflow.ReadAssignedPartMaterial(doc, selectedCurveObjects);
    if (coverMaterial == null && seamIsExisting)
      coverMaterial = NestWorkflow.ReadAssignedPartMaterial(doc, existingSeamPieces);
    var sourceIds = CoverSourceIds(inventory, selection.Objects, toExclude, seamCrv, tol);
    return new CoverWork(finishedCrv.DuplicateCurve(), seamCrv.DuplicateCurve(), finishedIsExisting, seamIsExisting,
      finSegs, seamSegs, centroid, toExclude, sourceIds, sourceGroupIndices,
      (reuseExistingFin ? existingFinPieces : selectedCurveObjects).Select(obj => obj.Id).ToArray(),
      linked?.Cut.Where(vSeam.IsAllowanceEdge).Select(obj => ((Curve)obj.Geometry).DuplicateCurve()).ToArray() ?? [], coverMaterial);
  }

  private static bool BuildCover(RhinoDoc doc, CoverWork cover, int plotIdx, int cut1Idx, int refIdx, WidthFit widthFit, double tol,
    IReadOnlySet<Guid> allSourceIds, IReadOnlySet<Guid> allTemporaryIds, IReadOnlySet<Guid> previouslyGenerated)
  {
    var mainPicks = cover.Main;
    var secPicks = cover.Secondary;
    var finParts = cover.FinishedParts;
    var seamParts = cover.CutParts;
    var centroid = cover.Centroid;
    var excludeInterior = cover.PerimeterIds.ToHashSet();
    excludeInterior.UnionWith(allSourceIds.Where(id => !cover.SourceIds.Contains(id)));
    excludeInterior.UnionWith(allTemporaryIds.Where(id => !cover.FinishedTemporaryIds.Contains(id)));
    excludeInterior.UnionWith(previouslyGenerated);
    if (cover.CenterGuide is {} guide) excludeInterior.Add(guide.Id);
    var centerPoints = GetCoverCenterPoints(finParts, mainPicks, secPicks, cover.CenterGuide?.Axis, tol, out var oppositeCenter);
    double centerTolerance = Math.Max(tol, CoverCenterSpanToleranceInches * widthFit.UnitsPerInch);
    Line? centerAxis = cover.CenterGuide?.Axis ?? (centerPoints.Count == 2 && centerPoints[0].DistanceTo(centerPoints[1]) > 2 * centerTolerance
      ? new Line(centerPoints[0], centerPoints[1]) : null);
    bool existingCenterLine = cover.CenterGuide != null;
    if (!existingCenterLine && centerPoints.Count == 2)
    {
      foreach (var obj in doc.Objects.GetObjectList(ObjectType.Curve))
      {
        if (obj.Geometry is not Curve curve || MatchingNotches.HasMetadata(obj.Attributes) || IsPocketBoundary(obj.Attributes) ||
            NestWorkflow.IsGrainMarker(doc, obj.Attributes) ||
            !SpansCoverCenters(curve, centerPoints[0], centerPoints[1], centerTolerance))
          continue;
        if (excludeInterior.Add(obj.Id))
          L($"  excluded source center guide {obj.Id}");
        existingCenterLine = true;
      }
    }

    // ── Stage 4: Facing parts (FacingP = port/left, FacingS = stbd/right) ───

    var coverMaterial = cover.Material;
    int facings = BuildFacingParts(doc, seamParts, finParts, cover.InsetGuides, centroid, cut1Idx, excludeInterior,
      cover.FinishedTemporaryIds, tol, widthFit, coverMaterial);
    if (mainPicks.Count == 0 && secPicks.Count == 0)
    {
      if (facings == 0)
      {
        RhinoApp.WriteLine("vBiminiParts: no side facings could be built from the cover boundary.");
        return false;
      }
      RhinoApp.WriteLine($"vBiminiParts: created {CountText.Format(facings, "side facing")} without pockets.");
    }

    // ── Stage 5: Main pocket geometry ───────────────────────────────────────

    // excludeInterior already contains seamIds (covers all global seam curves incl. Left/Right).
    // finIds are NOT excluded so finished-edge segments inside the pocket outline are collected.
    var pocketExclude = new HashSet<Guid>(excludeInterior);
    L($"pocketExclude: {pocketExclude.Count} ids (selIds + seamIds; finIds not excluded)");

    if (mainPicks.Count > 0)
      cover.BuiltMain = BuildMainPocket(doc, mainPicks, seamParts, finParts, centroid, cut1Idx, tol, pocketExclude, widthFit, coverMaterial,
        cover.MainPocketLengths, cover.SourceGroups, centerAxis, centerTolerance);

    // ── Stage 6: Secondary pocket geometry ──────────────────────────────────────

    var sourceFoldMarks = new List<SecondaryFoldMark>();
    if (secPicks.Count > 0 && cover.SecondaryLength is {} secondaryPocketLength)
      cover.BuiltSecondary = BuildSecondaryPockets(doc, secPicks, mainPicks, secondaryPocketLength,
        seamParts, finParts, centroid, cut1Idx, tol, pocketExclude, widthFit, coverMaterial, sourceFoldMarks,
        cover.SourceGroups, centerAxis, centerTolerance);

    // ── Stage 6.5: Collect all pocket center points; draw single center line ──
    {
      if (oppositeCenter is {} point)
        EnsureCoverReferencePoint(doc, point, refIdx, cover.SourceGroups, tol, PocketCenterReferenceKey);
      if (centerPoints.Count == 2 && !existingCenterLine)
      {
        using var centerLine = MakeAttr(refIdx, cover.SourceGroups);
        centerLine.SetUserString(PocketCenterReferenceKey, "1");
        doc.Objects.AddLine(centerPoints[0], centerPoints[1], centerLine);
      }
    }

    // ── Stage 7: Extra rectangle for 1-1/2" pipe ────────────────────────────

    if (_extraRect != null && mainPicks.Count > 0)
      BuildExtraRect(doc, mainPicks, seamParts, centroid, cut1Idx, _extraRect, tol,
                     cover.SourceGroups);

    // Add permanent boundaries only if the command generated them. Existing document curves stay untouched.
    Guid generatedFinishedId = Guid.Empty;
    var excludeBoundaryReuse = cover.PerimeterIds.Concat(allTemporaryIds).ToHashSet();
    if (!cover.FinishedIsExisting)
    {
      using var attributes = MakeAttr(plotIdx, cover.SourceGroups);
      generatedFinishedId = FindOrAddCurve(doc, cover.Finished, plotIdx, attributes, excludeBoundaryReuse, doc.ModelAbsoluteTolerance);
    }

    if (!cover.CutIsExisting)
    {
      using var attributes = MakeAttr(cut1Idx, cover.SourceGroups);
      FindOrAddCurve(doc, cover.Cut, cut1Idx, attributes, excludeBoundaryReuse, doc.ModelAbsoluteTolerance);
    }

    if (sourceFoldMarks.Count > 0)
    {
      var finishedIds = generatedFinishedId != Guid.Empty ? new[] { generatedFinishedId } :
        cover.FinishedIds;
      AddSecondaryFoldMarks(doc, sourceFoldMarks, finishedIds, cover.SourceGroups, centroid, refIdx, tol, widthFit.UnitsPerInch);
    }

    return true;
  }

  private sealed record CoverSelection(RhinoObject[] Objects, Curve? Outline);
  private sealed class CoverWork(Curve finished, Curve cut, bool finishedIsExisting, bool cutIsExisting,
    List<Curve> finishedSegments, List<Curve> cutSegments, Point3d centroid, HashSet<Guid> perimeterIds,
    HashSet<Guid> sourceIds, int[] sourceGroups, Guid[] finishedIds, Curve[] insetGuides,
    NestWorkflow.PartMaterialAssignment? material) : IDisposable
  {
    internal Curve Finished { get; } = finished;
    internal Curve Cut { get; } = cut;
    internal bool FinishedIsExisting { get; } = finishedIsExisting;
    internal bool CutIsExisting { get; } = cutIsExisting;
    internal List<Curve> FinishedSegments { get; } = finishedSegments;
    internal List<Curve> CutSegments { get; } = cutSegments;
    internal Parts FinishedParts { get; } = Classify(finishedSegments, centroid);
    internal Parts CutParts { get; } = Classify(cutSegments, centroid);
    internal Point3d Centroid { get; } = centroid;
    internal HashSet<Guid> PerimeterIds { get; } = perimeterIds;
    internal HashSet<Guid> SourceIds { get; } = sourceIds;
    internal int[] SourceGroups { get; } = sourceGroups;
    internal Guid[] FinishedIds { get; } = finishedIds;
    internal Curve[] InsetGuides { get; } = insetGuides;
    internal NestWorkflow.PartMaterialAssignment? Material { get; } = material;
    internal HashSet<Guid> TemporaryIds { get; } = [];
    internal HashSet<Guid> FinishedTemporaryIds { get; } = [];
    internal HashSet<Guid> OutputIds { get; } = [];
    internal List<(Curve Curve, Point3d Center)> Main { get; } = [];
    internal List<(Curve Curve, Point3d Center)> Secondary { get; } = [];
    internal CenterGuide? CenterGuide { get; set; }
    internal double? SecondaryLength { get; set; }
    internal int BuiltMain { get; set; }
    internal int BuiltSecondary { get; set; }
    internal List<(double Inner,double Outer)> MainPocketLengths {get;}=[];
    public void Dispose()
    {
      Finished.Dispose(); Cut.Dispose();
      foreach (var curve in FinishedSegments.Concat(CutSegments).Concat(InsetGuides)) curve.Dispose();
    }
  }

  private static List<CoverSelection> CaptureCoverSections(RhinoDoc doc, RhinoObject[] selected, double tolerance)
  {
    var curves = selected.Where(obj => obj.Geometry is Curve).ToArray();
    if (vSeam.ReadCoverAllowanceBoundaries(doc, curves, allowPartDetails: true).Length == 1)
      return [new(selected, null)];
    using var single = JoinExactCover(curves.Select(obj => (Curve)obj.Geometry), tolerance);
    if (single != null) return [new(selected, null)];

    // Resolve the selected closed regions together so ungrouped chains and grouped covers can be mixed.
    var byId = selected.ToDictionary(obj => obj.Id);
    var parts = PlanarPartSelection.CaptureGroup(doc, byId.Keys.ToArray(), tolerance);
    if (parts.Count == 0) parts = PlanarPartSelection.Capture(doc, byId.Keys.ToArray(), tolerance, requirePlanarDetails: false);
    try
    {
      return parts.Select(part => new CoverSelection(part.Items.Select(item => byId[item.Id]).ToArray(), part.Outline.DuplicateCurve())).ToList();
    }
    finally
    {
      foreach (var part in parts) part.Dispose();
    }
  }

  private static Curve? ReadCoverPerimeter(RhinoDoc doc, List<RhinoObject> selected,
    HashSet<Guid> selectedIds, Curve? outline, double tolerance)
  {
    if (outline == null) return null;
    var edges = selected.Where(obj => obj.Geometry is Curve curve && !MatchingNotches.HasMetadata(obj.Attributes) &&
      PlanarPartSelection.Coincident(curve, outline, tolerance)).ToList();
    var whole = edges.Where(obj => obj.Geometry is Curve { IsClosed: true }).ToList();
    if (whole.Count == 1) edges = whole;
    using var perimeter = JoinExactCover(edges.Select(obj => (Curve)obj.Geometry), tolerance);
    if (perimeter == null) return null;
    selected.Clear();
    selected.AddRange(edges);
    selectedIds.IntersectWith(edges.Select(obj => obj.Id));
    return perimeter.DuplicateCurve();
  }

  private static List<Point3d> GetCoverCenterPoints(Parts finished,
    List<(Curve Curve, Point3d Center)> main, List<(Curve Curve, Point3d Center)> secondary,
    Line? guide, double tolerance, out Point3d? opposite)
  {
    opposite = null;
    var points = new List<Point3d>();
    foreach (var (curve, center) in main.Concat(secondary))
    {
      var edge = ClosestOf(curve, finished.Top, finished.Bottom, finished.Left, finished.Right);
      if (edge == null || !edge.ClosestPoint(center, out var parameter)) continue;
      points.Add(edge.PointAt(parameter));
      if (main.Count + secondary.Count != 1) continue;

      var other = ReferenceEquals(edge, finished.Top) ? finished.Bottom
                : ReferenceEquals(edge, finished.Bottom) ? finished.Top
                : ReferenceEquals(edge, finished.Left) ? finished.Right : finished.Left;
      if (other != null)
      {
        int side = ReferenceEquals(other, finished.Top) ? 0 : ReferenceEquals(other, finished.Bottom) ? 1 : -1;
        opposite = guide is {} line && side >= 0 ? CenterOnGuide(other, line, side, tolerance) : null;
        opposite ??= other.PointAtNormalizedLength(0.5);
        points.Add(opposite.Value);
      }
    }
    if (points.Count == 2)
    {
      var delta = points[1] - points[0];
      if ((Math.Abs(delta.X) >= Math.Abs(delta.Y) ? delta.X : delta.Y) < 0)
        (points[0], points[1]) = (points[1], points[0]);
    }
    return points;
  }

  private static bool SpansCoverCenters(Curve curve, Point3d first, Point3d second, double tolerance) =>
    first.DistanceTo(second) > 2 * tolerance && curve.IsLinear(tolerance) &&
    curve.ClosestPoint(first, out var a) && first.DistanceTo(curve.PointAt(a)) <= tolerance &&
    curve.ClosestPoint(second, out var b) && second.DistanceTo(curve.PointAt(b)) <= tolerance;
  private static void RemoveTemporarySegments(RhinoDoc doc, IEnumerable<Guid> ids)
  {
    foreach (var id in ids)
      if (doc.Objects.FindId(id) is { IsDeleted: false }) doc.Objects.Delete(id, true);
  }

  private static HashSet<Guid> CoverSourceIds(IReadOnlyList<RhinoObject> inventory,
    IReadOnlyList<RhinoObject> selected, HashSet<Guid> perimeter, Curve cut, double tolerance)
  {
    var result = perimeter.Concat(selected.Select(obj => obj.Id)).ToHashSet();
    if (!cut.TryGetPlane(out var plane, tolerance)) return result;
    var extent = cut.GetBoundingBox(plane);
    extent.Inflate(tolerance);
    // Loose boundary picks still own contained details, including the center guide and notch labels.
    foreach (var obj in inventory)
    {
      if (result.Contains(obj.Id) || obj.IsHidden || obj.Attributes.GetUserString(PocketDataKey) is not null &&
          obj.Attributes.GetUserString(PocketCenterReferenceKey) == null && obj.Attributes.GetUserString(PocketSourceMarkKey) == null)
        continue;
      var geometry = obj.Geometry;
      if (!PlanarPartSelection.Supported(geometry)) continue;
      if (IsCoverNotchMember(obj, perimeter))
      { result.Add(obj.Id); continue; }
      var bounds = geometry.GetBoundingBox(plane);
      if (!bounds.IsValid || !extent.Contains(bounds)) continue;
      var sample = PlanarPartSelection.RepresentativePoint(geometry);
      if (sample.IsValid && cut.Contains(sample, plane, tolerance) is PointContainment.Inside or PointContainment.Coincident)
        result.Add(obj.Id);
    }
    return result;
  }

  private static bool IsCoverNotchMember(RhinoObject obj, IReadOnlySet<Guid> perimeter)
  {
    if (!Guid.TryParse(MatchingNotches.CopyMemberIdentity(obj.Attributes), out var member) || member != obj.Id)
      return false;
    var references = MatchingNotches.ReferenceIds(obj.Attributes);
    if (references.Length == 0 && Guid.TryParse(obj.Attributes.GetUserString(MatchingNotches.Prefix + "curve_id"), out var source))
      references = [source];
    return references.Length > 0 && references.All(perimeter.Contains);
  }

  // ── Pocket curve picker ─────────────────────────────────────────────────────

  // snapTol: how close a GetPoint click must be to a candidate seam to count as "on" it.
  private const double PickSnapTol = 1.0; // Endpoint classification tolerance in model units; greater than zero.

  private sealed record PocketCandidate(CoverWork Cover, int Side, Curve Curve, Guid Id, bool Finished);
  private enum SecondaryBulge { Inward, Outward, Neither }
  private sealed record SecondaryEdgeProfile(double Chord, double Length, Point2d[] Samples, SecondaryBulge Bulge);
  private sealed record SecondaryMarker(string Id, string Part, string MatePart)
  {
    internal bool Matches(SecondaryMarker other) => Id == other.Id && Part == other.MatePart && MatePart == other.Part;
  }
  private sealed record SecondaryEdge(PocketCandidate Pick, SecondaryEdgeProfile Profile)
  {
    internal HashSet<SecondaryMarker> Markers { get; } = [];
  }
  private sealed record SecondaryMate(SecondaryEdge Edge, bool Reversed, double Error, double Separation);

  private static IEnumerable<PocketCandidate> AddPocketPickerCurves(RhinoDoc doc, CoverWork cover, int plotIdx, int cutIdx)
  {
    foreach (bool finished in new[] { true, false })
    {
      var segments = finished ? cover.FinishedSegments : cover.CutSegments;
      var parts = finished ? cover.FinishedParts : cover.CutParts;
      using var attributes = MakeAttr(finished ? plotIdx : cutIdx);
      foreach (var segment in segments)
      {
        var id = doc.Objects.AddCurve(segment, attributes);
        if (id != Guid.Empty)
        {
          cover.TemporaryIds.Add(id);
          if (finished) cover.FinishedTemporaryIds.Add(id);
        }
        if (ReferenceEquals(segment, parts.Top)) yield return new PocketCandidate(cover, 0, segment, id, finished);
        else if (ReferenceEquals(segment, parts.Bottom)) yield return new PocketCandidate(cover, 1, segment, id, finished);
      }
    }
  }

  private static bool PickPocketCurves(string prompt, RhinoDoc doc, PocketCandidate[] candidates, IReadOnlyList<RhinoObject> inventory,
    WidthOptions widthOptions, HashSet<(CoverWork Cover, int Side)> usedSides, bool secondary, double tolerance)
  {
    var secondaryEdges = secondary ? candidates.GroupBy(candidate => (candidate.Cover, candidate.Side))
      .Select(group => group.OrderByDescending(candidate => candidate.Finished).First())
      .Select(pick => (Pick: pick, Profile: ReadSecondaryEdgeProfile(pick.Curve, pick.Cover.Centroid, tolerance)))
      .Where(entry => entry.Profile != null)
      .ToDictionary(entry => (entry.Pick.Cover, entry.Pick.Side), entry => new SecondaryEdge(entry.Pick, entry.Profile!)) : null;
    double unitsPerInch = secondary ? widthOptions.ForDocument(doc).UnitsPerInch : 0;
    if (secondaryEdges != null)
      AssignSecondaryMarkers(secondaryEdges.Values, inventory, Math.Max(tolerance, SecondaryMarkerSnapInches * unitsPerInch), tolerance);
    bool IsAvailable(PocketCandidate candidate) => !usedSides.Contains((candidate.Cover, candidate.Side));
    bool HasOutwardEdge() => secondaryEdges!.Values.Any(edge => edge.Profile.Bulge == SecondaryBulge.Outward && IsAvailable(edge.Pick));
    if (secondary && candidates.Any(IsAvailable) && !HasOutwardEdge())
      RhinoApp.WriteLine("vBiminiParts: no remaining outward-bulging edges for secondary pockets.");
    using var gp = new GetPoint();
    gp.EnableTransparentCommands(true);
    gp.SetCommandPrompt($"{prompt}. Press Enter when done, Esc to cancel");
    gp.AcceptNothing(true);
    widthOptions.AddTo(gp);
    while (secondary ? HasOutwardEdge() : candidates.Any(IsAvailable))
    {
      var result = gp.Get();
      if (result == GetResult.Option)
      {
        widthOptions.Save();
        continue;
      }
      if (result == GetResult.Nothing) break;
      if (result != GetResult.Point) return false;
      var point = gp.Point();
      PocketCandidate? best = null;
      double nearest = PickSnapTol;
      double parameter = 0;
      foreach (var candidate in candidates)
      {
        if (!candidate.Curve.ClosestPoint(point, out double t)) continue;
        double distance = point.DistanceTo(candidate.Curve.PointAt(t));
        if (distance > nearest || (best != null && distance == nearest)) continue;
        best = candidate; nearest = distance; parameter = t;
      }
      if (best == null)
      {
        RhinoApp.WriteLine("Click on a top or bottom seam or finished edge.");
        continue;
      }
      if (secondaryEdges != null)
      {
        if (!secondaryEdges.TryGetValue((best.Cover, best.Side), out var edge) || edge.Profile.Bulge == SecondaryBulge.Neither)
        {
          RhinoApp.WriteLine("vBiminiParts: secondary pockets need an outward-bulging edge.");
          continue;
        }
        if (edge.Profile.Bulge == SecondaryBulge.Inward)
        {
          var mate = FindSecondaryMate(edge, secondaryEdges.Values, unitsPerInch, tolerance, out bool ambiguous);
          if (mate == null)
          {
            RhinoApp.WriteLine(ambiguous ? "vBiminiParts: more than one outward edge matches this edge; pick the desired edge directly."
              : "vBiminiParts: no matching outward edge on another selected section. Pick an outward-bulging edge.");
            L($"Secondary pocket redirect failed; groups={string.Join(",", edge.Pick.Cover.SourceGroups)}, side={edge.Pick.Side}, " +
              $"finished length={edge.Profile.Length:G6}, markers={string.Join(",", edge.Markers.Select(marker => marker.Id))}, ambiguous={ambiguous}");
            continue;
          }
          if (!IsAvailable(mate.Edge.Pick))
          {
            RhinoApp.WriteLine("vBiminiParts: the matching outward edge already has a pocket selection.");
            continue;
          }
          if (!TryTransferSecondaryStation(edge, best.Curve.PointAt(parameter), mate, out parameter))
          {
            RhinoApp.WriteLine("vBiminiParts: could not transfer that pocket center. Pick the outward edge directly.");
            continue;
          }
          best = mate.Edge.Pick;
          RhinoApp.WriteLine("vBiminiParts: using the matching outward edge on the other section.");
          L($"Secondary pocket redirected from inward edge {edge.Pick.Id} to outward edge {best.Id}; shape error={mate.Error:G6}");
        }
      }
      if (!usedSides.Add((best.Cover, best.Side)))
      {
        RhinoApp.WriteLine("That side already has a pocket selection.");
        continue;
      }
      var center = PocketCenterAtPick(best.Curve, parameter, best.Cover.CenterGuide?.Axis, best.Side, tolerance);
      (secondary ? best.Cover.Secondary : best.Cover.Main).Add((best.Curve, center));
      if (best.Id != Guid.Empty) doc.Objects.Select(best.Id, true);
      doc.Views.Redraw();
    }
    return true;
  }

  private static void AssignSecondaryMarkers(IEnumerable<SecondaryEdge> edges, IReadOnlyList<RhinoObject> inventory,
    double snap, double tolerance)
  {
    var byGroup = edges.SelectMany(edge => edge.Pick.Cover.SourceGroups.Select(group => (Group: group, Edge: edge)))
      .ToLookup(entry => entry.Group, entry => entry.Edge);
    foreach (var obj in inventory)
    {
      if (obj.Geometry is not TextDot dot || obj.Attributes.Name != vMatch.EdgeMateName || obj.Attributes.GetGroupList() is not {} groups)
        continue;
      var id = obj.Attributes.GetUserString(vMatch.EdgeMateIdKey);
      var part = obj.Attributes.GetUserString(vMatch.EdgePartNumKey);
      var mate = obj.Attributes.GetUserString(vMatch.EdgeMatePartNumKey);
      if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(part) || string.IsNullOrEmpty(mate)) continue;
      var nearest = groups.SelectMany(group => byGroup[group]).Distinct()
        .Select(edge => (Edge: edge, Distance: edge.Pick.Curve.ClosestPoint(dot.Point, out double t)
          ? dot.Point.DistanceTo(edge.Pick.Curve.PointAt(t)) : double.PositiveInfinity))
        .Where(entry => entry.Distance <= snap).OrderBy(entry => entry.Distance).Take(2).ToArray();
      if (nearest.Length == 0 || (nearest.Length == 2 && nearest[1].Distance - nearest[0].Distance <= tolerance)) continue;
      nearest[0].Edge.Markers.Add(new(id, part, mate));
    }
  }

  private static SecondaryEdgeProfile? ReadSecondaryEdgeProfile(Curve edge, Point3d interior, double tolerance)
  {
    var start = edge.PointAtStart;
    var chord = edge.PointAtEnd - start;
    double chordLength = chord.Length;
    if (chordLength <= tolerance || !chord.Unitize()) return null;
    var outward = Vector3d.CrossProduct(Vector3d.ZAxis, chord);
    if (!outward.Unitize()) return null;
    double interiorSide = (interior - start) * outward;
    if (Math.Abs(interiorSide) <= tolerance) return null;
    if (interiorSide > 0) outward = -outward;
    var samples = new Point2d[SecondaryEdgeSamples];
    for (int i = 0; i < samples.Length; i++)
    {
      var point = edge.PointAtNormalizedLength((double)i / (samples.Length - 1));
      if (!point.IsValid) return null;
      var delta = point - start;
      samples[i] = new Point2d(delta * chord, delta * outward);
    }
    double above = samples.Max(point => point.Y), below = samples.Min(point => point.Y);
    var bulge = above > tolerance && below >= -tolerance ? SecondaryBulge.Outward :
      below < -tolerance && above <= tolerance ? SecondaryBulge.Inward : SecondaryBulge.Neither;
    double length = edge.GetLength();
    return length > tolerance && double.IsFinite(length) ? new(chordLength, length, samples, bulge) : null;
  }

  private static SecondaryMate? FindSecondaryMate(SecondaryEdge source, IEnumerable<SecondaryEdge> candidates,
    double unitsPerInch, double tolerance, out bool ambiguous)
  {
    ambiguous = false;
    var otherEdges = candidates.Where(edge => !ReferenceEquals(source.Pick.Cover, edge.Pick.Cover)).ToArray();
    var linked = source.Markers.Count == 0 ? [] : otherEdges
      .Where(edge => edge.Markers.Any(marker => source.Markers.Any(marker.Matches))).ToArray();
    if (linked.Length > 0)
    {
      var outward = linked.Where(edge => edge.Profile.Bulge == SecondaryBulge.Outward).Take(2).ToArray();
      ambiguous = outward.Length > 1;
      return outward.Length == 1 ? Compare(outward[0]) : null;
    }

    var matched = new List<SecondaryMate>();
    var unrolled = new List<SecondaryMate>();
    var from = source.Profile;
    double limit = Math.Max(Math.Max(tolerance, SecondaryMatchToleranceInches * unitsPerInch), from.Chord * SecondaryMatchRelativeTolerance);
    double lengthFloor = Math.Max(tolerance, SecondaryUnrollLengthToleranceInches * unitsPerInch);
    foreach (var candidate in otherEdges)
    {
      if (candidate.Profile.Bulge != SecondaryBulge.Outward || (source.Markers.Count > 0 && candidate.Markers.Count > 0)) continue;
      var to = candidate.Profile;
      double lengthError = Math.Abs(from.Length - to.Length);
      double lengthLimit = Math.Max(lengthFloor, Math.Max(from.Length, to.Length) * SecondaryUnrollLengthRelativeTolerance);
      double shapeLimit = Math.Max(limit, Math.Max(from.Chord, to.Chord) * SecondaryUnrollShapeRelativeTolerance);
      double chordError = Math.Abs(from.Chord - to.Chord);
      if (lengthError > Math.Max(limit, lengthLimit) || chordError > shapeLimit) continue;
      var match = Compare(candidate);
      if (match.Error <= limit) matched.Add(match);
      else if (lengthError <= lengthLimit && match.Error <= shapeLimit) unrolled.Add(match);
    }
    if (matched.Count == 0) matched = unrolled;
    if (matched.Count == 0) return null;
    double smallestError = matched.Min(mate => mate.Error);
    var closest = matched.Where(mate => mate.Error <= smallestError + tolerance).OrderBy(mate => mate.Separation).Take(2).ToArray();
    ambiguous = closest.Length > 1 && closest[1].Separation - closest[0].Separation <= tolerance;
    return ambiguous ? null : closest[0];

    SecondaryMate Compare(SecondaryEdge candidate)
    {
      var from = source.Profile;
      var to = candidate.Profile;
      double forward = SecondaryProfileError(from, to, false), backward = SecondaryProfileError(from, to, true);
      var a = source.Pick.Curve;
      var b = candidate.Pick.Curve;
      // Symmetric profiles use the drawn directions to resolve the station.
      bool reversed = Math.Abs(forward - backward) <= tolerance
        ? (a.PointAtEnd - a.PointAtStart) * (b.PointAtEnd - b.PointAtStart) < 0 : backward < forward;
      double error = Math.Max(Math.Max(Math.Abs(from.Chord - to.Chord), Math.Abs(from.Length - to.Length)), reversed ? backward : forward);
      return new(candidate, reversed, error, a.PointAtNormalizedLength(0.5).DistanceTo(b.PointAtNormalizedLength(0.5)));
    }
  }

  private static double SecondaryProfileError(SecondaryEdgeProfile source, SecondaryEdgeProfile target, bool reversed)
  {
    double maxSquared = 0;
    for (int index = 0; index < source.Samples.Length; index++)
    {
      var a = source.Samples[index];
      var b = target.Samples[reversed ? target.Samples.Length - 1 - index : index];
      double x = a.X - (reversed ? target.Chord - b.X : b.X), y = a.Y + b.Y;
      maxSquared = Math.Max(maxSquared, x * x + y * y);
    }
    return Math.Sqrt(maxSquared);
  }

  private static bool TryTransferSecondaryStation(SecondaryEdge source, Point3d picked, SecondaryMate mate, out double parameter)
  {
    parameter = 0;
    var curve = source.Pick.Curve;
    if (!curve.ClosestPoint(picked, out var at)) return false;
    double fraction = at <= curve.Domain.Min ? 0 : at >= curve.Domain.Max ? 1 :
      Math.Clamp(curve.GetLength(new Interval(curve.Domain.Min, at)) / source.Profile.Length, 0, 1);
    return mate.Edge.Pick.Curve.NormalizedLengthParameter(mate.Reversed ? 1 - fraction : fraction, out parameter);
  }

  private sealed record CenterGuide(Guid Id, Line Axis);

  private static CenterGuide? FindCoverCenterGuide(RhinoDoc doc, CoverWork cover, IReadOnlyList<RhinoObject> inventory, double tolerance)
  {
    if (cover.FinishedParts.Top is not {} top || cover.FinishedParts.Bottom is not {} bottom) return null;
    double bestScore = double.PositiveInfinity;
    CenterGuide? best = null;
    var bounds = cover.Cut.GetBoundingBox(false);
    foreach (var obj in inventory)
    {
      if (obj.IsHidden || obj.Geometry is not Curve curve || curve.IsClosed || IsPocketBoundary(obj.Attributes) ||
          !PocketBoundsMeet(bounds, curve.GetBoundingBox(false), tolerance) || !curve.IsLinear(tolerance) ||
          MatchingNotches.HasMetadata(obj.Attributes) || NestWorkflow.IsGrainMarker(doc, obj.Attributes)) continue;
      var line = new Line(curve.PointAtStart, curve.PointAtEnd);
      if (TryEitherBoundary(line, out double score) && score < bestScore)
      { best = new(obj.Id, line); bestScore = score; }
      var reverse = new Line(line.To, line.From);
      if (TryEitherBoundary(reverse, out score) && score < bestScore)
      { best = new(obj.Id, reverse); bestScore = score; }
    }
    return best;

    bool TryEitherBoundary(Line line, out double score)
    {
      score = double.PositiveInfinity;
      var cutTop = cover.CutParts.Top;
      var cutBottom = cover.CutParts.Bottom;
      foreach (var (first, second) in new[] { (top,bottom), (cutTop,bottom), (top,cutBottom), (cutTop,cutBottom) })
        if (first != null && second != null && TryCenterGuide(line, first, second, tolerance, out double candidate))
          score = Math.Min(score, candidate);
      return double.IsFinite(score);
    }
  }

  private static bool TryCenterGuide(Line line, Curve top, Curve bottom, double tolerance, out double score)
  {
    score = double.PositiveInfinity;
    if (line.Length <= 2 * tolerance || !TryEnd(top, line.From, out double a) || !TryEnd(bottom, line.To, out double b)) return false;
    if ((bottom.PointAt(b) - top.PointAt(a)) * line.UnitTangent <= 2 * tolerance) return false;
    static double Offset(Curve edge, double t)
    {
      double length = edge.GetLength();
      return length > 0 ? Math.Abs(edge.GetLength(new Interval(edge.Domain.Min, t)) / length - 0.5) : 1;
    }
    var (first, second) = (Offset(top, a), Offset(bottom, b));
    if (first > CoverCenterGuideRange || second > CoverCenterGuideRange) return false;
    score = first + second;
    return true;

    bool TryEnd(Curve edge, Point3d end, out double parameter)
    {
      if (!edge.ClosestPoint(end, out parameter)) return false;
      double distance = edge.PointAt(parameter).DistanceTo(end);
      if (distance <= tolerance) return true;
      double limit = line.Length * CoverCenterGuideEndSlack + tolerance;
      if (distance > limit) return false;
      using var hits = Intersection.CurveLine(edge, line, tolerance, tolerance);
      var contact = hits?.Where(hit => hit.IsPoint).MinBy(hit => hit.PointA.DistanceToSquared(end));
      if (contact == null || contact.PointA.DistanceTo(end) > limit) return false;
      parameter = contact.ParameterA;
      return true;
    }
  }

  private static Point3d PocketCenterAtPick(Curve edge, double pickedParameter, Line? guide, int side, double tolerance) =>
    (guide is {} line ? CenterOnGuide(edge, line, side, tolerance) : null) ?? edge.PointAt(pickedParameter);

  private static Point3d? CenterOnGuide(Curve edge, Line line, int side, double tolerance)
  {
    var endpoint = side == 0 ? line.From : line.To;
    if (!edge.ClosestPoint(endpoint, out double projected)) return null;
    var fallback = edge.PointAt(projected);
    var direction = line.UnitTangent;
    double extension = edge.GetLength() + fallback.DistanceTo(endpoint) + tolerance;
    using var reference = new LineCurve(line.From - direction * extension, line.To + direction * extension);
    var hits = Intersection.CurveCurve(edge, reference, tolerance, tolerance);
    return hits?.Where(hit => hit.IsPoint).OrderBy(hit => hit.PointA.DistanceTo(endpoint)).FirstOrDefault()?.PointA ?? fallback;
  }

  private static double[] DownwardSectionOffsets(IReadOnlyList<BoundingBox> footprints, double clearance)
  {
    var offsets = new double[footprints.Count];
    for (int index = 1; index < footprints.Count; index++)
    {
      var current = footprints[index];
      double move = 0;
      // A downward shift can encounter another section that was clear at the original position.
      bool collided;
      do
      {
        collided = false;
        for (int previous = 0; previous < index; previous++)
        {
          var upper = footprints[previous];
          double horizontal = Math.Min(current.Max.X, upper.Max.X) - Math.Max(current.Min.X, upper.Min.X);
          double topLimit = upper.Min.Y + offsets[previous] - clearance;
          if (horizontal <= -clearance || current.Min.Y + move >= upper.Max.Y + offsets[previous] + clearance ||
              move <= topLimit - current.Max.Y) continue;
          move = topLimit - current.Max.Y;
          collided = true;
        }
      }
      while (collided);
      offsets[index] = move;
    }
    return offsets;
  }

  private sealed class SectionMove(RhinoObject source, Transform translation, IReadOnlyDictionary<string, string> pocketKeys) : IDisposable
  {
    internal Guid Id { get; } = source.Id;
    internal GeometryBase Geometry { get; } = source.Geometry.Duplicate();
    internal ObjectAttributes Attributes { get; } = source.Attributes.Duplicate();
    internal GeometryBase OriginalGeometry { get; } = source.Geometry.Duplicate();
    internal ObjectAttributes OriginalAttributes { get; } = source.Attributes.Duplicate();
    internal bool Replaced { get; set; }
    internal bool Prepare()
    {
      if (!Geometry.Transform(translation) || !Geometry.IsValid) return false;
      MatchingNotches.TransformMetadata(Attributes, translation);
      if (Attributes.GetUserString(PocketDataKey) is {} old && pocketKeys.TryGetValue(old, out var shifted))
        Attributes.SetUserString(PocketDataKey, shifted);
      return true;
    }
    public void Dispose() { Geometry.Dispose(); Attributes.Dispose(); OriginalGeometry.Dispose(); OriginalAttributes.Dispose(); }
  }

  private static void SpaceCoverSectionsDown(RhinoDoc doc, IReadOnlyList<CoverWork> covers, double clearance)
  {
    var layerVisibility = new Dictionary<int, bool>();
    bool HiddenForSpacing(RhinoObject obj)
    {
      if (obj.IsHidden || !obj.Visible) return true;
      int layerIndex = obj.Attributes.LayerIndex;
      if (!layerVisibility.TryGetValue(layerIndex, out bool off))
        layerVisibility.Add(layerIndex, off = IsSectionLayerOff(doc, layerIndex));
      return off;
    }

    // Layer-off members can still be normal-mode objects, including unrolled surfaces and labels.
    var hidden = doc.Objects.GetObjectList(new ObjectEnumeratorSettings
    {
      ActiveObjects = true, ReferenceObjects = false, NormalObjects = true, LockedObjects = true,
      HiddenObjects = true, DeletedObjects = false, IdefObjects = false
    }).Where(obj => !obj.IsDeleted && HiddenForSpacing(obj) && obj.Attributes.GetUserString(NestWorkflow.MetadataPrefix + "session") == null).ToArray();
    var hiddenByGroup = hidden.SelectMany(obj => (obj.Attributes.GetGroupList() ?? []).Select(group => (Group: group, Object: obj)))
      .ToLookup(member => member.Group, member => member.Object.Id);
    var hiddenNotches = hidden.Where(obj => MatchingNotches.HasMetadata(obj.Attributes)).ToArray();
    IEnumerable<int> MoveGroups(CoverWork cover) => cover.SourceGroups.Concat(cover.PerimeterIds
      .SelectMany(id => doc.Objects.FindId(id)?.Attributes.GetGroupList() ?? [])).Distinct();
    var sections = covers.OrderByDescending(cover => cover.Centroid.Y).ThenBy(cover => cover.Centroid.X)
      .Select(cover => new { Cover = cover, Members = cover.SourceIds.Concat(cover.OutputIds)
        .Concat(MoveGroups(cover).SelectMany(group => hiddenByGroup[group]))
        .Concat(hiddenNotches.Where(obj => IsCoverNotchMember(obj, cover.PerimeterIds)).Select(obj => obj.Id))
        .Concat(PocketEdges(cover).SelectMany(key => (doc.Objects.FindByUserString(PocketDataKey, key.Value, true) ?? [])
          .Where(obj => obj.Attributes.GetUserString(NestWorkflow.MetadataPrefix + "session") == null).Select(obj => obj.Id)))
        .Distinct().Select(doc.Objects.FindId).Where(obj => obj is { IsDeleted: false }).OfType<RhinoObject>().ToArray() }).ToArray();
    var footprints = sections.Select(section =>
    {
      var bounds = section.Cover.Cut.GetBoundingBox(true);
      foreach (var member in section.Members)
        if (!HiddenForSpacing(member)) bounds.Union(member.Geometry.GetBoundingBox(true));
      return bounds;
    }).ToArray();
    var offsets = DownwardSectionOffsets(footprints, clearance);
    if (offsets.All(offset => offset == 0)) return;
    var shared = sections.SelectMany(section => section.Members).GroupBy(obj => obj.Id)
      .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
    var changes = new List<SectionMove>();
    try
    {
      for (int i = 0; i < sections.Length; i++)
      {
        if (offsets[i] == 0) continue;
        var section = sections[i];
        if (section.Members.Any(obj => shared.Contains(obj.Id) || !CanMoveSectionMember(doc, obj, HiddenForSpacing(obj))))
          throw new InvalidOperationException("a section has shared, locked, or unavailable geometry");
        L($"Section spacing: offset={offsets[i]:G6}, members={section.Members.Length}, hidden={section.Members.Count(HiddenForSpacing)}.");
        var translation = Transform.Translation(0, offsets[i], 0);
        var keys = PocketEdges(section.Cover).ToDictionary(key => key.Value, key => PocketKeyAt(translation * key.Center, key.Secondary));
        var replacements = new Dictionary<Guid, (GeometryBase Geometry, ObjectAttributes Attributes)>();
        foreach (var obj in section.Members)
        {
          var change = new SectionMove(obj, translation, keys);
          changes.Add(change);
          if (!change.Prepare()) throw new InvalidOperationException("a section object could not be translated");
          replacements.Add(obj.Id, (change.Geometry, change.Attributes));
        }
        if (!vSeam.PrepareTranslatedAllowanceStamps(doc, section.Members, replacements))
          throw new InvalidOperationException("not all edges of an attached seam belong to the same movable section");
      }
      if (!HistoryBreakWarning.ConfirmEdits(doc, nameof(vBiminiParts), changes.Select(change => change.Id)))
      {
        RhinoApp.WriteLine("vBiminiParts: kept the cover sections at their original positions.");
        return;
      }
      foreach (var change in changes)
      {
        if (!doc.Objects.Replace(change.Id, change.Geometry, ignoreModes: true)) throw new InvalidOperationException("Rhino rejected a section move");
        change.Replaced = true;
        if (!doc.Objects.ModifyAttributes(change.Id, change.Attributes, true)) throw new InvalidOperationException("Rhino rejected moved section attributes");
      }
      RhinoApp.WriteLine($"vBiminiParts: moved {CountText.Format(offsets.Count(offset => offset < 0), "cover section")} down to clear the generated pieces.");
    }
    catch (Exception ex)
    {
      foreach (var change in changes.Where(change => change.Replaced).Reverse())
      {
        if (!doc.Objects.Replace(change.Id, change.OriginalGeometry, true) ||
            !doc.Objects.ModifyAttributes(change.Id, change.OriginalAttributes, true))
          L($"Could not roll back section object {change.Id}.");
      }
      RhinoApp.WriteLine($"vBiminiParts: automatic spacing could not be applied ({ex.Message}).");
    }
    finally { foreach (var change in changes) change.Dispose(); }
  }

  private static bool IsSectionLayerOff(RhinoDoc doc, int index)
  {
    for (var layer = doc.Layers.FindIndex(index); layer != null;
      layer = layer.ParentLayerId == Guid.Empty ? null : doc.Layers.FindId(layer.ParentLayerId))
      if (!layer.IsVisible) return true;
    return false;
  }

  private static bool CanMoveSectionMember(RhinoDoc doc, RhinoObject obj, bool hidden)
  {
    if (obj.IsReference || obj.IsLocked) return false;
    if (!hidden) return obj.IsSelectable(true, false, false, true);
    // A hidden object cannot be selected, but its geometry can be replaced in place without showing it.
    if (obj.GripsOn || doc.Layers.FindIndex(obj.Attributes.LayerIndex) is not {} layer) return false;
    while (true)
    {
      if (layer.IsLocked) return false;
      if (layer.ParentLayerId == Guid.Empty) return true;
      if (doc.Layers.FindId(layer.ParentLayerId) is not {} parent) return false;
      layer = parent;
    }
  }

  private static IEnumerable<(string Value, Point3d Center, bool Secondary)> PocketEdges(CoverWork cover)
  {
    foreach (var edge in new[] { cover.CutParts.Top, cover.CutParts.Bottom }.OfType<Curve>().Distinct())
    {
      var center = edge.PointAtNormalizedLength(0.5);
      yield return (PocketKeyAt(center, false), center, false);
      yield return (PocketKeyAt(center, true), center, true);
    }
  }

  private static string PocketKeyAt(Point3d point, bool secondary) =>
    (secondary ? "sec:" : string.Empty) + $"{point.X:F2},{point.Y:F2}";

  internal static bool IsPocketBoundary(ObjectAttributes attributes) =>
    attributes.GetUserString(PocketDataKey) is {Length:>0} &&
    attributes.GetUserString(PocketSourceMarkKey)==null &&
    attributes.GetUserString(PocketCenterReferenceKey)==null;

  private static bool IsLocalPocketOutput(ObjectAttributes attributes) =>
    attributes.GetUserString(PocketSourceMarkKey) == null && attributes.GetUserString(PocketCenterReferenceKey) == null &&
    attributes.GetUserString(NestWorkflow.MetadataPrefix + "session") == null;

  internal static bool IsPocketReinforcement(ObjectAttributes attributes) =>
    attributes.GetUserString(PocketReinforcementKey)!=null||
    string.Equals(attributes.Name,MainZipReinforcement.Label,StringComparison.OrdinalIgnoreCase)||
    string.Equals(attributes.Name,SecondaryZipReinforcement.Label,StringComparison.OrdinalIgnoreCase)||
    string.Equals(attributes.Name,SecondarySalvageReinforcement.Label,StringComparison.OrdinalIgnoreCase);

  private sealed record ReinforcementStyle(string Label, double WidthInches, double HeightInches, bool CenterLine);

  private static (ReinforcementStyle Style, NestWorkflow.PartMaterialAssignment?[] Materials)[] ReinforcementRows(IReadOnlyList<CoverWork> covers)
  {
    var main = covers.SelectMany(cover => Enumerable.Repeat(cover.Material, cover.BuiltMain)).ToArray();
    var secondary = covers.SelectMany(cover => Enumerable.Repeat(cover.Material, cover.BuiltSecondary)).ToArray();
    return [(MainZipReinforcement, main), (SecondaryZipReinforcement, secondary), (SecondarySalvageReinforcement, secondary)];
  }

  private static BoundingBox AccessoryFootprint(RhinoDoc doc,IReadOnlyList<CoverWork> covers)
  {
    var footprint=BoundingBox.Empty;
    foreach(var id in covers.SelectMany(cover=>cover.SourceIds.Concat(cover.OutputIds)).Distinct())
      if(doc.Objects.FindId(id) is {IsDeleted:false} obj)footprint.Union(obj.Geometry.GetBoundingBox(true));
    return footprint;
  }

  private static Point3d BuildReinforcementPile(RhinoDoc doc,IReadOnlyList<CoverWork> covers,int cutIdx,int refIdx,WidthFit fit,
    Point3d start,double gap)
  {
    var rows = ReinforcementRows(covers);
    int expected = rows.Sum(row => row.Materials.Length);
    if (expected == 0) return start;
    double top = start.Y;
    int built = 0;
    foreach (var (style, materials) in rows)
    {
      if (materials.Length == 0) continue;
      double width = style.WidthInches * fit.UnitsPerInch, height = style.HeightInches * fit.UnitsPerInch;
      for (int column = 0; column < materials.Length; column++)
      {
        var upperLeft = new Point3d(start.X + column * width, top, start.Z);
        if (AddPocketReinforcement(doc, style, upperLeft, width, height, cutIdx, refIdx, fit.Grain, materials[column])) built++;
      }
      top -= height;
    }
    RhinoApp.WriteLine($"vBiminiParts: created {CountText.Format(built, "pocket reinforcement")} below the covers.");
    if (built < expected)
      RhinoApp.WriteLine($"vBiminiParts: could not create {CountText.Format(expected - built, "reinforcement")}.");
    return new Point3d(start.X,top-gap,start.Z);
  }

  private static void BuildStripStacks(RhinoDoc doc,IReadOnlyList<CoverWork> covers,int cutIdx,int refIdx,WidthFit fit,
    Point3d start,double gap)
  {
    if(!fit.Binding&&!fit.Flap)return;
    double stripLength=fit.Width+StripExtraLengthInches*fit.UnitsPerInch;
    var materials=covers.Where(cover=>cover.MainPocketLengths.Count>0||fit.Binding&&cover.BuiltSecondary>0)
      .GroupBy(cover=>cover.Material).ToArray();
    foreach(var group in materials)
    {
      foreach(var (enabled,name,width,outer,sets) in new[]{
        (fit.Binding,"Binding",ConfiguredBindingWidthInches,false,1),(fit.Flap,"Flap",ConfiguredFlapWidthInches,true,FlapSetsPerPocket)})
      {
        if(!enabled)continue;
        double stripWidth=width*fit.UnitsPerInch;
        var edgeLengths=group.SelectMany(cover=>cover.MainPocketLengths).Select(pocket=>outer?pocket.Outer:pocket.Inner);
        int secondaryStrips=outer?0:group.Sum(cover=>cover.BuiltSecondary);
        int? count=PocketStripCount(edgeLengths,stripLength,sets,secondaryStrips);
        string material=group.Key?.Name??"no assigned material";
        if(count==null)
        {
          RhinoApp.WriteLine($"vBiminiParts: could not size the {name.ToLowerInvariant()} stack for {material}.");
          continue;
        }
        if(count.Value==0)continue;
        if(AddStripStack(doc,start,stripLength,stripWidth,count.Value,cutIdx,refIdx,name,group.Key))
        {
          RhinoApp.WriteLine($"vBiminiParts: {name} ({material}): {CountText.Format(count.Value,"strip")}, {stripLength/fit.UnitsPerInch:0.###} x {width:0.###} in.");
          start.X+=count.Value*stripWidth+gap;
        }
        else RhinoApp.WriteLine($"vBiminiParts: could not create the {name.ToLowerInvariant()} stack for {material}.");
      }
    }
  }

  private static int? PocketStripCount(IEnumerable<double> edgeLengths,double stripLength,int sets,int secondaryStrips)
  {
    if(!double.IsFinite(stripLength)||stripLength<=0||secondaryStrips>MaximumStripsPerStack)return null;
    int total=secondaryStrips;
    foreach(double length in edgeLengths)
    {
      if(!double.IsFinite(length)||length<=0)return null;
      double required=Math.Ceiling(length/stripLength)*sets;
      if(required>MaximumStripsPerStack-total)return null;
      total+=(int)required;
    }
    return total;
  }

  private static IEnumerable<(Line Line,bool Cut)> StripStackLines(Point3d topLeft,double length,double width,int count)
  {
    var bottomLeft=topLeft-Vector3d.YAxis*length;
    for(int column=0;column<=count;column++)
    {
      var shift=Vector3d.XAxis*(column*width);
      yield return (new Line(topLeft+shift,bottomLeft+shift),true);
    }
    var across=Vector3d.XAxis*(count*width);
    yield return (new Line(topLeft,topLeft+across),false);
    yield return (new Line(bottomLeft,bottomLeft+across),false);
  }

  private static bool AddStripStack(RhinoDoc doc,Point3d origin,double length,double width,int count,int cutIdx,int refIdx,
    string name,NestWorkflow.PartMaterialAssignment? material)
  {
    var ids=new List<Guid>(count+4);
    using var cut=MakeAttr(cutIdx);
    using var reference=MakeAttr(refIdx);
    cut.Name=reference.Name=name;
    cut.SetUserString(NestWorkflow.OvercutAttribute,"true");
    reference.SetUserString(NestWorkflow.OvercutAttribute,"true");
    int group=-1;
    string? partKey=null;
    bool complete=false;
    try
    {
      foreach(var (line,isCut) in StripStackLines(origin,length,width,count))
      {
        var id=doc.Objects.AddLine(line,isCut?cut:reference);
        if(id==Guid.Empty)return false;
        ids.Add(id);
      }
      double stackWidth=count*width;
      var labelCenter=origin+Vector3d.XAxis*(stackWidth/2)-Vector3d.YAxis*(length/2);
      var labelPlane=new Plane(labelCenter,Vector3d.YAxis,-Vector3d.XAxis);
      using var label=CreateFittedReferenceLabel(doc,name.ToUpperInvariant(),labelPlane,length,stackWidth,out _);
      using var labelAttributes=MakeAttr(refIdx);
      var labelId=label==null?Guid.Empty:doc.Objects.AddText(label,labelAttributes);
      if(labelId!=Guid.Empty)ids.Add(labelId);
      else L($"Could not fit a label on the {name} strip stack.");
      group=doc.Groups.Add(ids);
      if(group<0||doc.Groups[group] is not {IsDeleted:false} entry)return false;
      partKey=PartGroupData.GroupKey(entry.Id);
      NestWorkflow.MarkGeneratedOvercutPart(doc,group,material);
      doc.Strings.SetString(PartGroupData.NamesSection,partKey,name);
      complete=true;
      return true;
    }
    catch(Exception ex){L($"Could not add the {name} strip stack: {ex.Message}");return false;}
    finally
    {
      if(!complete)
      {
        if(partKey!=null)
        {
          doc.Strings.Delete(PartGroupData.NestSection,partKey);
          doc.Strings.Delete(PartGroupData.NamesSection,partKey);
        }
        if(group>=0)doc.Groups.Delete(group);
        foreach(var id in ids)doc.Objects.Delete(id,true);
      }
    }
  }

  private static TextEntity? CreateFittedReferenceLabel(RhinoDoc doc,string text,Plane plane,double width,double height,out double glyphWidth)
  {
    glyphWidth=0;
    var dimStyle = doc.DimStyles.Current;
    var label = new TextEntity
    {
      PlainText = text, Plane = plane, ParentDimensionStyle = dimStyle, DimensionStyleId = dimStyle.Id,
      TextOrientation = TextOrientation.InPlane, DrawForward = false, Justification = TextJustification.MiddleCenter,
    };
    bool fitted=false;
    try
    {
      var viewport = doc.Views.ActiveView?.ActiveViewport;
      double initialSize = Math.Min(width, height);
      if (!AnnotationTextTransform.ApplyFixedDisplayTextHeight(doc, label, viewport, initialSize, 1)) return null;
      var glyphs = AnnotationTextTransform.TextBounds(label);
      if (!glyphs.IsValid || glyphs.Diagonal.X <= RhinoMath.ZeroTolerance || glyphs.Diagonal.Y <= RhinoMath.ZeroTolerance) return null;
      double scale = FittedReferenceLabelFill * Math.Min(width / glyphs.Diagonal.X, height / glyphs.Diagonal.Y);
      if (!AnnotationTextTransform.ApplyFixedDisplayTextHeight(doc, label, viewport, initialSize * scale, 1)) return null;
      glyphs = AnnotationTextTransform.TextBounds(label);
      if (!glyphs.IsValid) return null;
      plane.Origin = plane.PointAt(-glyphs.Center.X, -glyphs.Center.Y);
      label.Plane = plane;
      glyphWidth=glyphs.Diagonal.X;
      fitted=true;
      return label;
    }
    finally { if(!fitted)label.Dispose(); }
  }

  private static bool AddPocketReinforcement(RhinoDoc doc, ReinforcementStyle style, Point3d upperLeft,
    double width, double height, int cutIdx, int refIdx, bool grain, NestWorkflow.PartMaterialAssignment? material)
  {
    var outlinePlane = Plane.WorldXY;
    outlinePlane.Origin = upperLeft;
    using var outline = new Rectangle3d(outlinePlane, new Interval(0, width), new Interval(-height, 0)).ToNurbsCurve();
    using var cut = MakeAttr(cutIdx);
    cut.Name = style.Label;
    cut.SetUserString(PocketReinforcementKey,"1");
    using var reference = MakeAttr(refIdx);
    var textPlane = outlinePlane;
    textPlane.Origin = outlinePlane.PointAt(width / 2, -height / 2);
    using var label=CreateFittedReferenceLabel(doc,style.Label.Replace(' ','\n'),textPlane,width,height,out double glyphWidth);
    if(label==null)return false;

    var ids = new List<Guid> { doc.Objects.AddCurve(outline, cut) };
    // The extra line is independent; the rectangle always remains a single closed perimeter.
    if (style.CenterLine) ids.Add(doc.Objects.AddLine(outlinePlane.PointAt(width / 2, 0), outlinePlane.PointAt(width / 2, -height), cut));
    ids.Add(doc.Objects.AddText(label, reference));
    int group = ids.Contains(Guid.Empty) ? -1 : doc.Groups.Add(ids);
    if (group >= 0)
    {
      NestWorkflow.MarkGeneratedReinforcement(doc, group, material);
      if (grain)
      {
        // Fit the guide in the left margin, clear of both the text and the optional center cut line.
        var lane = outlinePlane.PointAt((width - glyphWidth) / 4, -height / 2);
        if (AddPartGrain(doc, outline, Vector3d.YAxis, cut, ids, group, lane) == Guid.Empty)
          L($"Could not fit a vertical grain guide on the {style.Label} reinforcement.");
      }
      return true;
    }
    foreach (var id in ids.Where(id => id != Guid.Empty)) doc.Objects.Delete(id, true);
    return false;
  }

  // -- Stage 4: Facing parts ───────────────────────────────────────────────────

  private static int BuildFacingParts(RhinoDoc doc, Parts seam, Parts finished, IReadOnlyList<Curve> insetGuides,
                                        Point3d centroid, int cut1Idx,
                                        HashSet<Guid> excludeIds, IReadOnlySet<Guid> temporarySewIds, double tol, WidthFit widthFit,
                                        NestWorkflow.PartMaterialAssignment? material)
  {
    int count = 0;
    if (seam.Left != null &&
        BuildOneFacing(doc, seam.Left, seam.Top, seam.Bottom, (finished.Left, finished.Top, finished.Bottom), insetGuides,
          centroid, cut1Idx, excludeIds, temporarySewIds, tol, "FacingP", widthFit, material))
      count++;

    if (seam.Right != null &&
        BuildOneFacing(doc, seam.Right, seam.Top, seam.Bottom, (finished.Right, finished.Top, finished.Bottom), insetGuides,
          centroid, cut1Idx, excludeIds, temporarySewIds, tol, "FacingS", widthFit, material))
      count++;
    return count;
  }

  private static bool BuildOneFacing(RhinoDoc doc, Curve seamSide,
                                      Curve? seamTop, Curve? seamBot, (Curve? Side, Curve? Top, Curve? Bottom) finished,
                                      IReadOnlyList<Curve> insetGuides,
                                      Point3d centroid, int cut1Idx,
                                      HashSet<Guid> excludeIds, IReadOnlySet<Guid> temporarySewIds, double tol,
                                      string label, WidthFit widthFit, NestWorkflow.PartMaterialAssignment? material)
  {
    if (seamTop == null || seamBot == null) return false;
    double joinTol = tol * FacingJoinToleranceFactor;
    var guide = FindFacingInsetGuide(seamSide, insetGuides, joinTol) ?? seamSide;
    using var offset = OffsetToward(guide, centroid, _facingInset, tol);
    if (offset == null)
    {
      RhinoApp.WriteLine($"vBiminiParts: {label} — offset failed.");
      return false;
    }

    var caps = new GeometryBase[] { seamTop, seamBot };
    using var startExtension = offset.Extend(CurveEnd.Start, CurveExtensionStyle.Smooth, caps);
    var start = startExtension ?? offset;
    using var endExtension = start.Extend(CurveEnd.End, CurveExtensionStyle.Smooth, caps);
    var inset = endExtension ?? start;
    // Keep the authored outside edge, but derive both ends of the inset from the same cap contacts.
    if (!TryGetCapContactParams(inset, seamSide, seamTop, joinTol, out var innerTop, out var topSide, out var topCap) ||
        !TryGetCapContactParams(inset, seamSide, seamBot, joinTol, out var innerBot, out var botSide, out var botCap))
    {
      RhinoApp.WriteLine($"vBiminiParts: {label} — inset did not meet both cut end caps.");
      return false;
    }
    using var innerEdge = TrimFacingSpan(inset, innerTop, innerBot, tol);
    using var topEdge = TrimFacingSpan(seamTop, topSide, topCap, tol);
    using var bottomEdge = TrimFacingSpan(seamBot, botSide, botCap, tol);
    if (innerEdge == null || topEdge == null || bottomEdge == null) return false;
    var facingCurves = new[] { seamSide, innerEdge, topEdge, bottomEdge };
    using var closedBoundary = JoinExactCover(facingCurves, joinTol);
    if (closedBoundary == null || vSeam.FindFinishedCrossings(closedBoundary, tol).Length != 0)
    {
      RhinoApp.WriteLine($"vBiminiParts: {label} — the inset and caps could not make a simple closed facing.");
      return false;
    }
    using var facingSeam = BuildFacingAllowance(innerEdge, [seamSide, topEdge, bottomEdge], finished, tol, joinTol);

    // 5. Move the whole facing outward so the nearest edge (innerEdge) ends up
    //    FacingMoveOut inches clear of the bimini seam (total = FacingMoveOut + FacingInset)
    var outDir = seamSide.PointAtNormalizedLength(0.5) - centroid;
    outDir.Unitize();
    var xf   = Transform.Translation(outDir * (_facingMoveOut + _facingInset));
    using var attr = MakeAttr(cut1Idx);
    attr.Name = label;
    attr.SetUserString(vFacing.FacingPartKey, bool.TrueString);
    using var flushEdge = attr.Duplicate();
    vSeam.MarkFacingInset(flushEdge);
    var addedIds = new List<Guid>();
    var allowances = new List<GeneratedSeam>();
    Guid Save(Curve curve, ObjectAttributes attributes)
    {
      using var copy = curve.DuplicateCurve();
      var id = copy.Transform(xf) ? doc.Objects.AddCurve(copy, attributes) : Guid.Empty;
      if (id == Guid.Empty) throw new InvalidOperationException("could not add a facing edge");
      addedIds.Add(id);
      return id;
    }
    void RollBackFacing()
    {
      foreach (var id in addedIds) doc.Objects.Delete(id, true);
      addedIds.Clear();
      allowances.Clear();
    }
    int outlineCount = 0;
    if (facingSeam != null)
    {
      try
      {
        var cutId = Save(facingSeam.OuterCut, attr);
        var insetId = Save(facingSeam.ZeroEdge, flushEdge);
        using var plot = MakeAttr(EnsureLayer(doc, _layerPlot, _layerPlotColor));
        plot.Name = "Finished sew line";
        plot.SetUserString(vFacing.FacingPartKey, bool.TrueString);
        var widths = new Dictionary<Guid, double>();
        foreach (var (curve, width) in facingSeam.Finished)
          widths.Add(Save(curve, plot), width);
        vSeam.RegisterFacingAllowance(doc, cutId, insetId, widths);
        allowances.AddRange(widths.Select(pair => new GeneratedSeam(cutId, pair.Key, pair.Value)));
        allowances.Add(new(cutId, insetId, 0));
        outlineCount = 2;
        L($"  {label}: linked the inset at zero width, with both ends at the sew lines");
      }
      catch (InvalidOperationException error)
      {
        RollBackFacing();
        L($"  {label}: linked facing could not be saved: {error.Message}");
      }
    }
    bool linked = outlineCount > 0;
    if (!linked)
    {
      try
      {
        foreach (var curve in facingCurves) Save(curve, ReferenceEquals(curve, innerEdge) ? flushEdge : attr);
        outlineCount = addedIds.Count;
      }
      catch (InvalidOperationException error)
      {
        RollBackFacing();
        RhinoApp.WriteLine($"vBiminiParts: {label}: {error.Message}");
        return false;
      }
      RhinoApp.WriteLine($"vBiminiParts: {label}: could not link a facing allowance from the finished curves; kept the authored cut.");
    }
    var detailExclude = linked ? excludeIds.Concat(temporarySewIds).ToHashSet() : excludeIds;
    var interiorObjects = CollectInsideObjects(doc, detailExclude, closedBoundary, Plane.WorldXY, tol);
    L($"  {label}: using {(ReferenceEquals(guide, seamSide) ? "side" : "linked cut edge")} for inset; interiorFound={interiorObjects.Count}");
    var copies = new List<(Guid Original, Guid Copy)>();
    foreach (var (geom, geomAttr) in interiorObjects)
      CopyGeneratedDetail(doc, geom, geomAttr, attr, xf, addedIds, copies);

    // 6. Group all facing objects together
    closedBoundary.Transform(xf);
    if (!linked)
      allowances = LinkGeneratedSeams(doc, closedBoundary, [(seamSide, finished.Side), (topEdge, finished.Top),
        (bottomEdge, finished.Bottom)], attr, xf, addedIds, outlineCount, tol, [addedIds[0], addedIds[2], addedIds[3]]);
    if (!TryReplaceWithWidthSplit(doc, widthFit, label, closedBoundary, guide, attr, addedIds, outlineCount, tol,
      copies, xf, allowances, material: material))
    {
      RebindGeneratedNotches(doc, copies, allowances.Select(seam => seam.Finished), xf, tol);
      FinishGeneratedPart(doc, widthFit, closedBoundary, guide.PointAtEnd - guide.PointAtStart, attr, addedIds, material: material);
    }
    return true;
  }

  private sealed record FacingAllowance(Curve ZeroEdge, Curve OuterCut, (Curve Edge, double Width)[] Finished) : IDisposable
  {
    public void Dispose()
    {
      ZeroEdge.Dispose();
      OuterCut.Dispose();
      foreach (var (edge, _) in Finished) edge.Dispose();
    }
  }

  private static FacingAllowance? BuildFacingAllowance(Curve inset, Curve[] cut,
    (Curve? Side, Curve? Top, Curve? Bottom) finished, double tolerance, double joinTolerance)
  {
    if (finished is not ({ } side, { } top, { } bottom) ||
        !TryGetCapContactParams(inset, side, top, joinTolerance, out var atTop, out var topSide, out var topInset) ||
        !TryGetCapContactParams(inset, side, bottom, joinTolerance, out var atBottom, out var bottomSide, out var bottomInset))
      return null;

    double first = Math.Min(atTop, atBottom), last = Math.Max(atTop, atBottom);
    using var zero = TrimFacingSpan(inset, first, last, tolerance);
    using var topSew = TrimFacingSpan(top, topSide, topInset, tolerance);
    using var bottomSew = TrimFacingSpan(bottom, bottomSide, bottomInset, tolerance);
    if (zero == null || topSew == null || bottomSew == null) return null;
    using var finishedLoop = JoinExactCover([side, topSew, zero, bottomSew], joinTolerance);
    if (finishedLoop == null || vSeam.FindFinishedCrossings(finishedLoop, tolerance).Length != 0) return null;

    // The inset is finished at the sew lines. Its original short extensions belong to the cut allowance caps.
    using var startCap = TrimFacingSpan(inset, inset.Domain.Min, first, tolerance);
    using var endCap = TrimFacingSpan(inset, last, inset.Domain.Max, tolerance);
    var outer = Curve.JoinCurves(cut.Concat(new[] { startCap, endCap }.OfType<Curve>()), joinTolerance) ?? [];
    try
    {
      if (outer is not [{ IsClosed: false, IsValid: true } allowance]) return null;
      using var cutLoop = JoinExactCover([allowance, zero], joinTolerance);
      if (cutLoop == null || vSeam.FindFinishedCrossings(cutLoop, tolerance).Length != 0) return null;
      if (vSeam.SameGeneratedSeamSpan(finishedLoop, cutLoop, tolerance)) return null;
      Curve[] sources = [side, topSew, bottomSew];
      var widths = sources.Select((curve, index) => vSeam.MeasureGeneratedSeam(cut[index], cut[index], curve, tolerance)).ToArray();
      return new(zero.DuplicateCurve(), allowance.DuplicateCurve(),
        sources.Select((curve, index) => (curve.DuplicateCurve(), widths[index])).ToArray());
    }
    finally { foreach (var curve in outer) curve.Dispose(); }
  }

  private sealed record GeneratedSeam(Guid Cut, Guid Finished, double Width);

  private static void CopyGeneratedDetail(RhinoDoc doc, GeometryBase geometry, ObjectAttributes original,
    ObjectAttributes part, Transform transform, List<Guid> members, List<(Guid Original, Guid Copy)> copies)
  {
    using var copy = geometry.Duplicate();
    using var attributes = original.Duplicate();
    if (!copy.Transform(transform)) return;
    attributes.ObjectId = Guid.Empty;
    attributes.RemoveFromAllGroups();
    NestWorkflow.ClearPlacedPartIdentity(attributes);
    vSeam.ClearSplitAllowanceLink(attributes);
    foreach (var key in new[] { PocketDataKey, vFacing.FacingPartKey })
      if (part.GetUserString(key) is {} value) attributes.SetUserString(key, value);
    var id = AddObjectToDoc(doc, copy, attributes);
    if (id == Guid.Empty) return;
    members.Add(id);
    copies.Add((original.ObjectId, id));
  }

  private static List<GeneratedSeam> LinkGeneratedSeams(RhinoDoc doc, Curve? outline,
    (Curve? Cut, Curve? Finished)[] edges, ObjectAttributes attributes, Transform placement, List<Guid> members,
    int cutCount, double tolerance, IReadOnlyList<Guid>? facingCuts = null)
  {
    var seams = new List<GeneratedSeam>();
    if (outline is { IsClosed: true })
    {
      var cuts = members.Take(cutCount).Select(doc.Objects.FindId)
        .OfType<RhinoObject>().Where(obj => obj.Geometry is Curve).ToList();
      int layer = EnsureLayer(doc, _layerPlot, _layerPlotColor);
      using var plot = attributes.Duplicate();
      plot.LayerIndex = layer;
      plot.Name = "Finished sew line";
      for (int index = 0; index < edges.Length; index++)
      {
        var (cut, finished) = edges[index];
        if (cut == null || finished == null || cuts.Count == 0) continue;
        using var guide = cut.DuplicateCurve();
        using var source = finished.DuplicateCurve();
        if (!guide.Transform(placement) || !source.Transform(placement)) continue;
        var pieces = PlanarPartSplitter.ClipCurve(source, outline, Plane.WorldXY, tolerance);
        try
        {
          foreach (var piece in pieces.OrderByDescending(curve => curve.GetLength()))
          {
            var best = cuts.Where(obj => facingCuts == null || obj.Id == facingCuts[index])
              .Select(obj => (Object: obj, Width: vSeam.MeasureGeneratedSeam((Curve)obj.Geometry, guide, piece, tolerance)))
              .Where(pair => pair.Width > tolerance).OrderBy(pair => pair.Width).FirstOrDefault();
            if (best.Object == null) continue;
            var saved = members.Skip(cutCount).Select(doc.Objects.FindId).OfType<RhinoObject>()
              .FirstOrDefault(obj => obj.Attributes.LayerIndex == layer && !vSeam.HasCopyLink(obj.Attributes) &&
                !MatchingNotches.HasMetadata(obj.Attributes) && obj.Geometry is Curve candidate &&
                vSeam.SameGeneratedSeamSpan(candidate, piece, tolerance));
            var id = saved?.Id ?? doc.Objects.AddCurve(piece, plot);
            if (id == Guid.Empty) continue;
            if (saved == null) members.Add(id);
            try
            {
              vSeam.RegisterGeneratedSeam(doc, best.Object.Id, id, best.Width);
              seams.Add(new(best.Object.Id, id, best.Width));
              cuts.Remove(best.Object);
            }
            catch (InvalidOperationException error)
            {
              L($"Could not link generated seam {best.Object.Id}: {error.Message}");
              if (saved == null) { doc.Objects.Delete(id, true); members.Remove(id); }
            }
          }
        }
        finally { foreach (var piece in pieces) piece.Dispose(); }
      }
    }
    return seams;
  }

  private static void RebindGeneratedNotches(RhinoDoc doc, List<(Guid Original, Guid Copy)> copies,
    IEnumerable<Guid> finished, Transform placement, double tolerance)
  {
    var targets = finished.Distinct().Select(doc.Objects.FindId).OfType<RhinoObject>()
      .Where(obj => obj.Geometry is Curve).ToArray();
    var unique = copies.Where(pair => pair.Original != Guid.Empty).GroupBy(pair => pair.Original)
      .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First().Copy);
    var members = copies.Where(pair => doc.Objects.FindId(pair.Copy) is {} copy && MatchingNotches.HasMetadata(copy.Attributes)).ToArray();
    if (members.Length == 0) return;
    var links = new MatchingNotches.IndependentCopyLinks();
    string prefix = MatchingNotches.Prefix;
    foreach (var (original, id) in members)
    {
      if (doc.Objects.FindId(id) is not {} copy) continue;
      using var attributes = copy.Attributes.Duplicate();
      using var before = (doc.Objects.FindId(original)?.Attributes ?? copy.Attributes).Duplicate();
      if (before.GetUserString(MatchingNotches.CurveReferenceKey) == null && doc.Objects.FindId(original) is {} originalNotch)
        MatchingNotches.UpgradeReference(doc, originalNotch, before);
      var ids = MatchingNotches.ReferenceIds(before);
      var remap = new Dictionary<Guid, Guid>(unique);
      foreach (var source in ids)
      {
        if (doc.Objects.FindId(source)?.Geometry is not Curve from ||
            doc.Objects.FindId(remap.GetValueOrDefault(source))?.Geometry is not Curve to)
        { remap.Remove(source); continue; }
        using var moved = from.DuplicateCurve();
        if (!moved.Transform(placement) || !vSeam.SameGeneratedSeamSpan(moved, to, tolerance) ||
            moved.PointAtStart.DistanceTo(to.PointAtStart) > tolerance)
          remap.Remove(source);
      }
      if (before.GetUserString(MatchingNotches.CurveReferenceKey) is {} saved)
        attributes.SetUserString(MatchingNotches.CurveReferenceKey, saved);
      links.Remap(attributes, original, id, remap, placement);
      if (attributes.GetUserString(MatchingNotches.CurveReferenceKey) == null &&
          MatchingNotches.TryResolve(doc, before, out var reference, out double station))
      {
        using var oldPath = reference!;
        var point = MatchingNotches.PointAtLength(oldPath, station);
        vNotches.GetAllowanceFrameDirections(oldPath, station, before.GetUserString(prefix + "curve_side") ?? "Left", out var tangent, out _);
        point.Transform(placement);
        tangent.Transform(placement);
        var matches = targets.Select(obj => (obj.Id, Curve: (Curve)obj.Geometry))
          .Select(target => (target.Id, target.Curve, At: target.Curve.ClosestPoint(point, out double at, tolerance) ? at : double.NaN))
          .Where(target => double.IsFinite(target.At) && Math.Abs(target.Curve.TangentAt(target.At) * tangent) >= MinimumFinishedNotchTangentDot)
          .Take(2).ToArray();
        if (matches is [var match])
        {
          using var path = match.Curve.DuplicateCurve();
          if (path.TangentAt(match.At) * tangent < 0) path.Reverse();
          if (path.ClosestPoint(point, out var at, tolerance))
          {
            double length = at <= path.Domain.Min ? 0 : path.GetLength(new Interval(path.Domain.Min, at));
            attributes.SetUserString(prefix + "curve_id", match.Id.ToString("D"));
            attributes.SetUserString(prefix + "curve_key", $"obj:{match.Id}");
            if (MatchingNotches.BindReference(doc, attributes, path, length))
            {
              double.TryParse(before.GetUserString(prefix + "notch_offset"), NumberStyles.Float, CultureInfo.InvariantCulture, out var offset);
              MatchingNotches.RefreshAllowanceStation(attributes, path, length, path.TangentAt(at), offset);
            }
            else
            {
              attributes.SetUserString(prefix + "curve_id", null);
              attributes.SetUserString(prefix + "curve_key", null);
            }
          }
        }
      }
      if (!doc.Objects.ModifyAttributes(id, attributes, true)) L($"Could not rebind copied notch {id}.");
    }
  }

  private static Curve? FindFacingInsetGuide(Curve side, IReadOnlyList<Curve> candidates, double tol)
  {
    var midpoint = side.PointAtNormalizedLength(0.5);
    return candidates.Where(candidate => candidate.ClosestPoint(midpoint, out var t) &&
      candidate.PointAt(t).DistanceTo(midpoint) <= tol).MaxBy(candidate => candidate.GetLength());
  }

  private static Curve? TrimFacingSpan(Curve curve, double first, double second, double tol)
  {
    if (Math.Abs(first - second) <= RhinoMath.ZeroTolerance) return null;
    var trimmed = curve.Trim(Math.Min(first, second), Math.Max(first, second));
    if (trimmed != null && trimmed.GetLength() > tol) return trimmed;
    trimmed?.Dispose();
    return null;
  }

  private static bool TryGetCapContactParams(Curve innerEdge, Curve seamSide, Curve topBot, double tol,
                                             out double tInnerEdge, out double tTopBotSide, out double tTopBotCap)
  {
    tInnerEdge = 0.0;
    tTopBotSide = 0.0;
    tTopBotCap = 0.0;

    var tSide = NearestEndpointParam(seamSide, topBot, tol);
    if (!tSide.HasValue)
      return false;

    var candidates = new List<(double Inner, double TopBot)>();

    using var events = Intersection.CurveCurve(innerEdge, topBot, tol, tol);
    if (events != null)
    {
      foreach (var ev in events)
      {
        if (ev.IsOverlap)
        {
          candidates.Add((ev.OverlapA.T0, ev.OverlapB.T0));
          candidates.Add((ev.OverlapA.T1, ev.OverlapB.T1));
        }
        else
        {
          candidates.Add((ev.ParameterA, ev.ParameterB));
        }
      }
    }

    // Endpoint fallback for cases where Extend moved the inner edge endpoint onto topBot
    // but CurveCurve does not return an event at tolerance.
    var tEndpointOnTopBot = NearestEndpointParam(innerEdge, topBot, tol);
    if (tEndpointOnTopBot.HasValue)
    {
      var pt = topBot.PointAt(tEndpointOnTopBot.Value);
      if (innerEdge.ClosestPoint(pt, out var tOnInner))
        candidates.Add((tOnInner, tEndpointOnTopBot.Value));
    }

    var best = candidates
      .Where(c => innerEdge.PointAt(c.Inner).DistanceTo(topBot.PointAt(c.TopBot)) <= tol)
      .Select(c => (Hit: c, Span: CurveLengthBetweenForCap(topBot, tSide.Value, c.TopBot)))
      .Where(c => c.Span > tol).OrderBy(c => c.Span).FirstOrDefault();
    if (best.Span <= tol) return false;

    tInnerEdge = best.Hit.Inner;
    tTopBotSide = tSide.Value;
    tTopBotCap = best.Hit.TopBot;
    return true;
  }

  private static double CurveLengthBetweenForCap(Curve curve, double t0, double t1)
  {
    var lo = Math.Min(t0, t1);
    var hi = Math.Max(t0, t1);
    if (hi - lo < RhinoMath.ZeroTolerance)
      return 0.0;

    try
    {
      return curve.GetLength(new Interval(lo, hi));
    }
    catch
    {
      return hi - lo;
    }
  }

  private static double? NearestEndpointParam(Curve source, Curve onCurve, double tol)
  {
    double? result = null;
    double bestDistance = tol;
    foreach (var pt in new[] { source.PointAtStart, source.PointAtEnd })
    {
      if (!onCurve.ClosestPoint(pt, out var t)) continue;
      var distance = pt.DistanceTo(onCurve.PointAt(t));
      if (distance > bestDistance) continue;
      bestDistance = distance;
      result = t;
    }
    return result;
  }

  private static void FinishGeneratedPart(RhinoDoc doc, WidthFit fit, Curve? outline, Vector3d direction,
    ObjectAttributes cutAttributes, List<Guid> members, string? groupName = null, NestWorkflow.PartMaterialAssignment? material = null)
  {
    if (members.Count == 0 || members.Count == 1 && material == null && (!fit.Grain || outline == null)) return;
    int group = groupName == null ? doc.Groups.Add() : doc.Groups.Add(groupName);
    if (group < 0) return;
    foreach (var id in members)
    {
      var obj = doc.Objects.FindId(id);
      if (obj == null) continue;
      using var attributes = obj.Attributes.Duplicate();
      attributes.AddToGroup(group);
      doc.Objects.ModifyAttributes(obj, attributes, true);
    }
    NestWorkflow.AssignInheritedPartMaterial(doc, group, material);
    if (fit.Grain && outline != null)
    {
      var guide = AddPartGrain(doc, outline, direction, cutAttributes, members, group);
      if (guide != Guid.Empty) members.Add(guide);
    }
  }

  private static Guid AddPartGrain(RhinoDoc doc, Curve outline, Vector3d direction,
    ObjectAttributes cutAttributes, IReadOnlyList<Guid> members, int group, Point3d? preferredCenter = null)
  {
    var plane = Plane.WorldXY;
    plane.Origin = outline.PointAtStart;
    using var metadata = new ObjectAttributes();
    if (cutAttributes.GetUserString(PocketDataKey) is {} pocketKey)
      metadata.SetUserString(PocketDataKey, pocketKey);
    return vGrain.AddAutomaticGuide(doc, outline, plane, direction, members, new[] { group },
      cutAttributes.LayerIndex, metadata, preferredCenter);
  }

  private static Vector3d MainPocketGrainDirection(Curve outline, double tolerance)
  {
    var plane = Plane.WorldXY;
    plane.Origin = outline.PointAtStart;
    if (PlanarFit.FitCurve(outline, plane, double.MaxValue, tolerance) is {} box)
      return box.Width >= box.Height ? box.Plane.XAxis : box.Plane.YAxis;
    var bounds = outline.GetBoundingBox(true);
    return bounds.IsValid && bounds.Diagonal.Y > bounds.Diagonal.X ? Vector3d.YAxis : Vector3d.XAxis;
  }

  // ── Stage 5: Main pocket ────────────────────────────────────────────────────

  private static int BuildMainPocket(RhinoDoc doc, List<(Curve Curve, Point3d Center)> mainPicks,
                                       Parts seam, Parts fin,
                                       Point3d centroid, int cut1Idx,
                                       double tol, HashSet<Guid> globalExclude, WidthFit widthFit,
                                       NestWorkflow.PartMaterialAssignment? material,List<(double Inner,double Outer)> stripLengths,
                                       IReadOnlyCollection<int> sourceGroups, Line? centerAxis, double centerTolerance)
  {
    double pocketDepth = _mainPktDepth;
    int refIdx = EnsureLayer(doc, _layerRef, _layerRefColor);
    const double extLen  = 24.0; // Temporary side-extension length in model units; greater than expected gaps.

    L($"BuildMainPocket: pocketDepth={pocketDepth}  picks={mainPicks.Count}");
    int built = 0;
    foreach (var (mc, pktCenter) in mainPicks)
    {
      var adjSeam = ClosestOf(mc, seam.Top, seam.Bottom, seam.Left, seam.Right);
      if (adjSeam == null) { L($"  mc: no adjSeam"); continue; }

      // Dedup: delete any previously created pocket objects for this same seam
      var seamMid = adjSeam.PointAtNormalizedLength(0.5);
      var seamKey = PocketKeyAt(seamMid, false);
      var grpName  = "vBiminiPkt:" + seamKey;
      var toDelete = new List<Guid>();

      // Primary: find by UserString tag (set on every object since build 1817)
      foreach (var o in doc.Objects)
        if (o.Attributes.GetUserString(PocketDataKey) == seamKey && IsLocalPocketOutput(o.Attributes))
          toDelete.Add(o.Id);

      // Fallback: find by named group (named group also set since build 1817)
      if (toDelete.Count == 0)
      {
        for (var gi = 0; gi < doc.Groups.Count; gi++)
        {
          if (doc.Groups.GroupName(gi) == grpName)
          {
            var grouped = doc.Objects.FindByGroup(gi);
            if (grouped != null) foreach (var go in grouped.Where(obj => IsLocalPocketOutput(obj.Attributes))) toDelete.Add(go.Id);
            break;
          }
        }
      }

      var dedupTagged = toDelete.Count > 0;
      L($"  mc: seamKey={seamKey}  dedup found={toDelete.Count}  tagged={dedupTagged}");
      foreach (var delId in toDelete) doc.Objects.Delete(delId, true);

      var zipperRaw = OffsetToward(adjSeam, centroid, pocketDepth, tol);
      if (zipperRaw == null) { L($"  mc: zipperRaw offset failed"); continue; }

      var adjFin = ClosestOf(adjSeam, fin.Top, fin.Bottom, fin.Left, fin.Right);
      if (adjFin == null) { L("  mc: no adjFin/sew curve"); continue; }
      adjFin.ClosestPoint(pktCenter, out var tFinished);
      var ptFinished = adjFin.PointAt(tFinished);
      adjSeam.ClosestPoint(pktCenter, out var tCut);

      // SidePktOutward comes from the side sew curves, not the side CUT1 curves.
      var offLeft  = fin.Left  != null ? OffsetAway(fin.Left,  centroid, _sidePktOutward, tol) : null;
      var offRight = fin.Right != null ? OffsetAway(fin.Right, centroid, _sidePktOutward, tol) : null;
      if (offLeft == null || offRight == null) { L($"  mc: offLeft={offLeft != null} offRight={offRight != null} finL={fin.Left != null} finR={fin.Right != null}"); continue; }

      // Only the two main curves are mirrored: CUT1 and sew.  Both use the side
      // sew curve as the mirror plane and both are trimmed to the side offset.
      Curve? mirLeft = null, mirRight = null;
      Curve? sewMirLeft = null, sewMirRight = null;
      if (fin.Left != null)
      {
        var c = FindSharedEndpoint(adjFin, fin.Left);
        if (c.IsValid)
        {
          mirLeft = TrimFlareToSide(BuildMirroredEnd(adjSeam, fin.Left, c, pocketDepth, extLen), offLeft, extLen, tol);
          sewMirLeft = TrimFlareToSide(BuildMirroredEnd(adjFin, fin.Left, c, pocketDepth, extLen), offLeft, extLen, tol);
        }
      }
      if (fin.Right != null)
      {
        var c = FindSharedEndpoint(adjFin, fin.Right);
        if (c.IsValid)
        {
          mirRight = TrimFlareToSide(BuildMirroredEnd(adjSeam, fin.Right, c, pocketDepth, extLen), offRight, extLen, tol);
          sewMirRight = TrimFlareToSide(BuildMirroredEnd(adjFin, fin.Right, c, pocketDepth, extLen), offRight, extLen, tol);
        }
      }
      L($"  mc: adjFin={adjFin != null}  mirLeft={mirLeft != null}  mirRight={mirRight != null}  sewMirLeft={sewMirLeft != null}  sewMirRight={sewMirRight != null}");

      // Build closed pocket outline: adjSeam (top) → mirRight → offRight → perpR
      //   → zipper (full width to finished sides) → perpL → offLeft → mirLeft → back
      var pocketOutline = BuildPocketOutline(adjSeam, mirLeft, mirRight,
                                             offLeft, offRight, zipperRaw, fin.Left, fin.Right, extLen, tol,
                                             out var pocketSegments,out var stripEdges);

      // Collect objects inside the pocket boundary before moving.
      // Then remove only strictly-inside side-strip content from the copied pocket objects.
      // Boundary curves, including the side sew curve, remain in the pocket copy.
      var interiorObjects = new List<(GeometryBase Geom, ObjectAttributes Attr)>();
      L($"  mc: pocketOutline={pocketOutline != null}  closed={(pocketOutline?.IsClosed)}  globalExclude={globalExclude.Count}");
      if (pocketOutline != null)
        L($"  mc: outline bbox={pocketOutline.GetBoundingBox(true)}");
      if (pocketOutline != null && pocketOutline.IsClosed)
      {
        interiorObjects = CollectInsideObjects(doc, globalExclude, pocketOutline, Plane.WorldXY, tol,
          centerAxis, centerTolerance, ptFinished, adjSeam.PointAt(tCut));

        var sideStrips = BuildSideStripBoundaries(adjFin!, fin.Left, offLeft, seam.Left,
                                                  fin.Right, offRight, seam.Right,
                                                  zipperRaw, extLen, tol);
        foreach (var strip in sideStrips)
        {
          var removed = RemoveSideStripFromCollectedCopies(ref interiorObjects, strip, Plane.WorldXY, tol);
          L($"  mc: side-strip removed-from-copy={removed}  bbox={strip.GetBoundingBox(true)}");
        }
      }
      L($"  mc: interior collected={interiorObjects.Count}");

      // outDir = perpendicular to adjSeam pointing outward, derived from the zipper offset.
      var adjMid = adjSeam.PointAtNormalizedLength(0.5);
      var outDir = adjMid - zipperRaw.PointAtNormalizedLength(0.5);
      outDir.Unitize();

      var distToMove = pocketOutline != null && pocketOutline.IsClosed
        ? PocketClearanceMove(pocketOutline, adjSeam, outDir, _pktSeamClearance, keepMidpointWithoutSamples: false, "mc")
        : pocketDepth + _pktSeamClearance;
      var xf = Transform.Translation(outDir * distToMove);

      var addedIds = new List<Guid>();
      using var outlineAttr = MakeAttr(cut1Idx);
      outlineAttr.SetUserString(PocketDataKey, seamKey);
      int outlineCount = 0;
      if (pocketOutline != null)
      {
        pocketOutline.Transform(xf);

        // Geo-fallback dedup: for untagged pockets from pre-1817 builds, find existing closed
        // curves whose bounding box matches the new pocket outline and delete their whole group.
        if (!dedupTagged)
        {
          var newBbox = pocketOutline.GetBoundingBox(true);
          var newArea = newBbox.Diagonal.X * newBbox.Diagonal.Y;
          var geoFound = new List<Guid>();
          foreach (var o in doc.Objects)
          {
            if (globalExclude.Contains(o.Id) || !IsLocalPocketOutput(o.Attributes)) continue;
            if (o.Geometry is not Curve crv || !crv.IsClosed) continue;
            var ob = crv.GetBoundingBox(true);
            var ix = BoundingBox.Intersection(newBbox, ob);
            if (!ix.IsValid) continue;
            var ixArea  = ix.Diagonal.X  * ix.Diagonal.Y;
            var objArea = ob.Diagonal.X  * ob.Diagonal.Y;
            if (ixArea > 0.5 * newArea && ixArea > 0.5 * objArea)
              geoFound.Add(o.Id);
          }
          if (geoFound.Count > 0)
          {
            // Expand to full groups; skip if group contains any protected (excluded) objects
            var geoIds = new HashSet<Guid>();
            foreach (var id in geoFound)
            {
              var obj = doc.Objects.FindId(id);
              if (obj == null) continue;
              var grps = obj.Attributes.GetGroupList();
              var safe = true;
              var ids  = new HashSet<Guid> { id };
              if (grps != null)
              {
                foreach (var gi in grps)
                {
                  var grouped = doc.Objects.FindByGroup(gi);
                  if (grouped == null) continue;
                  foreach (var go in grouped)
                  {
                  if (globalExclude.Contains(go.Id) || !IsLocalPocketOutput(go.Attributes)) { safe = false; break; }
                    ids.Add(go.Id);
                  }
                  if (!safe) break;
                }
              }
              if (safe) foreach (var i in ids) geoIds.Add(i);
            }
            L($"  mc: geo fallback dedup: deleting {geoIds.Count} untagged pocket objects");
            foreach (var id in geoIds) doc.Objects.Delete(id, true);
          }
        }

        AddCurveSegments(doc, pocketSegments, outlineAttr, addedIds, xf);
        outlineCount = addedIds.Count;

        // Add matching mirrored sew curves only after the CUT1 outline exists.
        var plotIdxMain = EnsureLayer(doc, _layerPlot, _layerPlotColor);
        foreach (var sewMir in new[] { sewMirLeft, sewMirRight })
        {
          if (sewMir == null)
            continue;

          var copy = sewMir.DuplicateCurve();
          copy.Transform(xf);

          var sewAttr = MakeAttr(plotIdxMain);
          sewAttr.SetUserString("vBiminiPkt", seamKey);

          var sewId = doc.Objects.AddCurve(copy, sewAttr);
          if (sewId != Guid.Empty) addedIds.Add(sewId);
        }
      }

      // Keep the center reference on the finished cover, not on the pocket copy.
      EnsureCoverReferencePoint(doc, ptFinished, refIdx, sourceGroups, tol, PocketCenterReferenceKey, seamKey);

      var copies = new List<(Guid Original, Guid Copy)>();
      foreach (var (geom, geomAttr) in interiorObjects)
        CopyGeneratedDetail(doc, geom, geomAttr, outlineAttr, xf, addedIds, copies);

      // A width split can give each cut piece a different long axis.
      var allowances = LinkGeneratedSeams(doc, pocketOutline, [(adjSeam, adjFin), (mirLeft, sewMirLeft), (mirRight, sewMirRight)],
        outlineAttr, xf, addedIds, outlineCount, tol);
      Vector3d GrainDirection(Curve outline) => MainPocketGrainDirection(outline, tol);
      if (!TryReplaceWithWidthSplit(doc, widthFit, "Main pocket", pocketOutline, adjSeam,
            outlineAttr, addedIds, outlineCount, tol, copies, xf, allowances, new PocketCenter(ptFinished, xf), material, GrainDirection))
      {
        RebindGeneratedNotches(doc, copies, allowances.Select(seam => seam.Finished), xf, tol);
        FinishGeneratedPart(doc, widthFit, pocketOutline,
          widthFit.Grain && pocketOutline != null ? GrainDirection(pocketOutline) : Vector3d.XAxis,
          outlineAttr, addedIds, grpName, material);
      }
      if(outlineCount>0)
      {
        built++;
        if(pocketOutline is {IsClosed:true}&&(widthFit.Binding||widthFit.Flap))
          stripLengths.Add((widthFit.Binding?stripEdges.Inner?.GetLength()??0:0,
                            widthFit.Flap?stripEdges.Outer?.GetLength()??0:0));
      }
    }
    return built;
  }

  // ── Stage 6: Secondary pocket ──────────────────────────────────────────────

  // Builds a secondary pocket sleeve and places ±halfInner reference marks on the finished curve.
  // Width formula from BiminiSecondary.py.
  // Pocket: seam segment (top) + straight side walls + inward-offset zipper (bottom),
  //         corners filleted at SecFilletR.  Moved outward by binary-search PktSeamClearance.
  // The ±halfInner stitch marks remain stationary on the finished (PLOT) curve.
  private static double CalculateSecondaryPocketLength(
    List<(Curve Curve, Point3d Center)> secPicks,
    List<(Curve Curve, Point3d Center)> mainPicks,
    double unitsPerInch)
  {
    var refCurve = mainPicks.Count > 0 ? mainPicks[0].Curve : secPicks[0].Curve;
    var mainHalf = refCurve.GetLength() / 2.0;
    var step = ZipperSizeStepInches * unitsPerInch;
    var length = Math.Ceiling(mainHalf / step) * step;
    if (length - mainHalf < ZipperLengthClearanceInches * unitsPerInch)
      length += step;

    L($"Secondary pocket proposed length: mainHalf={mainHalf:F3}" +
      $" length={length:F3}");
    return length;
  }

  private static bool TryResolveSecondaryPocketLength(
    RhinoDoc doc,
    double current,
    double tolerance,
    WidthOptions widthOptions,
    out double resolved)
  {
    resolved = current;
    if (!TryFindPreviousSecondaryPocketLength(doc, out var previous) ||
        Math.Abs(current - previous) <= tolerance ||
        (TryReadSecondaryLength(doc, PreviousSecondaryTargetLengthKey, out var target) &&
         Math.Abs(current - target) <= tolerance))
    {
      return true;
    }

    var currentText = FormatSecondaryPocketLength(current);
    var previousText = FormatSecondaryPocketLength(previous);
    L($"Secondary pocket length differs: current={currentText}" +
      $" previous={previousText}");
    RhinoApp.WriteLine(
      $"Secondary pocket current length: {currentText}; previous length: {previousText}.");

    using var getter = new GetOption();
    getter.EnableTransparentCommands(true);
    getter.SetCommandPrompt(
      $"Current length {currentText}; previous length {previousText}. Use previous length");
    var yesOption = getter.AddOption("Yes");
    var noOption = getter.AddOption("No");
    widthOptions.AddTo(getter);
    while (true)
    {
      var result = getter.Get();
      if (result == GetResult.Cancel)
        return false;
      if (result != GetResult.Option)
        continue;

      var optionIndex = getter.Option().Index;
      if (optionIndex == yesOption)
      {
        resolved = previous;
        L($"Secondary pocket length choice: previous={previousText}");
        return true;
      }
      if (optionIndex == noOption)
      {
        L($"Secondary pocket length choice: current={currentText}");
        return true;
      }
      widthOptions.Save();
    }
  }

  private static bool TryFindPreviousSecondaryPocketLength(
    RhinoDoc doc,
    out double length)
  {
    var found = TryReadSecondaryLength(doc, PreviousSecondaryLengthKey, out length);
    if (found)
      L($"Previous secondary pocket length: {FormatSecondaryPocketLength(length)}");
    return found;
  }

  private static bool TryReadSecondaryLength(RhinoDoc doc, string key, out double length) =>
    double.TryParse(doc.Strings.GetValue(SectionName, key), NumberStyles.Float, CultureInfo.InvariantCulture, out length)
    && double.IsFinite(length) && length > 0;

  private static string FormatSecondaryPocketLength(double length) =>
    length.ToString("0.###", CultureInfo.InvariantCulture);

  private static void StorePreviousSecondaryPocketLength(
    RhinoDoc doc,
    double length, double targetLength)
  {
    doc.Strings.SetString(
      SectionName,
      PreviousSecondaryLengthKey,
      length.ToString("R", CultureInfo.InvariantCulture));
    doc.Strings.SetString(SectionName, PreviousSecondaryTargetLengthKey,
      targetLength.ToString("R", CultureInfo.InvariantCulture));
    L($"Stored document secondary pocket length: " +
      FormatSecondaryPocketLength(length));
  }

  private static bool ShouldFitSecondaryPocket(double excess, double pocketTolerance, double geometryTolerance) =>
    pocketTolerance > 0 && excess > geometryTolerance && excess <= pocketTolerance + geometryTolerance;

  private static double? FindPocketFitLength(double width, double length, double tolerance,
    Func<double, double> measureCutWidth)
  {
    double lower = SecondaryFoldInset * 2.0, upper = length;
    double? best = null;
    for (int i = 0; i < PocketFitSteps && upper - lower > tolerance; i++)
    {
      double candidate = (lower + upper) * 0.5;
      double span = measureCutWidth(candidate);
      if (!double.IsFinite(span) || span <= tolerance) return null;
      if (span > width) upper = candidate;
      else
      {
        best = candidate;
        if (span >= width - tolerance) break;
        lower = candidate;
      }
    }
    return best;
  }

  private static bool TryWidthFrame(Curve outline, Curve longEdge, out Plane frame)
  {
    var lengthwise = longEdge.PointAtEnd - longEdge.PointAtStart;
    lengthwise.Z = 0;
    if (!lengthwise.Unitize()) { frame = Plane.Unset; return false; }
    frame = new Plane(outline.PointAtStart, new Vector3d(lengthwise.Y, -lengthwise.X, 0), lengthwise);
    return frame.IsValid;
  }

  private static double WidthInFrame(Curve outline, Plane frame)
  {
    var bounds = outline.GetBoundingBox(frame);
    return bounds.IsValid ? bounds.Max.Y - bounds.Min.Y : double.PositiveInfinity;
  }

  private sealed record PocketCenter(Point3d SourcePoint, Transform Placement);
  private sealed record PocketSplitLabel(RhinoObject Label, Guid Notch, string? Components, double Distance);

  private static Guid LabelNotchId(RhinoObject obj) =>
    Guid.TryParse(obj.Attributes.GetUserString(MatchingNotches.Prefix + "notch_id"), out var id) ? id : Guid.Empty;

  private static bool IsNotchRole(RhinoObject obj, string role) =>
    obj.Attributes.GetUserString(MatchingNotches.Prefix + "object_role") == role;

  private static int CenterSeamIndex(IReadOnlyList<double> seams, double center, double anchor, double tolerance)
  {
    if (Math.Abs(anchor - center) > tolerance) return -1;
    int result = -1;
    for (int i = 0; i < seams.Count; i++)
      if (Math.Abs(seams[i] - center) <= tolerance && Math.Abs(seams[i] - anchor) <= tolerance &&
          (result < 0 || Math.Abs(seams[i] - anchor) < Math.Abs(seams[result] - anchor)))
        result = i;
    return result;
  }

  private static Dictionary<int, PocketSplitLabel> FindPocketSplitLabels(RhinoDoc doc,
    IReadOnlyList<RhinoObject> details, PlanarPartSplitter.Proposal proposal, PocketCenter center, double tolerance)
  {
    var movedCenter = center.SourcePoint;
    movedCenter.Transform(center.Placement);
    double centerY = PlanarPartSplitter.FrameY(proposal.Frame, movedCenter);
    var labels = details.Where(obj => obj.Geometry is TextEntity && IsNotchRole(obj, "label")).ToLookup(LabelNotchId);
    var matched = new Dictionary<int, PocketSplitLabel>();
    foreach (var obj in details)
    {
      var notch = LabelNotchId(obj);
      if (notch == Guid.Empty || obj.Geometry is not Curve || !IsNotchRole(obj, "notch")) continue;

      // Pocket copies still carry the source station and IDs. Resolve it on the source,
      // then compare it in the same coordinates as the proposed cuts.
      var original = doc.Objects.FindId(notch);
      if (!MatchingNotches.TryPoint(doc, original?.Attributes ?? obj.Attributes, "curve_point", out var anchor))
        continue;
      anchor.Transform(center.Placement);
      int seam = CenterSeamIndex(proposal.Seams, centerY, PlanarPartSplitter.FrameY(proposal.Frame, anchor), tolerance);
      if (seam < 0) continue;
      var distance = anchor.DistanceToSquared(movedCenter);
      if (matched.TryGetValue(seam, out var current) && current.Distance <= distance) continue;
      var label = labels[notch].FirstOrDefault() ?? (doc.Objects.FindByUserString(
        MatchingNotches.Prefix + "notch_id", notch.ToString("D"), true) ?? [])
        .FirstOrDefault(item => item.Geometry is TextEntity && IsNotchRole(item, "label") && LabelNotchId(item) == notch);
      if (label == null) continue;
      matched[seam] = new PocketSplitLabel(label, notch,
        obj.Attributes.GetUserString(MatchingNotches.Prefix + "component_set"), distance);
    }
    return matched;
  }

  private static bool ReplacedCenterNotch(RhinoObject obj, PocketSplitLabel replacement)
  {
    if (IsNotchRole(obj, "label")) return LabelNotchId(obj) == replacement.Notch;
    return IsNotchRole(obj, "notch") && (LabelNotchId(obj) == replacement.Notch ||
      (!string.IsNullOrEmpty(replacement.Components) &&
       obj.Attributes.GetUserString(MatchingNotches.Prefix + "component_set") == replacement.Components));
  }

  private static void AddPocketSplitLabel(RhinoDoc doc, PocketSplitLabel transfer, Curve seam, Vector3d intoAllowance,
    double allowance, double tolerance, Action<GeometryBase, ObjectAttributes, string?> add, string? pocketKey)
  {
    if (transfer.Label.Geometry is not TextEntity source) return;
    using var text = (TextEntity)source.Duplicate();
    using var attributes = transfer.Label.Attributes.Duplicate();
    foreach (var key in attributes.GetUserStrings().AllKeys)
      if (key != null && key.StartsWith(MatchingNotches.Prefix, StringComparison.Ordinal))
        attributes.SetUserString(key, null);
    attributes.SetUserString(PocketDataKey, pocketKey);

    var mid = seam.PointAtNormalizedLength(0.5);
    var offset = allowance > tolerance ? allowance * 0.5 : -text.TextHeight;
    text.Plane = MatchingLabels.FacingPlane(doc, mid + intoAllowance * offset,
      seam.PointAtEnd - seam.PointAtStart, intoAllowance, null);
    text.Justification = TextJustification.MiddleCenter;
    var size = text.GetBoundingBox(text.Plane);
    if (size.IsValid)
    {
      var scale = PocketLabelFill * seam.GetLength() / Math.Max(tolerance, size.Diagonal.X);
      if (allowance > tolerance) scale = Math.Min(scale, PocketLabelFill * allowance / Math.Max(tolerance, size.Diagonal.Y));
      if (scale > 0 && scale < 1) text.TextHeight *= scale;
    }
    add(text, attributes, "Pocket split label");
  }

  private static bool TryReplaceWithWidthSplit(RhinoDoc doc, WidthFit fit, string partName, Curve? outline,
    Curve longEdge, ObjectAttributes cutAttributes, List<Guid> originalIds, int outlineCount, double tol,
    List<(Guid Original, Guid Copy)> detailCopies, Transform detailPlacement, IReadOnlyList<GeneratedSeam> inheritedSeams,
    PocketCenter? center = null, NestWorkflow.PartMaterialAssignment? material = null, Func<Curve, Vector3d>? grainDirection = null)
  {
    if (!fit.Enabled || originalIds.Count == 0) return false;
    if (outline == null || !outline.IsClosed || outlineCount == 0 || !TryWidthFrame(outline, longEdge, out var frame))
    {
      RhinoApp.WriteLine($"vBiminiParts: could not check the width of {partName}; left it unsplit.");
      return false;
    }

    var bounds = outline.GetBoundingBox(frame);
    if (bounds.IsValid && bounds.Max.Y - bounds.Min.Y <= fit.Width + tol) return false;
    var settings = new PlanarPartSplitter.Settings(fit.Width, Math.Max(0, _seamAllowance),
      Spacing: PlanarPartSplitter.SpacingMode.Even);
    var added = new List<Guid>();
    var groups = new List<int>();
    var removed = new List<RhinoObject>();
    try
    {
      var proposal = PlanarPartSplitter.AtPosition(frame, bounds.Min.Y, bounds.Max.Y, settings, null);
      if (proposal == null || proposal.Seams.Count == 0 || !PlanarPartSplitter.Valid(proposal, settings, tol))
        throw new InvalidOperationException("no cut plan fits within the width including seam allowance");

      var originals = originalIds.Select(id => doc.Objects.FindId(id) ??
        throw new InvalidOperationException("a generated object is missing")).ToArray();
      var details = originals.Skip(outlineCount).ToArray();
      var inherited = inheritedSeams.ToDictionary(seam => seam.Finished, seam => seam.Width);
      var originalDetails = detailCopies.ToDictionary(copy => copy.Copy, copy => copy.Original);
      using var inheritedProfile = inherited.Count == 0 ? null : new vSeam.SplitAllowanceProfile(
        details.Where(obj => inherited.ContainsKey(obj.Id) && obj.Geometry is Curve)
          .Select(obj => (((Curve)obj.Geometry).DuplicateCurve(), inherited[obj.Id])).ToArray(), false, 0);
      var centerLabels = center == null ? new Dictionary<int, PocketSplitLabel>() :
        FindPocketSplitLabels(doc, details, proposal, center,
          Math.Max(tol, PocketCenterToleranceInches * fit.UnitsPerInch));
      var assigned = new HashSet<Guid>();
      var gap = SplitPieceGapInches * fit.UnitsPerInch;
      int plot = EnsureLayer(doc, _layerPlot, _layerPlotColor);
      using var seamAttributes = cutAttributes.Duplicate();
      seamAttributes.LayerIndex = plot;
      for (int index = 0; index <= proposal.Seams.Count; index++)
      {
        var (lower, upper) = PlanarPartSplitter.Band(proposal, index, settings.Allowance);
        var (sewLower, sewUpper) = PlanarPartSplitter.Band(proposal, index, 0);
        var outlines = PlanarPartSplitter.ClipBand(outline, frame, lower, upper, tol);
        var nominal = Array.Empty<Curve>();
        try
        {
          nominal = PlanarPartSplitter.ClipBand(outline, frame, sewLower, sewUpper, tol);
          if (outlines.Length != 1 || nominal.Length != 1 || !outlines[0].IsClosed || !nominal[0].IsClosed ||
              WidthInFrame(outlines[0], frame) > fit.Width + tol)
            throw new InvalidOperationException("a split did not form a single closed band at the required width");

          int group = doc.Groups.Add();
          if (group < 0) throw new InvalidOperationException("could not group a split piece");
          groups.Add(group);
          int firstId = added.Count;
          var copies = new List<(Guid Original, Guid Copy)>();
          var newSews = new List<Guid>();
          var place = Transform.Translation(frame.YAxis * (index * (2 * settings.Allowance + gap)));
          Guid Save(GeometryBase geometry, ObjectAttributes attributes, string? name = null, Guid sourceId = default)
          {
            using var copy = geometry.Duplicate();
            using var attr = attributes.Duplicate();
            attr.RemoveFromAllGroups();
            attr.AddToGroup(group);
            attr.ObjectId = Guid.Empty;
            vSeam.ClearSplitAllowanceLink(attr);
            if (name != null) attr.Name = name;
            if (!copy.Transform(place)) throw new InvalidOperationException("could not position a split piece");
            var id = AddObjectToDoc(doc, copy, attr);
            if (id == Guid.Empty) throw new InvalidOperationException("could not add a split object");
            added.Add(id);
            if (sourceId != Guid.Empty) copies.Add((sourceId, id));
            return id;
          }

          var cut = Save(outlines[0], cutAttributes, $"{partName} {index + 1}");
          foreach (var seamIndex in new[] { index - 1, index })
          {
            if (seamIndex < 0 || seamIndex >= proposal.Seams.Count) continue;
            using var seamLine = PlanarPartSplitter.Seam(outline, frame, proposal.Seams[seamIndex], tol);
            if (seamLine == null) throw new InvalidOperationException("could not locate a split sew line");
            var sewPieces = PlanarPartSplitter.ClipCurve(seamLine, outlines[0], frame, tol);
            try
            {
              if (sewPieces.Count == 0) throw new InvalidOperationException("a split sew line is missing");
              foreach (var sew in sewPieces) newSews.Add(Save(sew, seamAttributes, "Split sew line"));
              if (centerLabels.TryGetValue(seamIndex, out var label))
                AddPocketSplitLabel(doc, label, sewPieces.OrderByDescending(sew => sew.GetLength()).First(),
                  frame.YAxis * (seamIndex == index ? 1 : -1), settings.Allowance, tol,
                  (geometry, attributes, name) => Save(geometry, attributes, name), cutAttributes.GetUserString(PocketDataKey));
            }
            finally { foreach (var sew in sewPieces) sew.Dispose(); }
          }

          foreach (var obj in details)
          {
            if (centerLabels.Values.Any(label => ReplacedCenterNotch(obj, label))) continue;
            if (obj.Geometry is Curve detail)
            {
              var segments = PlanarPartSplitter.ClipCurve(detail, nominal[0], frame, tol);
              try
              {
                // Keep end marks on pieces they cross, but make them reach through the allowance.
                if (obj.Attributes.GetUserString(PocketFinishEndKey) != null && segments.Any(segment => segment.GetLength() > tol))
                {
                  var extended = PlanarPartSplitter.ClipCurve(detail, outlines[0], frame, tol);
                  foreach (var segment in segments) segment.Dispose();
                  segments = extended;
                }
                foreach (var segment in segments)
                  if (segment.GetLength() > tol) Save(segment, obj.Attributes, sourceId: obj.Id);
              }
              finally { foreach (var segment in segments) segment.Dispose(); }
            }
            else if (!assigned.Contains(obj.Id))
            {
              var location = RepresentativePoint(obj.Geometry);
              if (!location.IsValid) throw new InvalidOperationException("could not locate a detail in the split");
              var y = PlanarPartSplitter.FrameY(frame, location);
              if (index == proposal.Seams.Count || y <= sewUpper + tol)
              {
                Save(obj.Geometry, obj.Attributes, sourceId: obj.Id);
                assigned.Add(obj.Id);
              }
            }
          }
          var retained = copies.Where(copy => inherited.ContainsKey(copy.Original)).Select(copy => copy.Copy).ToArray();
          vSeam.RegisterSplitPanelAllowance(doc, cut, retained, newSews, settings.Allowance, place, inheritedProfile);
          RebindGeneratedNotches(doc, copies.Select(copy => (originalDetails.GetValueOrDefault(copy.Original, copy.Original), copy.Copy)).ToList(),
            retained.Concat(newSews), place * detailPlacement, tol);
          if (fit.Grain)
          {
            using var placed = outlines[0].DuplicateCurve();
            if (placed.Transform(place))
            {
              var grain = AddPartGrain(doc, placed, grainDirection?.Invoke(placed) ?? frame.YAxis,
                cutAttributes, added.Skip(firstId).ToArray(), group);
              if (grain != Guid.Empty) added.Add(grain);
            }
          }
        }
        finally { foreach (var boundary in outlines.Concat(nominal)) boundary.Dispose(); }
      }

      // Only replace the geometry produced by this run, once all new groups exist.
      foreach (var obj in originals)
      {
        if (!doc.Objects.Delete(obj, true, true)) throw new InvalidOperationException("could not replace a generated object");
        removed.Add(obj);
      }
      if (material != null)
        foreach (var group in groups) NestWorkflow.AssignInheritedPartMaterial(doc, group, material);
      originalIds.Clear();
      originalIds.AddRange(added);
      L($"{partName}: width split into {groups.Count} pieces, material width={fit.Width:G6}");
      return true;
    }
    catch (Exception ex)
    {
      foreach (var id in added)
        if (doc.Objects.FindId(id) is {} obj) doc.Objects.Delete(obj, true, true);
      foreach (var group in groups)
      {
        if (material != null && doc.Groups[group] is { IsDeleted: false } entry)
          doc.Strings.Delete(PartGroupData.NestSection, PartGroupData.GroupKey(entry.Id));
        doc.Groups.Delete(group);
      }
      foreach (var obj in removed) doc.Objects.Undelete(obj);
      L($"{partName}: width split failed: {ex.Message}");
      RhinoApp.WriteLine($"vBiminiParts: could not split {partName} to MaterialWidth ({ex.Message}); left it unsplit.");
      return false;
    }
  }

  private sealed record SecondaryShape(Curve Outline, Point3d Left, Point3d Right, Point3d ZipLeft, Point3d ZipRight);

  private static SecondaryShape? BuildSecondaryShape(Curve seam, Curve zipper, Vector3d endDirection,
    double centerLength, double seamLength, double pocketLength, double tolerance)
  {
    var half = pocketLength / 2.0;
    if (!seam.LengthParameter(Math.Max(0, centerLength - half), out var start) ||
        !seam.LengthParameter(Math.Min(seamLength, centerLength + half), out var end))
      return null;

    using var segment = seam.Trim(start, end);
    if (segment == null) return null;
    var left = segment.PointAtStart;
    var right = segment.PointAtEnd;

    double ZipperParameter(Point3d point)
    {
      const double wallProbeLength = 80.0; // Model-unit ray reach on each side of the seam for finding the zipper.
      using var ray = new LineCurve(point - endDirection * wallProbeLength, point + endDirection * wallProbeLength);
      using var hits = Intersection.CurveCurve(ray, zipper, tolerance, tolerance);
      if (hits is { Count: > 0 })
        return hits.OrderBy(hit => point.DistanceToSquared(hit.PointA)).First().ParameterB;
      zipper.ClosestPoint(point, out var parameter);
      return parameter;
    }

    var zipLeftParam = ZipperParameter(left);
    var zipRightParam = ZipperParameter(right);
    using var zip = zipper.Trim(Math.Min(zipLeftParam, zipRightParam), Math.Max(zipLeftParam, zipRightParam));
    if (zip == null) return null;
    if (zipLeftParam < zipRightParam) zip.Reverse();
    var zipRight = zip.PointAtStart;
    var zipLeft = zip.PointAtEnd;
    using var wallRight = new LineCurve(right, zipRight);
    using var wallLeft = new LineCurve(zipLeft, left);
    var outline = BuildSecondaryOutline(segment, wallRight, zip, wallLeft, tolerance);
    return outline == null ? null : new SecondaryShape(outline, left, right, zipLeft, zipRight);
  }

  private static int BuildSecondaryPockets(
    RhinoDoc doc,
    List<(Curve Curve, Point3d Center)> secPicks,
    List<(Curve Curve, Point3d Center)> mainPicks,
    double pocketLength,
    Parts seam, Parts fin,
    Point3d centroid, int cut1Idx,
    double tol, HashSet<Guid> globalExclude, WidthFit widthFit, NestWorkflow.PartMaterialAssignment? material,
    List<SecondaryFoldMark> sourceFoldMarks, IReadOnlyCollection<int> sourceGroups, Line? centerAxis, double centerTolerance)
  {
    var refIdx   = EnsureLayer(doc, _layerRef,  _layerRefColor);
    var plotIdx  = EnsureLayer(doc, _layerPlot, _layerPlotColor);
    var pktDepth  = _secPktDepth;

    L($"BuildSecondaryPockets: secondary={pocketLength}  depth={pktDepth}");
    int built = 0;

    foreach (var (secCrv, pickPt) in secPicks)
    {
      var adjSeam = ClosestOf(secCrv, seam.Top, seam.Bottom, seam.Left, seam.Right);
      var adjFin  = ClosestOf(secCrv, fin.Top,  fin.Bottom,  fin.Left,  fin.Right);
      if (adjSeam == null) { L("  sc: no adjSeam"); continue; }
      if (ReadSecondaryEdgeProfile(adjFin ?? adjSeam, centroid, tol) is not { Bulge: SecondaryBulge.Outward })
      {
        RhinoApp.WriteLine("vBiminiParts: skipped a secondary pocket whose finished edge does not bulge outward.");
        continue;
      }

      // Pre-compute finished-curve centers for endLineDir and center line (shared).
      // ptPartnerFinCtr: nearest main fin center, or other secondary's fin center (2-sec/no-main).
      Point3d? ptSecFinCtr = null, ptPartnerFinCtr = null;
      if (adjFin != null)
      {
        adjFin.ClosestPoint(pickPt, out var tCF);
        ptSecFinCtr = adjFin.PointAt(tCF);
      }
      if (mainPicks.Count > 0)
      {
        foreach (var mp in mainPicks)
        {
          var mf = ClosestOf(mp.Curve, fin.Top, fin.Bottom, fin.Left, fin.Right);
          if (mf == null) continue;
          mf.ClosestPoint(mp.Center, out var tMF);
          var cand = mf.PointAt(tMF);
          if (!ptPartnerFinCtr.HasValue ||
              (ptSecFinCtr.HasValue && cand.DistanceTo(ptSecFinCtr.Value) < ptPartnerFinCtr.Value.DistanceTo(ptSecFinCtr.Value)))
            ptPartnerFinCtr = cand;
        }
      }
      else if (secPicks.Count >= 2)
      {
        foreach (var (sc2, sp2) in secPicks)
        {
          if (ReferenceEquals(sc2, secCrv)) continue;
          var sf2 = ClosestOf(sc2, fin.Top, fin.Bottom, fin.Left, fin.Right);
          if (sf2 == null) continue;
          sf2.ClosestPoint(sp2, out var tSF2);
          ptPartnerFinCtr = sf2.PointAt(tSF2);
          break;
        }
      }

      var seamMid = adjSeam.PointAtNormalizedLength(0.5);
      var seamKey = PocketKeyAt(seamMid, true);
      var grpName = "vBiminiPkt:" + seamKey;

      var toDelete = new List<Guid>();
      foreach (var o in doc.Objects)
        if (o.Attributes.GetUserString(PocketDataKey) == seamKey && IsLocalPocketOutput(o.Attributes))
          toDelete.Add(o.Id);
      foreach (var delId in toDelete) doc.Objects.Delete(delId, true);
      L($"  sc: seamKey={seamKey}  dedup={toDelete.Count}");

      // Center and end direction stay fixed while the cut outline is fitted.
      adjSeam.ClosestPoint(pickPt, out var tCtr);
      var sCtr      = adjSeam.GetLength(new Interval(adjSeam.Domain.Min, tCtr));
      var seamLen   = adjSeam.GetLength();

      // Inward offset → full zipper curve.
      using var zipFull = OffsetToward(adjSeam, centroid, pktDepth, tol);
      if (zipFull == null) { L("  sc: zipFull offset failed"); continue; }

      // End-line direction: same source as center line (sec→partner on finished curves).
      Vector3d endLineDir;
      if (ptSecFinCtr.HasValue && ptPartnerFinCtr.HasValue)
        endLineDir = ptPartnerFinCtr.Value - ptSecFinCtr.Value;
      else
      {
        Curve? oppSeam = ReferenceEquals(adjSeam, seam.Top)    ? seam.Bottom
                       : ReferenceEquals(adjSeam, seam.Bottom) ? seam.Top
                       : ReferenceEquals(adjSeam, seam.Left)   ? seam.Right
                       :                                          seam.Left;
        endLineDir = (oppSeam?.PointAtNormalizedLength(0.5) ?? centroid) - adjSeam.PointAtNormalizedLength(0.5);
      }
      if (!endLineDir.Unitize()) { L("  sc: invalid end line direction"); continue; }

      var secondary = pocketLength;
      var shape = BuildSecondaryShape(adjSeam, zipFull, endLineDir, sCtr, seamLen, secondary, tol);
      if (shape == null) { L("  sc: outline build failed"); continue; }
      if (widthFit.Enabled && TryWidthFrame(shape.Outline, adjSeam, out var fitFrame))
      {
        var excess = WidthInFrame(shape.Outline, fitFrame) - widthFit.Width;
        if (ShouldFitSecondaryPocket(excess, widthFit.PocketTolerance, tol))
        {
          var fittedLength = FindPocketFitLength(widthFit.Width, secondary, tol, requested =>
          {
            using var test = BuildSecondaryShape(adjSeam, zipFull, endLineDir, sCtr, seamLen, requested, tol)?.Outline;
            return test == null ? double.NaN : WidthInFrame(test, fitFrame);
          });
          if (fittedLength is {} length &&
              BuildSecondaryShape(adjSeam, zipFull, endLineDir, sCtr, seamLen, length, tol) is {} candidate)
          {
            shape.Outline.Dispose();
            shape = candidate;
            secondary = length;
          }
        }
      }
      using var pocketOutline = shape.Outline;
      var (ptL, ptR, ptZL_ang, ptZR_ang) = (shape.Left, shape.Right, shape.ZipLeft, shape.ZipRight);
      var halfInner = secondary / 2.0 - SecondaryFoldInset;

      // Perpendicular to endLineDir in XY, pointing from ptR toward ptL (toward center).
      var edXY   = new Vector3d(endLineDir.X, endLineDir.Y, 0); edXY.Unitize();
      var perp90 = new Vector3d(-edXY.Y, edXY.X, 0);
      var toLeft = ptL - ptR; toLeft.Z = 0;
      if (Vector3d.Multiply(toLeft, perp90) < 0) perp90 = -perp90;

      // Clip the offset finish lines to the actual cut outline, including the corner fillets.
      var endMarkLines = new List<Line>();
      var bounds = pocketOutline.GetBoundingBox(true);
      foreach (var (wStart, wEnd, pSign) in new (Point3d, Point3d, double)[]
               { (ptR, ptZR_ang, 1.0), (ptL, ptZL_ang, -1.0) })
      {
        var middle = wStart + (wEnd - wStart) * 0.5 + perp90 * (pSign * SecondaryFoldInset);
        var reach = middle.DistanceTo(bounds.Center) + bounds.Diagonal.Length;
        using var probe = new LineCurve(middle - endLineDir * reach, middle + endLineDir * reach);
        var spans = PlanarPartSplitter.ClipCurve(probe, pocketOutline, Plane.WorldXY, tol);
        try
        {
          var span = spans.Where(curve => curve.GetLength() > tol)
            .MinBy(curve => curve.ClosestPoint(middle, out var t) ? middle.DistanceToSquared(curve.PointAt(t)) : double.MaxValue);
          if (span != null) endMarkLines.Add(new Line(span.PointAtStart, span.PointAtEnd));
        }
        finally { foreach (var span in spans) span.Dispose(); }
      }
      L($"  sc: endLineDir={endLineDir}  endMarkLines={endMarkLines.Count}");

      var cutCenter = adjSeam.PointAt(tCtr);
      var foldPoints = adjFin != null && ptSecFinCtr is {} finishedCenter
        ? SecondaryFoldPoints(adjFin, finishedCenter, halfInner, ptL, ptR, tol) : [];
      var interiorObjects = CollectInsideObjects(doc, globalExclude, pocketOutline, Plane.WorldXY, tol,
        centerAxis, centerTolerance, [.. foldPoints, ptSecFinCtr ?? cutCenter, cutCenter]);
      L($"  sc: interior collected={interiorObjects.Count}");

      // Binary-search distToMove for PktSeamClearance.
      var outDir = adjSeam.PointAtNormalizedLength(0.5) - zipFull.PointAtNormalizedLength(0.5);
      outDir.Unitize();

      var distToMove = PocketClearanceMove(pocketOutline, adjSeam, outDir, _pktSeamClearance, keepMidpointWithoutSamples: true, "sc");
      var xf = Transform.Translation(outDir * distToMove);

      pocketOutline.Transform(xf);
      var addedIds = new List<Guid>();

      var outlineAttr = MakeAttr(cut1Idx);
      outlineAttr.SetUserString(PocketDataKey, seamKey);
      AddCurveSegments(doc, ExplodeForOutput(pocketOutline), outlineAttr, addedIds, Transform.Identity);
      int outlineCount = addedIds.Count;

      var copies = new List<(Guid Original, Guid Copy)>();
      foreach (var (geom, geomAttr) in interiorObjects)
        CopyGeneratedDetail(doc, geom, geomAttr, outlineAttr, xf, addedIds, copies);

      // Offset end marks: 1" toward center, PLOT layer, moved with pocket.
      foreach (var endMark in endMarkLines)
      {
        var em = endMark;
        em.Transform(xf);
        using var emAttr = MakeAttr(plotIdx);
        emAttr.SetUserString(PocketDataKey, seamKey);
        emAttr.SetUserString(PocketFinishEndKey, "1");
        var emId = doc.Objects.AddLine(em, emAttr);
        if (emId != Guid.Empty) addedIds.Add(emId);
      }

      var allowances = LinkGeneratedSeams(doc, pocketOutline, [(adjSeam, adjFin)], outlineAttr, xf, addedIds, outlineCount, tol);
      if (!TryReplaceWithWidthSplit(doc, widthFit, "Secondary pocket", pocketOutline, adjSeam,
            outlineAttr, addedIds, outlineCount, tol, copies, xf, allowances,
            new PocketCenter(ptSecFinCtr ?? cutCenter, xf), material))
      {
        RebindGeneratedNotches(doc, copies, allowances.Select(seam => seam.Finished), xf, tol);
        FinishGeneratedPart(doc, widthFit, pocketOutline, adjSeam.PointAtEnd - adjSeam.PointAtStart, outlineAttr, addedIds, grpName, material);
      }

      if (outlineCount > 0)
      {
        foreach (var point in foldPoints) sourceFoldMarks.Add(new SecondaryFoldMark(seamKey, point, adjSeam));
        if (ptSecFinCtr is {} ptSecCtr)
          EnsureCoverReferencePoint(doc, ptSecCtr, refIdx, sourceGroups, tol, PocketCenterReferenceKey, seamKey);
      }

      L($"  sc: added {addedIds.Count} pocket objects for {seamKey}");
      if (addedIds.Count > 0)
        StorePreviousSecondaryPocketLength(doc, secondary, pocketLength);
      if (outlineCount > 0)
      {
        built++;
        var pocketName = ReferenceEquals(adjSeam, seam.Top) ? "Top secondary pocket"
          : ReferenceEquals(adjSeam, seam.Bottom) ? "Bottom secondary pocket" : "Secondary pocket";
        var finished = FormatSecondaryPocketLength(2.0 * halfInner / widthFit.UnitsPerInch);
        var reduction = pocketLength - secondary;
        var fitSummary = reduction > 0
          ? $"shortened by {FormatSecondaryPocketLength(reduction / widthFit.UnitsPerInch)} in to fit {FormatSecondaryPocketLength(widthFit.Width / widthFit.UnitsPerInch)} in material"
          : "not shortened for material width";
        RhinoApp.WriteLine($"vBiminiParts: {pocketName}: {finished} in finished length (fold to fold); {fitSummary}.");
      }
    }
    return built;
  }

  private sealed record SecondaryFoldMark(string PocketKey, Point3d Location, Curve CutEdge);
  private sealed record ExistingFoldNotch(Guid Id, Guid[] SourceIds, Point3d Anchor, Point3d Mouth,
    Point3d Start, Point3d End, bool Straight, bool Generated);

  private static double FoldStationError(Point3d point, Point3d expected, Vector3d tangent, double alongTolerance, double crossTolerance)
  {
    if (!point.IsValid || !expected.IsValid) return double.PositiveInfinity;
    var delta = point - expected;
    double along = delta * tangent;
    return Math.Abs(along) <= alongTolerance && (delta - tangent * along).Length <= crossTolerance
      ? delta.Length : double.PositiveInfinity;
  }

  private static Point3d[] SecondaryFoldPoints(Curve edge, Point3d centerPoint, double halfInner,
    Point3d firstCutEnd, Point3d secondCutEnd, double tolerance)
  {
    if (!edge.ClosestPoint(centerPoint, out double centerParameter) || halfInner <= tolerance) return [];
    double Station(double t) => t <= edge.Domain.Min ? 0 : edge.GetLength(new Interval(edge.Domain.Min, t));
    double center = Station(centerParameter), length = edge.GetLength();
    double left = center - halfInner, right = center + halfInner;
    if ((left < -tolerance || right > length + tolerance) &&
        edge.ClosestPoint(firstCutEnd, out double a) && edge.ClosestPoint(secondCutEnd, out double b))
    {
      // A clipped cut end may land beyond the shorter finished edge.
      double first = Station(a), second = Station(b);
      if (left < -tolerance) left = Math.Min(first, second) + SecondaryFoldInset;
      if (right > length + tolerance) right = Math.Max(first, second) - SecondaryFoldInset;
    }
    var points = new List<Point3d>(2);
    if (left >= -tolerance && left < center - tolerance && edge.LengthParameter(Math.Max(0, left), out double start))
      points.Add(edge.PointAt(start));
    if (right <= length + tolerance && right > center + tolerance && edge.LengthParameter(Math.Min(length, right), out double end))
      points.Add(edge.PointAt(end));
    return points.ToArray();
  }

  private static void AddSecondaryFoldMarks(RhinoDoc doc, List<SecondaryFoldMark> marks,
    IEnumerable<Guid> sourceIds, IReadOnlyCollection<int> sourceGroups, Point3d centroid, int referenceLayer, double tolerance, double unitsPerInch)
  {
    var sources = sourceIds.Distinct().Select(doc.Objects.FindId)
      .Where(obj => obj?.Geometry is Curve).Cast<RhinoObject>().ToArray();
    var style = MatchingNotches.Read(doc);
    var layer = string.IsNullOrWhiteSpace(style.Layer) || LayerSelector.IsCurrentLayerValue(style.Layer, MatchingNotches.CurrentLayer)
      ? doc.Layers.CurrentLayerIndex : EnsureLayer(doc, style.Layer, _layerPlotColor);
    var length = style.Length > tolerance ? style.Length : MatchingNotches.DefaultLength;
    var width = style.Width > tolerance ? style.Width : MatchingNotches.DefaultWidth;
    int missed = 0, missedPoints = 0;
    var expected = marks.GroupBy(mark => mark.PocketKey).ToDictionary(group => group.Key, group => group.ToArray());
    var covered = new Dictionary<string,int>();
    var reused = new HashSet<Guid>();
    var ownedNotches = new HashSet<Guid>();
    var existing = new List<ExistingFoldNotch>();
    var sourceSet = sources.Select(source => source.Id).ToHashSet();
    string sessionKey = NestWorkflow.MetadataPrefix + "session";
    string? session = sources.FirstOrDefault()?.Attributes.GetUserString(sessionKey);
    double alongTolerance = Math.Max(tolerance, SecondaryFoldStationToleranceInches * unitsPerInch);
    double crossTolerance = Math.Max(tolerance, alongTolerance * SecondaryFoldCrossToleranceFraction);
    foreach (var obj in doc.Objects.GetObjectList(ObjectType.Curve))
    {
      if (obj.IsDeleted || !vNotches.IsNotchGeometry(obj) || IsPocketBoundary(obj.Attributes) ||
          obj.Attributes.GetUserString(sessionKey) != session ||
          obj.Attributes.GetUserString(MatchingNotches.Prefix + "notch_enabled") == "0") continue;
      var curve = (Curve)obj.Geometry;
      var ids = MatchingNotches.ReferenceIds(obj.Attributes);
      if (ids.Length == 0 && Guid.TryParse(obj.Attributes.GetUserString(MatchingNotches.Prefix + "curve_id"), out var sourceId)) ids = [sourceId];
      MatchingNotches.TryPoint(doc, obj.Attributes, "curve_point", out var station);
      var start = curve.PointAtStart;
      var end = curve.PointAtEnd;
      bool generated = obj.Attributes.GetUserString(PocketSourceMarkKey) != null &&
        obj.Attributes.GetUserString(MatchingNotches.Prefix + "label_id") == null;
      if (generated && ids.Any(sourceSet.Contains)) ownedNotches.Add(obj.Id);
      existing.Add(new(obj.Id, ids, station, start + (end - start) * 0.5, start, end, curve.IsLinear(tolerance), generated));
    }
    void MarkCovered(string key) => covered[key] = covered.GetValueOrDefault(key) + 1;
    bool ReuseNotch(Guid owner, Point3d anchor, Point3d cutPoint, Vector3d tangent)
    {
      ExistingFoldNotch? best = null;
      double bestError = double.PositiveInfinity;
      double Error(Point3d point, Point3d at) => FoldStationError(point, at, tangent, alongTolerance, crossTolerance);
      foreach (var notch in existing)
      {
        // An editable notch can be referenced to the finished edge even though its mouth sits on the cut edge.
        double error = Math.Min(Error(notch.Anchor, cutPoint), Error(notch.Mouth, cutPoint));
        if (notch.SourceIds.Contains(owner))
        {
          double allowance = cutPoint.IsValid ? cutPoint.DistanceTo(anchor) : 0;
          if (double.IsFinite(FoldStationError(notch.Mouth, anchor, tangent, alongTolerance, allowance + crossTolerance)))
            error = Math.Min(error, Error(notch.Anchor, anchor));
        }
        if (notch.Straight) error = Math.Min(error, Math.Min(Error(notch.Start, cutPoint), Error(notch.End, cutPoint)));
        if (!double.IsFinite(error) || best != null && (!best.Generated && notch.Generated ||
            best.Generated == notch.Generated && error >= bestError)) continue;
        best = notch; bestError = error;
      }
      if (best == null) return false;
      reused.Add(best.Id);
      return true;
    }

    foreach (var mark in marks)
    {
      void Tag(ObjectAttributes attributes)
      {
        attributes.SetUserString(PocketDataKey, mark.PocketKey);
        attributes.SetUserString(PocketSourceMarkKey, "1");
      }

      if (!EnsureCoverReferencePoint(doc, mark.Location, referenceLayer, sourceGroups, tolerance, PocketSourceMarkKey, mark.PocketKey))
        missedPoints++;

      RhinoObject? owner = null;
      double parameter = 0, bestDistance = tolerance;
      foreach (var candidate in sources)
      {
        var curve = (Curve)candidate.Geometry;
        if (!curve.ClosestPoint(mark.Location, out var t)) continue;
        var distance = curve.PointAt(t).DistanceTo(mark.Location);
        if (distance > bestDistance) continue;
        (owner, parameter, bestDistance) = (candidate, t, distance);
      }
      if (owner?.Geometry is not Curve source) { missed++; continue; }

      var anchor = source.PointAt(parameter);
      var tangent = source.TangentAt(parameter);
      tangent.Z = 0;
      var direction = Vector3d.CrossProduct(Vector3d.ZAxis, tangent);
      if (!direction.Unitize() || !tangent.Unitize()) { missed++; continue; }
      using var hits = Intersection.CurveLine(mark.CutEdge, new Line(anchor, anchor + direction), tolerance, tolerance);
      var contact = hits?.Where(hit => hit.IsPoint).MinBy(hit => anchor.DistanceToSquared(hit.PointA));
      if (ReuseNotch(owner.Id, anchor, contact?.PointA ?? Point3d.Unset, tangent)) { MarkCovered(mark.PocketKey); continue; }
      if (contact == null) { missed++; continue; }

      var cutPoint = contact.PointA;
      double signedOffset = direction * (cutPoint - anchor);
      double offset = Math.Abs(signedOffset) <= tolerance ? 0 : Math.Abs(signedOffset);
      bool left = offset > 0 ? signedOffset > 0 : direction * (centroid - anchor) >= 0;
      if (!left) direction = -direction;

      // Seat both feet on the actual cut edge, which can differ from a constant offset.
      var halfWidth = tangent * (width * 0.5);
      if (!mark.CutEdge.ClosestPoint(cutPoint - halfWidth, out var leftFoot) ||
          !mark.CutEdge.ClosestPoint(cutPoint + halfWidth, out var rightFoot)) { missed++; continue; }
      var start = mark.CutEdge.PointAt(leftFoot);
      var end = mark.CutEdge.PointAt(rightFoot);
      if ((end - start) * tangent <= tolerance) { missed++; continue; }
      var tip = MatchingNotches.ProfileTip(cutPoint, direction, length, offset, SecondaryFoldNotchType);
      using var geometry = new PolylineCurve(new[] { start, tip - halfWidth * 0.5, tip + halfWidth * 0.5, end });
      if (!geometry.IsValid) { missed++; continue; }

      var station = parameter <= source.Domain.Min ? 0 : source.GetLength(new Interval(source.Domain.Min, parameter));
      using var notch = MatchingNotches.Attributes(source, owner.Id, 0, "length", station, length, offset,
        SecondaryFoldNotchType, width, left ? "Left" : "Right", doc.Layers[layer].FullPath, tangent, layer);
      if (!MatchingNotches.BindReference(doc, notch, source, station)) { missed++; continue; }
      MatchingNotches.SetMember(notch, notch.ObjectId, Guid.NewGuid(), "notch");
      Tag(notch);
      foreach (var group in owner.Attributes.GetGroupList() ?? []) notch.AddToGroup(group);

      var id = doc.Objects.AddCurve(geometry, notch);
      if (id == Guid.Empty) missed++;
      else
      {
        existing.Add(new(id, [owner.Id], anchor, cutPoint, start, end, false, true));
        reused.Add(id);
        MarkCovered(mark.PocketKey);
      }
    }
    // Keep reused notches intact. Retire only our obsolete fold marks after all replacements on that pocket succeeded.
    foreach (var pocket in expected.Where(pair => covered.GetValueOrDefault(pair.Key) == pair.Value.Length))
      foreach (var obj in doc.Objects.FindByUserString(PocketDataKey, pocket.Key, true) ?? [])
        if (obj.Attributes.GetUserString(PocketSourceMarkKey) != null && obj.Attributes.GetUserString(sessionKey) == session &&
            (obj.Geometry is Rhino.Geometry.Point point
              ? sourceGroups.All(group => obj.Attributes.IsInGroup(group)) &&
                sources.Any(source => ((Curve)source.Geometry).ClosestPoint(point.Location, out _, tolerance)) &&
                pocket.Value.All(mark => mark.Location.DistanceTo(point.Location) > tolerance)
              : ownedNotches.Contains(obj.Id) && !reused.Contains(obj.Id)))
          doc.Objects.Delete(obj.Id, true);
    if (missed > 0)
      RhinoApp.WriteLine($"vBiminiParts: could not place {CountText.Format(missed, "C notch")} on the source cut edge.");
    if (missedPoints > 0)
      RhinoApp.WriteLine($"vBiminiParts: could not add {CountText.Format(missedPoints, "Reference fold point")} to the cover.");
  }

  private static void BuildExtraRect(
    RhinoDoc doc, List<(Curve Curve, Point3d Center)> mainPicks,
    Parts seam, Point3d centroid, int cut1Idx, ExtraRectConfig cfg, double tol,
    IReadOnlyCollection<int> sourceGroupIndices)
  {
    foreach (var (mc, _) in mainPicks)
    {
      var adjSeam = ClosestOf(mc, seam.Top, seam.Bottom, seam.Left, seam.Right);
      if (adjSeam == null) { L("  extraRect: no adjSeam"); continue; }

      var seamLen = adjSeam.GetLength();
      var rectLen = seamLen + cfg.LengthExtra;
      var seamMid = adjSeam.PointAtNormalizedLength(0.5);

      var tang = adjSeam.TangentAt(adjSeam.Domain.Mid);
      tang.Unitize();

      var toOut = seamMid - centroid;
      var dot   = Vector3d.Multiply(toOut, tang);
      toOut -= dot * tang;
      toOut.Unitize();

      var offset = _pktSeamClearance + _mainPktDepth + 1.0;
      var origin = seamMid + toOut * offset;
      var plane  = new Plane(origin, tang, toOut);
      var rect   = new Rectangle3d(plane,
                     new Interval(-rectLen / 2.0, rectLen / 2.0),
                     new Interval(0.0, cfg.Height));

      doc.Objects.AddCurve(rect.ToNurbsCurve(), MakeAttr(cut1Idx, sourceGroupIndices));
      L($"  extraRect: seamLen={seamLen:F3}  rectLen={rectLen:F3}  h={cfg.Height}  offset={offset:F3}");
    }
  }

  /// <summary>
  /// Joins seamSeg → wallR → zipSeg → wallLrev into a closed sharp-cornered outline.
  /// </summary>
  private static Curve? BuildSecondaryOutline(
    Curve seamSeg, Curve wallR, Curve zipSeg, Curve wallLrev, double tol)
  {
    var joinTol = Math.Max(tol * 200, 0.1);
    var joined = Curve.JoinCurves(new[] { seamSeg, wallR, zipSeg, wallLrev }, joinTol);
    if (joined?.Length == 1 && joined[0].IsClosed) return joined[0];
    if (joined != null) foreach (var curve in joined) curve.Dispose();
    return null;
  }

  /// <summary>
  /// Builds a closed pocket outline. The zipper extends full-width to the seam side curves.
  /// At each zip-seam corner a perpendicular line connects to the offset side wall.
  /// Offset sides run from perpendicular foot up to the mirrored end flares (8-segment outline).
  /// Falls back to a 4-sided rect when mirrored ends are unavailable.
  /// </summary>
  private static Curve? BuildPocketOutline(Curve adjSeam,
                                            Curve? mirLeft,  Curve? mirRight,
                                            Curve  offLeft,  Curve  offRight,
                                            Curve  zipper,
                                            Curve? seamLeft, Curve? seamRight,
                                            double extLen,   double tol,
                                            out Curve[] outputSegments,out (Curve? Inner,Curve? Outer) stripEdges)
  {
    outputSegments = Array.Empty<Curve>();
    stripEdges=default;
    var offLExt = offLeft.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? offLeft.DuplicateCurve();
    var offRExt = offRight.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? offRight.DuplicateCurve();
    var zipExt  = zipper.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line)  ?? zipper.DuplicateCurve();

    // Bottom corners: zip extends to seam sides; perpendiculars connect zip-seam corners to offset side walls
    Curve?     zipSeg;
    LineCurve? perpL = null, perpR = null;
    double     tBotL_off, tBotR_off;  // parameters on offLExt/offRExt for perpendicular feet

    if (seamLeft != null && seamRight != null)
    {
      var seamLExt = seamLeft.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? seamLeft.DuplicateCurve();
      var seamRExt = seamRight.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? seamRight.DuplicateCurve();
      if (!FindIntersectionParam(seamLExt, zipExt, tol, out _, out var tSL_zip)) { L("  BuildPocketOutline: no seamLeft∩zipper"); return null; }
      if (!FindIntersectionParam(seamRExt, zipExt, tol, out _, out var tSR_zip)) { L("  BuildPocketOutline: no seamRight∩zipper"); return null; }

      zipSeg = zipExt.Trim(Math.Min(tSL_zip, tSR_zip), Math.Max(tSL_zip, tSR_zip));
      if (zipSeg == null) { L("  BuildPocketOutline: zipSeg trim null"); return null; }

      var ptBotL = zipExt.PointAt(tSL_zip);  // zip ∩ seamLeft
      var ptBotR = zipExt.PointAt(tSR_zip);  // zip ∩ seamRight
      if (!offLExt.ClosestPoint(ptBotL, out tBotL_off)) { L("  BuildPocketOutline: perpL closest-point failed"); return null; }
      if (!offRExt.ClosestPoint(ptBotR, out tBotR_off)) { L("  BuildPocketOutline: perpR closest-point failed"); return null; }

      perpL = new LineCurve(ptBotL, offLExt.PointAt(tBotL_off));
      perpR = new LineCurve(ptBotR, offRExt.PointAt(tBotR_off));
      L($"  BuildPocketOutline: seam corners  ptBotL={ptBotL}  ptBotR={ptBotR}");
    }
    else
    {
      // Fallback: bottom corners = offset sides ∩ zipper
      if (!FindIntersectionParam(offLExt, zipExt, tol, out tBotL_off, out var tOL_zip)) { L("  BuildPocketOutline: no offLeft∩zipper"); return null; }
      if (!FindIntersectionParam(offRExt, zipExt, tol, out tBotR_off, out var tOR_zip)) { L("  BuildPocketOutline: no offRight∩zipper"); return null; }
      zipSeg = zipExt.Trim(Math.Min(tOL_zip, tOR_zip), Math.Max(tOL_zip, tOR_zip));
      if (zipSeg == null) { L("  BuildPocketOutline: zipSeg trim null"); return null; }
    }

    Curve[] segments;
    if (mirLeft != null && mirRight != null)
    {
      var adjExt = adjSeam.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? adjSeam.DuplicateCurve();
      var mirLeftExt  = mirLeft.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line)  ?? mirLeft.DuplicateCurve();
      var mirRightExt = mirRight.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? mirRight.DuplicateCurve();

      // Top corners are true CUT1 intersections: trim the parent CUT1 and mirrored CUT1,
      // do not bridge them with a connector line.
      if (!FindIntersectionParam(adjExt, mirLeftExt,  tol, out var tAdj_L, out var tML_top)) { L("  BuildPocketOutline: no adjSeam∩mirLeft"); return null; }
      if (!FindIntersectionParam(adjExt, mirRightExt, tol, out var tAdj_R, out var tMR_top)) { L("  BuildPocketOutline: no adjSeam∩mirRight"); return null; }
      if (!FindIntersectionParam(mirLeftExt,  offLExt, tol, out var tML_offMir, out var tML_off)) { L("  BuildPocketOutline: no mirLeft∩offLeft"); return null; }
      if (!FindIntersectionParam(mirRightExt, offRExt, tol, out var tMR_offMir, out var tMR_off)) { L("  BuildPocketOutline: no mirRight∩offRight"); return null; }

      var topSeg      = TrimBetweenParams(adjExt,      tAdj_L,   tAdj_R);
      var mirLeftSeg  = TrimBetweenParams(mirLeftExt,  tML_top,  tML_offMir);
      var mirRightSeg = TrimBetweenParams(mirRightExt, tMR_top,  tMR_offMir);
      if (topSeg == null || mirLeftSeg == null || mirRightSeg == null) { L($"  BuildPocketOutline: top/flare trim null  topSeg={topSeg != null}  mirLeftSeg={mirLeftSeg != null}  mirRightSeg={mirRightSeg != null}"); return null; }

      // Offset sides: flare intersection (top) to perpendicular foot (bottom)
      var offLSeg = offLExt.Trim(Math.Min(tML_off, tBotL_off), Math.Max(tML_off, tBotL_off));
      var offRSeg = offRExt.Trim(Math.Min(tMR_off, tBotR_off), Math.Max(tMR_off, tBotR_off));
      if (offLSeg == null || offRSeg == null) { L($"  BuildPocketOutline: offSide trim null  offLSeg={offLSeg != null}  offRSeg={offRSeg != null}"); return null; }

      // 8-seg: trimmed CUT1 top → mirrored CUT1 right → offRight → perpR → zip → perpL → offLeft → mirrored CUT1 left
      if (perpL != null && perpR != null)
        segments = new Curve[] { topSeg, mirRightSeg, offRSeg, perpR, zipSeg, perpL, offLSeg, mirLeftSeg };
      else
        segments = new Curve[] { topSeg, mirRightSeg, offRSeg, zipSeg, offLSeg, mirLeftSeg };
    }
    else
    {
      L("  BuildPocketOutline: fallback 4-sided (no mirLeft/mirRight)");
      var adjExt = adjSeam.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? adjSeam.DuplicateCurve();
      if (!FindIntersectionParam(adjExt, offLExt, tol, out var tAdj_L, out var tOL_adj)) { L("  BuildPocketOutline: no adjSeam∩offLeft"); return null; }
      if (!FindIntersectionParam(adjExt, offRExt, tol, out var tAdj_R, out var tOR_adj)) { L("  BuildPocketOutline: no adjSeam∩offRight"); return null; }

      var topSeg = adjExt.Trim(Math.Min(tAdj_L, tAdj_R), Math.Max(tAdj_L, tAdj_R));
      if (topSeg == null) { L("  BuildPocketOutline: topSeg trim null"); return null; }

      var offLSeg4 = offLExt.Trim(Math.Min(tOL_adj, tBotL_off), Math.Max(tOL_adj, tBotL_off));
      var offRSeg4 = offRExt.Trim(Math.Min(tOR_adj, tBotR_off), Math.Max(tOR_adj, tBotR_off));
      if (offLSeg4 == null || offRSeg4 == null) { L($"  BuildPocketOutline: 4-sided offSide trim null  offLSeg4={offLSeg4 != null}  offRSeg4={offRSeg4 != null}"); return null; }

      if (perpL != null && perpR != null)
        segments = new Curve[] { topSeg, offRSeg4, perpR, zipSeg, perpL, offLSeg4 };
      else
        segments = new Curve[] { topSeg, offRSeg4, zipSeg, offLSeg4 };
    }

    outputSegments = segments.Select(c => c.DuplicateCurve()).ToArray();
    stripEdges=(zipSeg,segments[0]);

    for (int i = 0; i < segments.Length; i++)
    {
      var s = segments[i];
      var sn = segments[(i + 1) % segments.Length];
      double gap = Math.Min(
        Math.Min(s.PointAtStart.DistanceTo(sn.PointAtStart), s.PointAtStart.DistanceTo(sn.PointAtEnd)),
        Math.Min(s.PointAtEnd.DistanceTo(sn.PointAtStart),   s.PointAtEnd.DistanceTo(sn.PointAtEnd)));
      L($"  seg[{i}]→seg[{(i+1)%segments.Length}]  gap={gap:F4}  s0={s.PointAtStart}  s1={s.PointAtEnd}  n0={sn.PointAtStart}  n1={sn.PointAtEnd}");
    }
    var joinTol = Math.Max(tol * 200, 0.1);
    var joined  = Curve.JoinCurves(segments, joinTol);
    L($"  BuildPocketOutline: joinTol={joinTol:F4}  segs={segments.Length}  joined={joined?.Length}  closed={(joined?.Length == 1 ? joined[0].IsClosed.ToString() : "n/a")}");
    return joined?.Length == 1 && joined[0].IsClosed ? joined[0] : null;
  }

  /// <summary>Returns the parameter on each curve at their first intersection, or false if none.</summary>
  private static bool FindIntersectionParam(Curve a, Curve b, double tol,
                                             out double tA, out double tB)
  {
    tA = tB = double.NaN;
    var events = Intersection.CurveCurve(a, b, tol, tol);
    if (events == null || events.Count == 0) return false;
    tA = events[0].ParameterA;
    tB = events[0].ParameterB;
    return true;
  }

  private static Curve? TrimFlareToSide(Curve? flare, Curve? side, double extLen, double tol)
  {
    if (flare == null)
      return null;
    if (side == null)
      return flare.DuplicateCurve();

    var sideExt = side.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? side.DuplicateCurve();
    if (!FindIntersectionParam(flare, sideExt, tol, out var tFlare, out _))
      return flare.DuplicateCurve();

    var trimmed = flare.Trim(flare.Domain.T0, tFlare)
                  ?? flare.Trim(tFlare, flare.Domain.T1);
    return trimmed ?? flare.DuplicateCurve();
  }

  private static Curve? TrimBetweenParams(Curve crv, double a, double b)
  {
    var lo = Math.Min(a, b);
    var hi = Math.Max(a, b);
    if (hi - lo <= 1e-9)
      return null;
    return crv.Trim(lo, hi);
  }

  private static List<Curve> BuildSideStripBoundaries(
    Curve adjFin,
    Curve? leftSide, Curve? leftOffset, Curve? leftSeam,
    Curve? rightSide, Curve? rightOffset, Curve? rightSeam,
    Curve zipper, double extLen, double tol)
  {
    var result = new List<Curve>();
    AddSideStripBoundary(result, adjFin, leftSide, leftOffset, leftSeam, zipper, extLen, tol);
    AddSideStripBoundary(result, adjFin, rightSide, rightOffset, rightSeam, zipper, extLen, tol);
    return result;
  }

  private static void AddSideStripBoundary(
    List<Curve> result,
    Curve adjFin, Curve? side, Curve? offset, Curve? seamSide,
    Curve zipper, double extLen, double tol)
  {
    if (side == null || offset == null || seamSide == null)
      return;

    var sideStart = FindSharedEndpoint(adjFin, side);
    if (!sideStart.IsValid)
      return;

    var zipExt = zipper.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? zipper.DuplicateCurve();
    var seamExt = seamSide.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? seamSide.DuplicateCurve();
    if (!FindIntersectionParam(seamExt, zipExt, tol, out _, out var tZip))
      return;

    var zipSidePt = zipExt.PointAt(tZip);
    if (!side.ClosestPoint(zipSidePt, out var tSideEnd))
      return;
    var sideEnd = side.PointAt(tSideEnd);

    var boundary = BuildSideStripBoundary(side, offset, sideStart, sideEnd, tol);
    if (boundary != null)
      result.Add(boundary);
  }

  private static Curve? BuildSideStripBoundary(Curve side, Curve offset, Point3d sideStart, Point3d sideEnd, double tol)
  {
    if (!side.ClosestPoint(sideStart, out var tSideA) || !side.ClosestPoint(sideEnd, out var tSideB))
      return null;

    var sideSeg = TrimBetweenParams(side, tSideA, tSideB);
    if (sideSeg == null)
      return null;
    if (sideSeg.PointAtStart.DistanceTo(sideStart) > sideSeg.PointAtEnd.DistanceTo(sideStart))
      sideSeg.Reverse();

    var pSideA = sideSeg.PointAtStart;
    var pSideB = sideSeg.PointAtEnd;
    if (!offset.ClosestPoint(pSideA, out var tOffA) || !offset.ClosestPoint(pSideB, out var tOffB))
      return null;

    var offSeg = TrimBetweenParams(offset, tOffA, tOffB);
    if (offSeg == null)
      return null;

    var pOffA = offset.PointAt(tOffA);
    var pOffB = offset.PointAt(tOffB);
    if (offSeg.PointAtStart.DistanceTo(pOffB) > offSeg.PointAtEnd.DistanceTo(pOffB))
      offSeg.Reverse();

    var joinTol = Math.Max(tol * 200.0, 0.1);
    var joined = Curve.JoinCurves(new Curve[]
    {
      sideSeg,
      new LineCurve(pSideB, pOffB),
      offSeg,
      new LineCurve(pOffA, pSideA)
    }, joinTol);

    if (joined == null || joined.Length != 1 || !joined[0].IsClosed)
    {
      L($"  BuildSideStripBoundary: failed  joined={joined?.Length}  closed={(joined?.Length == 1 ? joined[0].IsClosed.ToString() : "n/a")}");
      return null;
    }

    return joined[0];
  }

  /// <summary>
  /// Mirrors a section of <paramref name="adjSeam"/> (length ≤ <paramref name="depth"/>)
  /// at the end nearest <paramref name="cornerPt"/> across <paramref name="finSide"/> at
  /// <paramref name="cornerPt"/>. Returns the mirrored curve with Start ≈ cornerPt,
  /// extended at the far end by <paramref name="extLen"/> so it overshoots the offset side.
  /// </summary>
  private static Curve? BuildMirroredEnd(Curve adjSeam, Curve finSide, Point3d cornerPt,
                                          double depth, double extLen)
  {
    var totalLen  = adjSeam.GetLength();
    var isAtStart = adjSeam.PointAtStart.DistanceTo(cornerPt)
                    <= adjSeam.PointAtEnd.DistanceTo(cornerPt);
    Curve? section;
    if (isAtStart)
    {
      if (!adjSeam.LengthParameter(Math.Min(depth, totalLen * 0.5), out var tEnd)) return null;
      section = adjSeam.Trim(adjSeam.Domain.T0, tEnd);
    }
    else
    {
      if (!adjSeam.LengthParameter(Math.Max(totalLen - depth, totalLen * 0.5), out var tStart)) return null;
      section = adjSeam.Trim(tStart, adjSeam.Domain.T1);
    }
    if (section == null) return null;

    var sideDir      = finSide.PointAtEnd - finSide.PointAtStart;
    sideDir.Unitize();
    var mirrorNormal = new Vector3d(-sideDir.Y, sideDir.X, 0);
    var mirrorOrigin = cornerPt;
    if (finSide.ClosestPoint(cornerPt, out var tAxis))
      mirrorOrigin = finSide.PointAt(tAxis);
    var mirrorPlane = new Plane(mirrorOrigin, mirrorNormal);
    L($"  BuildMirroredEnd: sourceStart={adjSeam.PointAtStart} sourceEnd={adjSeam.PointAtEnd} axisStart={finSide.PointAtStart} axisEnd={finSide.PointAtEnd} origin={mirrorOrigin} normal={mirrorNormal}");

    var mirrored     = section.DuplicateCurve();
    mirrored.Transform(Transform.Mirror(mirrorPlane));

    // Orient the mirrored curve so its start is closest to the mirrored source endpoint.
    var sourceEnd = isAtStart ? adjSeam.PointAtStart : adjSeam.PointAtEnd;
    var mirroredSourceEnd = sourceEnd;
    mirroredSourceEnd.Transform(Transform.Mirror(mirrorPlane));
    if (mirrored.PointAtEnd.DistanceTo(mirroredSourceEnd) < mirrored.PointAtStart.DistanceTo(mirroredSourceEnd))
      mirrored.Reverse();

    // Extend the far end so it overshoots the offset side
    var extended = mirrored.Extend(CurveEnd.End, extLen, CurveExtensionStyle.Line);
    return extended ?? mirrored;
  }

  /// <summary>Returns the shared endpoint of two curves (within 0.5"), or <see cref="Point3d.Unset"/>.</summary>
  private static Point3d FindSharedEndpoint(Curve a, Curve b)
  {
    foreach (var pa in new[] { a.PointAtStart, a.PointAtEnd })
      foreach (var pb in new[] { b.PointAtStart, b.PointAtEnd })
        if (pa.DistanceTo(pb) < 0.5)
          return pa;
    return Point3d.Unset;
  }

  private static void DrawPerpLine(RhinoDoc doc, Point3d from, Curve? side, int layerIdx, double tol)
  {
    if (side == null) return;
    side.ClosestPoint(from, out var t);
    var foot = side.PointAt(t);
    if (from.DistanceTo(foot) < tol) return;
    doc.Objects.AddCurve(new Line(from, foot).ToNurbsCurve(), MakeAttr(layerIdx));
  }

  // ── Geometry utilities ──────────────────────────────────────────────────────

  private static int EnsureLayer(RhinoDoc doc, string name, Color color)
  {
    var idx = doc.Layers.FindByFullPath(name, RhinoMath.UnsetIntIndex);
    if (idx >= 0) return idx;
    return doc.Layers.Add(new Layer { Name = name, Color = color });
  }

  private static ObjectAttributes MakeAttr(
    int layerIdx,
    IEnumerable<int>? groupIndices = null)
  {
    var attributes = new ObjectAttributes { LayerIndex = layerIdx };
    if (groupIndices != null)
      foreach (var groupIndex in groupIndices)
        attributes.AddToGroup(groupIndex);
    return attributes;
  }

  private static bool EnsureCoverReferencePoint(RhinoDoc doc, Point3d point, int layer,
    IReadOnlyCollection<int> sourceGroups, double tolerance, string role, string? pocketKey = null)
  {
    foreach (var obj in doc.Objects.GetObjectList(ObjectType.Point))
    {
      if (obj.IsHidden || obj.Attributes.LayerIndex != layer || obj.Geometry is not Rhino.Geometry.Point existing ||
          existing.Location.DistanceTo(point) > tolerance) continue;
      var groups = obj.Attributes.GetGroupList() ?? [];
      if (sourceGroups.Count == 0 ? groups.Length > 0 : !sourceGroups.All(groups.Contains)) continue;
      if (obj.Attributes.GetUserString(role) != null && obj.Attributes.GetUserString(PocketDataKey) == pocketKey) return true;
      if (obj.Attributes.GetUserString(PocketDataKey) == null && obj.Attributes.GetUserString(PocketCenterReferenceKey) == null &&
          obj.Attributes.GetUserString(PocketSourceMarkKey) == null && !MatchingNotches.HasMetadata(obj.Attributes)) return true;
    }
    using var attributes = MakeAttr(layer, sourceGroups);
    attributes.SetUserString(role, "1");
    if (pocketKey != null) attributes.SetUserString(PocketDataKey, pocketKey);
    return doc.Objects.AddPoint(point, attributes) != Guid.Empty;
  }

  /// <summary>Offsets <paramref name="crv"/> by <paramref name="dist"/> toward <paramref name="target"/>.</summary>
  private static Curve? OffsetToward(Curve crv, Point3d target, double dist, double tol)
  {
    var a = TryOffset(crv,  dist, tol);
    var b = TryOffset(crv, -dist, tol);
    return PickByDistance(a, b, target, closer: true);
  }

  /// <summary>Offsets <paramref name="crv"/> by <paramref name="dist"/> away from <paramref name="target"/>.</summary>
  private static Curve? OffsetAway(Curve crv, Point3d target, double dist, double tol)
  {
    var a = TryOffset(crv,  dist, tol);
    var b = TryOffset(crv, -dist, tol);
    return PickByDistance(a, b, target, closer: false);
  }

  private static Curve? TryOffset(Curve crv, double dist, double tol)
  {
    var pieces = crv.Offset(Plane.WorldXY, dist, tol, CurveOffsetCornerStyle.Sharp);
    if (pieces == null || pieces.Length == 0) return null;
    if (pieces.Length == 1) return pieces[0];
    var joined = Curve.JoinCurves(pieces, tol);
    return joined?.Length > 0 ? joined[0] : null;
  }

  private static Curve? PickByDistance(Curve? a, Curve? b, Point3d target, bool closer)
  {
    if (a == null) return b;
    if (b == null) return a;
    // Use minimum distance from target to each curve (ClosestPoint), not area centroid.
    // For a closed curve that encloses the target, the inner offset has a smaller
    // minimum distance and the outer offset has a larger one.
    a.ClosestPoint(target, out var ta);
    b.ClosestPoint(target, out var tb);
    var da = a.PointAt(ta).DistanceTo(target);
    var db = b.PointAt(tb).DistanceTo(target);
    return closer ? (da <= db ? a : b) : (da >= db ? a : b);
  }

  private static Point3d CurveCentroid(Curve c) =>
    AreaMassProperties.Compute(c)?.Centroid ?? c.PointAtNormalizedLength(0.5);

  /// <summary>
  /// Returns the first doc curve (not in <paramref name="excludeIds"/>) whose points
  /// are all within <paramref name="threshold"/> of <paramref name="target"/>.
  /// Used to detect a pre-existing Finished curve inside the selected boundary.
  /// </summary>
  /// Finds all doc curves on <paramref name="layerIdx"/> whose midpoint lies within
  /// <paramref name="threshold"/> of <paramref name="target"/>. Works for open segments too.
  private static List<RhinoObject> FindNearCurves(RhinoDoc doc, Curve target,
    HashSet<Guid> excludeIds, double threshold, double joinTolerance, int layerIdx)
  {
    var result = new List<RhinoObject>();
    var remaining = new List<RhinoObject>();
    foreach (var ro in doc.Objects.GetObjectList(ObjectType.Curve))
    {
      if (ro == null || excludeIds.Contains(ro.Id)) continue;
      if (ro.Attributes.LayerIndex != layerIdx || MatchingNotches.HasMetadata(ro.Attributes) ||
          ro.Attributes.GetUserString(PocketDataKey) != null || ro.Geometry is not Curve c) continue;
      var cMid = c.PointAtNormalizedLength(0.5);
      if (target.ClosestPoint(cMid, out var t) && cMid.DistanceTo(target.PointAt(t)) < threshold)
        result.Add(ro);
      else if (!c.IsClosed)
        remaining.Add(ro);
    }

    // A chamfer's midpoint need not be near a uniform offset, but its endpoints still join the outline.
    for (int i = 0; i < result.Count && remaining.Count > 0; i++)
    {
      var joinedEdge = (Curve)result[i].Geometry;
      if (joinedEdge.IsClosed) continue;
      for (int j = remaining.Count - 1; j >= 0; j--)
      {
        var edge = (Curve)remaining[j].Geometry;
        if (!EdgesTouch(joinedEdge, edge, joinTolerance)) continue;
        result.Add(remaining[j]);
        remaining.RemoveAt(j);
      }
    }
    return result;
  }

  private static bool EdgesTouch(Curve first, Curve second, double tolerance) =>
    first.PointAtStart.DistanceTo(second.PointAtStart) <= tolerance ||
    first.PointAtStart.DistanceTo(second.PointAtEnd) <= tolerance ||
    first.PointAtEnd.DistanceTo(second.PointAtStart) <= tolerance ||
    first.PointAtEnd.DistanceTo(second.PointAtEnd) <= tolerance;

  private static Curve? JoinExactCover(IEnumerable<Curve> curves, double tolerance)
  {
    var pieces = curves.ToArray();
    if (pieces.Length == 0 || pieces.Any(curve => !curve.IsValid)) return null;
    if (pieces.Length == 1) return pieces[0].IsClosed ? pieces[0].DuplicateCurve() : null;
    var joined = Curve.JoinCurves(pieces, tolerance) ?? [];
    if (joined.Length == 1 && joined[0].IsClosed && joined[0].IsValid) return joined[0];
    foreach (var curve in joined) curve.Dispose();
    return null;
  }

  private static bool IsCoverOffset(Curve cover, Curve candidate, Plane plane, double allowance, double tol, bool inward)
  {
    if (allowance <= tol) return true;
    var relationship = Curve.PlanarClosedCurveRelationship(cover, candidate, plane, tol);
    return relationship == (inward ? RegionContainment.BInsideA : RegionContainment.AInsideB);
  }

  private static Curve? OffsetClosedCover(Curve cover, Plane plane, double allowance, double tol, bool inward)
  {
    if (allowance <= tol) return cover.DuplicateCurve();
    foreach (double distance in new[] { allowance, -allowance })
    {
      var pieces = cover.Offset(plane, distance, tol, CurveOffsetCornerStyle.Sharp) ?? [];
      try
      {
        var closed = SelectClosedCover(pieces, tol, candidate => IsCoverOffset(cover, candidate, plane, allowance, tol, inward));
        if (closed != null) return closed;
      }
      finally { foreach (var piece in pieces) piece.Dispose(); }
    }
    return null;
  }

  private static Curve? SelectClosedCover(IEnumerable<Curve> candidates, double tol, Func<Curve, bool> accept)
  {
    var pieces = candidates.Where(curve => curve.IsValid).ToArray();
    Curve? BestClosed(IEnumerable<Curve> curves) =>
      curves.Where(curve => curve.IsClosed && curve.IsValid && accept(curve)).MaxBy(curve => curve.GetLength());

    if (BestClosed(pieces) is {} direct) return direct.DuplicateCurve();
    var open = pieces.Where(curve => !curve.IsClosed).ToArray();
    if (open.Length < 2) return null;
    var joined = Curve.JoinCurves(open, tol) ?? [];
    try
    {
      var closed = BestClosed(joined);
      if (closed != null)
        return closed.DuplicateCurve();
      return null;
    }
    finally { foreach (var curve in joined) curve.Dispose(); }
  }
  private static RhinoObject? FindNearCurve(RhinoDoc doc, Curve target, HashSet<Guid> excludeIds, double threshold)
  {
    const int samples = 20; // Curve samples used to classify pocket sides; two or greater.
    var pts = Enumerable.Range(0, samples)
                        .Select(i => target.PointAtNormalizedLength(i / (double)(samples - 1)))
                        .ToArray();

    foreach (var ro in doc.Objects.GetObjectList(ObjectType.Curve))
    {
      if (ro == null || excludeIds.Contains(ro.Id)) continue;
      var c = ro.Geometry as Curve;
      if (c == null || !c.IsClosed) continue;
      if (pts.All(pt =>
      {
        c.ClosestPoint(pt, out var t);
        return pt.DistanceTo(c.PointAt(t)) < threshold;
      }))
        return ro;
    }
    return null;
  }

  /// <summary>
  /// Splits a closed boundary at its four strongest G1 joins, supplementing the configured
  /// corner threshold when shallow side joins would otherwise remain attached.
  /// </summary>
  private static List<Curve> BreakAtCorners(Curve crv, double angleDeg, IReadOnlyList<Point3d>? cornerGuides = null)
  {
    var dom = crv.Domain;
    var eps = Math.Max((dom.T1 - dom.T0) * 1e-6, RhinoMath.ZeroTolerance * 10.0);
    var corners = new List<(double Parameter, double Angle)>();

    var seek = dom.T0 + eps;
    while (crv.GetNextDiscontinuity(Continuity.G1_continuous, seek, dom.T1, out var t))
    {
      if (TryGetCornerAngle(crv, t, dom, eps, out var angle))
        corners.Add((t, angle));
      seek = t + eps;
      if (seek >= dom.T1) break;
    }

    // Closed-curve seam is never reported by GetNextDiscontinuity — test explicitly
    if (crv.IsClosed && TryGetCornerAngle(crv, dom.T0, dom, eps, out var seamAngle))
      corners.Add((dom.T0, seamAngle));

    if (corners.Count == 0)
      return new List<Curve> { crv.DuplicateCurve() };

    var selected = corners
      .Where(c => c.Angle >= angleDeg)
      .ToList();

    // Bimini boundaries have four logical edges. Shallow side joins can fall below
    // the configured corner angle, so use the four strongest actual G1 joins.
    if (corners.Count > 4 && cornerGuides?.Count == 4)
    {
      // Use one actual cut joint per finished corner, leaving the other chamfer joints in the segments.
      var available = new List<(double Parameter, double Angle)>(corners);
      selected.Clear();
      foreach (var guide in cornerGuides)
      {
        var nearest = available.MinBy(corner => crv.PointAt(corner.Parameter).DistanceToSquared(guide));
        selected.Add(nearest);
        available.Remove(nearest);
      }
    }
    else if (corners.Count >= 4 && selected.Count != 4)
    {
      selected = corners
        .OrderByDescending(c => c.Angle)
        .Take(4)
        .ToList();
      L($"BreakAtCorners: selected four strongest joins; threshold={angleDeg:F1} angles={string.Join(",", selected.Select(c => c.Angle.ToString("F2")))}");
    }

    var cps = selected
      .Select(c => c.Parameter)
      .Distinct()
      .OrderBy(v => v)
      .ToList();
    if (cps.Count == 0)
      return new List<Curve> { crv.DuplicateCurve() };

    var split = crv.Split(cps.ToArray());
    return split != null && split.Length > 0
           ? new List<Curve>(split)
           : new List<Curve> { crv.DuplicateCurve() };
  }

  private static bool TryGetCornerAngle(
    Curve crv,
    double t,
    Interval dom,
    double eps,
    out double angleDeg)
  {
    angleDeg = 0.0;
    Vector3d tA, tB;
    if (crv.IsClosed && Math.Abs(t - dom.T0) < eps * 10)
    {
      tA = crv.TangentAt(dom.T1 - eps);
      tB = crv.TangentAt(dom.T0 + eps);
    }
    else
    {
      tA = crv.TangentAt(Math.Max(dom.T0, t - eps));
      tB = crv.TangentAt(Math.Min(dom.T1, t + eps));
    }
    if (!tA.Unitize() || !tB.Unitize()) return false;
    var dot = Math.Max(-1.0, Math.Min(1.0, tA * tB));
    angleDeg = RhinoMath.ToDegrees(Math.Acos(dot));
    return angleDeg > RhinoMath.SqrtEpsilon;
  }

  // ── Segment classification ──────────────────────────────────────────────────

  private sealed class Parts
  {
    public Curve? Top, Bottom, Left, Right;
  }

  /// <summary>
  /// Classifies up to four segments as Top / Bottom / Left / Right by midpoint position.
  /// This keeps shallow side segments separate even when they are wider than they are tall.
  /// </summary>
  private static Parts Classify(List<Curve> segs, Point3d centroid)
  {
    var p = new Parts();
    if (segs.Count == 0) return p;

    var items = segs.Select(s =>
    {
      return (Curve: s, Mid: s.PointAtNormalizedLength(0.5));
    }).ToList();

    if (segs.Count == 4)
    {
      var byX = items.OrderBy(item => item.Mid.X).ToList();
      p.Left = byX[0].Curve;
      p.Right = byX[^1].Curve;

      var horizontal = items
        .Where(item => !ReferenceEquals(item.Curve, p.Left) &&
                       !ReferenceEquals(item.Curve, p.Right))
        .OrderBy(item => item.Mid.Y)
        .ToList();
      p.Bottom = horizontal[0].Curve;
      p.Top = horizontal[^1].Curve;
    }
    else
    {
      // Generic fallback for unexpected segment counts
      var byY = items.OrderByDescending(i => i.Mid.Y).ToList();
      p.Top    = byY[0].Curve;
      p.Bottom = byY[^1].Curve;
      var mid  = byY.Skip(1).Take(byY.Count - 2).OrderBy(i => i.Mid.X).ToList();
      p.Left   = mid.Count > 0 ? mid[0].Curve   : null;
      p.Right  = mid.Count > 1 ? mid[^1].Curve  : null;
    }

    return p;
  }

  /// <summary>Returns the candidate whose midpoint is closest to <paramref name="reference"/>'s midpoint.</summary>
  /// Returns the ID of an existing doc curve on <paramref name="layerIdx"/> whose midpoint
  /// is within <c>tol * 50</c> of <paramref name="target"/>'s midpoint (i.e. the same segment
  /// already exists from a previous run).  Adds a new curve and returns its ID if not found.
  private static Guid FindOrAddCurve(RhinoDoc doc, Curve target, int layerIdx,
                                     ObjectAttributes attr, HashSet<Guid> excludeIds, double tol)
  {
    var mid       = target.PointAtNormalizedLength(0.5);
    var threshold = tol * 50.0;  // generous but well inside SeamAllowance (0.5")
    foreach (var ro in doc.Objects.GetObjectList(ObjectType.Curve))
    {
      if (ro == null || excludeIds.Contains(ro.Id)) continue;
      if (ro.Attributes.LayerIndex != layerIdx) continue;
      var c = ro.Geometry as Curve;
      if (c == null) continue;
      if (c.IsClosed != target.IsClosed) continue;  // open segment must not match closed curve
      c.ClosestPoint(mid, out var t);
      if (mid.DistanceTo(c.PointAt(t)) < threshold)
        return ro.Id;  // reuse existing segment
    }
    return doc.Objects.AddCurve(target, attr);
  }

  private static Curve[] ExplodeForOutput(Curve curve)
  {
    var segments = curve.DuplicateSegments();
    return segments != null && segments.Length > 0
      ? segments
      : new[] { curve.DuplicateCurve() };
  }

  private static void AddCurveSegments(RhinoDoc doc,
                                       IEnumerable<Curve> segments,
                                       ObjectAttributes attr,
                                       List<Guid> addedIds,
                                       Transform xf)
  {
    foreach (var segment in segments)
    {
      var copy = segment.DuplicateCurve();
      copy.Transform(xf);

      var id = doc.Objects.AddCurve(copy, attr);
      if (id != Guid.Empty) addedIds.Add(id);
    }
  }

  private static Curve? ClosestOf(Curve reference, params Curve?[] candidates)
  {
    var mid = reference.PointAtNormalizedLength(0.5);
    return candidates
           .Where(c => c != null)
           .Select(c => c!)
           .OrderBy(c => { c.ClosestPoint(mid, out var t); return mid.DistanceTo(c.PointAt(t)); })
           .FirstOrDefault();
  }

  // ── Interior object collection ──────────────────────────────────────────────

  private static double PocketClearanceMove(Curve outline, Curve seam, Vector3d direction, double clearance,
    bool keepMidpointWithoutSamples, string pocket)
  {
    // Sample the inner side of the outline; projecting on the move axis is not exact for curved seams.
    var inner = new List<Point3d>(PocketClearanceSamples);
    for (int i = 0; i < PocketClearanceSamples; i++)
    {
      var point = outline.PointAtNormalizedLength((double)i / PocketClearanceSamples);
      seam.ClosestPoint(point, out var t);
      if (Vector3d.Multiply(point - seam.PointAt(t), direction) < 0) inner.Add(point);
    }

    bool native = TryNativePocketClearance(seam, inner, direction, clearance, out var result, out var checks);
    if (!native)
      result = SearchPocketClearance(seam, inner, direction, clearance, keepMidpointWithoutSamples, out checks);
    L($"  {pocket}: distToMove={result:F3}  outDir={direction}  innerCount={inner.Count} " +
      $"clearanceChecks={checks} maxClearanceChecks={inner.Count * PocketClearanceSteps} backend={(native ? "native" : "RhinoCommon")}");
    return result;
  }

  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate int PocketClearanceFunction(nint seam, in Point3d samples, int count, in Vector3d direction,
    double clearance, int steps, double travel, out double result, out int checks);

  private static readonly Lazy<PocketClearanceFunction?> NativePocketClearance = new(BindPocketClearance);

  private static PocketClearanceFunction? BindPocketClearance()
  {
    Span<Point3d> point = stackalloc Point3d[1] { new(1, 2, 3) };
    Span<Vector3d> vector = stackalloc Vector3d[1] { new(1, 2, 3) };
    var xyz = new double[] { 1, 2, 3 };
    return MemoryMarshal.Cast<Point3d, double>(point).SequenceEqual(xyz) &&
      MemoryMarshal.Cast<Vector3d, double>(vector).SequenceEqual(xyz)
      ? EmbeddedRhinoNative.TryBind<PocketClearanceFunction>(PocketClearanceExport) : null;
  }

  private static bool TryNativePocketClearance(Curve seam, List<Point3d> points, Vector3d direction,
    double clearance, out double result, out int checks)
  {
    result = 0;
    checks = 0;
    if (points.Count == 0 || !double.IsFinite(clearance) || clearance < 0 || NativePocketClearance.Value is not {} measure)
      return false;
    var geometry = Rhino.Runtime.Interop.NativeGeometryConstPointer(seam);
    if (geometry == 0) return false;
    var pointsSpan = CollectionsMarshal.AsSpan(points);
    int status = measure(geometry, in pointsSpan[0], pointsSpan.Length, in direction, clearance, PocketClearanceSteps,
      PocketClearanceTravel, out result, out checks);
    GC.KeepAlive(seam);
    return status != 0;
  }

  private static double SearchPocketClearance(Curve seam, List<Point3d> inner, Vector3d direction, double clearance,
    bool keepMidpointWithoutSamples, out int checks)
  {
    double lo = 0, hi = PocketClearanceTravel;
    checks = 0;
    if (!keepMidpointWithoutSamples || inner.Count != 0)
    {
      for (int i = 0; i < PocketClearanceSteps; i++)
      {
        double move = (lo + hi) * 0.5;
        double nearest = double.MaxValue;
        foreach (var point in inner)
        {
          var moved = point + move * direction;
          seam.ClosestPoint(moved, out var t);
          checks++;
          double distance = moved.DistanceTo(seam.PointAt(t));
          if (distance >= nearest || double.IsNaN(distance)) continue;
          nearest = distance;
          // One violation already decides this interval; only a passing interval needs every point.
          if (nearest < clearance) break;
        }
        if (nearest < clearance) lo = move; else hi = move;
      }
    }
    return (lo + hi) * 0.5;
  }

  private static List<(GeometryBase Geom, ObjectAttributes Attr)> CollectInsideObjects(
    RhinoDoc doc, HashSet<Guid> excludeIds, Curve perimeter, Plane plane, double tol,
    Line? centerAxis = null, double centerTolerance = 0, params Point3d[] sourcePoints)
  {
    var result   = new List<(GeometryBase, ObjectAttributes)>();
    var boundary = new List<Curve> { perimeter };
    var bounds = PocketPlaneBounds(perimeter,plane);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    int nScanned = 0, nExcluded = 0, nOutside = 0;
    int nBoundsSkipped = 0, nIntersections = 0, nShort = 0;

    var settings = new ObjectEnumeratorSettings
    {
      ObjectTypeFilter = ObjectType.AnyObject,
      VisibleFilter    = true,
      DeletedObjects   = false,
      IncludeGrips     = false
    };

    foreach (var obj in doc.Objects.GetObjectList(settings))
    {
      nScanned++;
      if (obj.ObjectType == ObjectType.Grip) continue;
      if (excludeIds.Contains(obj.Id)) { nExcluded++; continue; }
      var attributes = obj.Attributes;
      if (attributes.GetUserString(PocketSourceMarkKey) != null ||
          attributes.GetUserString(PocketCenterReferenceKey) != null)
      { nExcluded++; continue; }
      var geom = obj.Geometry;
      if (geom == null) continue;
      if (geom is Curve candidate && !PocketBoundsMeet(bounds,PocketPlaneBounds(candidate,plane),tol))
      { nBoundsSkipped++; continue; }
      if (!MatchingNotches.HasMetadata(attributes) &&
          IsPocketSourceReference(geom, centerAxis, sourcePoints, centerTolerance, tol) &&
          !(geom is Curve && NestWorkflow.IsGrainMarker(doc, attributes)))
      { nExcluded++; continue; }

      if (geom is Curve crv)
      {
        var splitParams = new SortedSet<double>();
        nIntersections++;
        using var events = Intersection.CurveCurve(crv, perimeter, tol, tol);
        if (events != null)
          foreach (var ev in events)
          {
            if (ev.IsOverlap) { splitParams.Add(ev.OverlapA.T0); splitParams.Add(ev.OverlapA.T1); }
            else               splitParams.Add(ev.ParameterA);
          }

        if (splitParams.Count == 0)
        {
          if (IsInsideOrOn(crv.PointAtNormalizedLength(0.5), boundary, plane, tol))
            result.Add((crv.DuplicateCurve(), CopyAttributes()));
          else
            nOutside++;
        }
        else
        {
          var segments = crv.Split(splitParams);
          if (segments == null) continue;
          ObjectAttributes? copyAttributes = null;
          foreach (var seg in segments)
          {
            if (seg.GetLength() < tol) { nShort++; seg.Dispose(); continue; }
            if (IsInsideOrOn(seg.PointAtNormalizedLength(0.5), boundary, plane, tol))
              result.Add((seg, copyAttributes ??= CopyAttributes()));
            else
            { nOutside++; seg.Dispose(); }
          }
        }
      }
      else
      {
        var testPt = RepresentativePoint(geom);
        if (testPt.IsValid && IsInsideOrOn(testPt, boundary, plane, tol))
          result.Add((geom.Duplicate()!, CopyAttributes()));
        else
          nOutside++;
      }
      ObjectAttributes CopyAttributes()
      {
        var copy = attributes.Duplicate();
        copy.ObjectId = obj.Id;
        return copy;
      }
    }

    L($"CollectInsideObjects done: scanned={nScanned} excluded={nExcluded} bounds_skipped={nBoundsSkipped} " +
      $"intersections={nIntersections} outside={nOutside} short_fragments={nShort} collected={result.Count} elapsed_ms={watch.ElapsedMilliseconds}");
    return result;
  }

  private static BoundingBox PocketPlaneBounds(Curve curve,Plane plane) =>
    plane.Equals(Plane.WorldXY)?curve.GetBoundingBox(false):curve.GetBoundingBox(plane);

  private static bool PocketBoundsMeet(BoundingBox first,BoundingBox second,double tolerance) =>
    !first.IsValid||!second.IsValid||(first.Min.X<=second.Max.X+tolerance&&first.Max.X+tolerance>=second.Min.X&&
      first.Min.Y<=second.Max.Y+tolerance&&first.Max.Y+tolerance>=second.Min.Y);

  private static bool IsPocketSourceReference(GeometryBase geometry, Line? centerAxis, Point3d[] sourcePoints,
    double centerTolerance, double geometryTolerance) => geometry switch
  {
    Rhino.Geometry.Point point => sourcePoints.Any(location => location.DistanceTo(point.Location) <= centerTolerance),
    Curve line when centerAxis is {} axis && !line.IsClosed && line.IsLinear(Math.Max(geometryTolerance, centerTolerance)) =>
      IsAlongCenterAxis(line.PointAtStart, line.PointAtEnd, axis, centerTolerance),
    _ => false
  };

  private static bool IsAlongCenterAxis(Point3d start, Point3d end, Line axis, double tolerance)
  {
    var span = axis.To - axis.From;
    double length = span.Length;
    if (!(length > tolerance)) return false;
    var direction = span / length;
    var a = start - axis.From;
    var b = end - axis.From;
    double first = a * direction, second = b * direction;
    return Math.Abs(first - second) > tolerance && Math.Min(first, second) <= length + tolerance &&
      Math.Max(first, second) >= -tolerance &&
      (a - direction * first).Length <= tolerance && (b - direction * second).Length <= tolerance;
  }

  private static int RemoveSideStripFromCollectedCopies(
    ref List<(GeometryBase Geom, ObjectAttributes Attr)> objects,
    Curve stripBoundary, Plane plane, double tol)
  {
    var kept = new List<(GeometryBase, ObjectAttributes)>();
    var boundary = new List<Curve> { stripBoundary };
    var bounds = PocketPlaneBounds(stripBoundary,plane);
    var removed = 0;

    foreach (var (geom, attr) in objects)
    {
      if (geom is Curve crv)
      {
        if (!PocketBoundsMeet(bounds,PocketPlaneBounds(crv,plane),tol))
        { kept.Add((geom,attr)); continue; }
        var splitParams = new SortedSet<double>();
        using var events = Intersection.CurveCurve(crv, stripBoundary, tol, tol);
        if (events != null)
          foreach (var ev in events)
          {
            if (ev.IsOverlap) { splitParams.Add(ev.OverlapA.T0); splitParams.Add(ev.OverlapA.T1); }
            else splitParams.Add(ev.ParameterA);
          }

        if (splitParams.Count == 0)
        {
          if (IsStrictlyInside(crv.PointAtNormalizedLength(0.5), boundary, plane, tol))
          {
            removed++;
            continue;
          }

          kept.Add((geom, attr));
          continue;
        }

        var segments = crv.Split(splitParams);
        if (segments == null)
        {
          kept.Add((geom, attr));
          continue;
        }

        foreach (var seg in segments)
        {
          if (seg.GetLength() < tol) continue;
          if (IsStrictlyInside(seg.PointAtNormalizedLength(0.5), boundary, plane, tol))
          {
            removed++;
            continue;
          }

          kept.Add((seg, attr.Duplicate()));
        }
      }
      else
      {
        var testPt = RepresentativePoint(geom);
        if (testPt.IsValid && IsStrictlyInside(testPt, boundary, plane, tol))
        {
          removed++;
          continue;
        }

        kept.Add((geom, attr));
      }
    }

    objects = kept;
    return removed;
  }

  private static bool IsStrictlyInside(Point3d pt, List<Curve> closed, Plane plane, double tol)
  {
    if (!pt.IsValid) return false;
    foreach (var c in closed)
      if (c.Contains(pt, plane, tol) == PointContainment.Inside)
        return true;
    return false;
  }

  private static Point3d RepresentativePoint(GeometryBase geom)
  {
    switch (geom)
    {
      case TextEntity te:              return te.Plane.Origin;
      case TextDot td:                 return td.Point;
      case Rhino.Geometry.Point pt:    return pt.Location;
      default:
        var bb = geom.GetBoundingBox(true);
        return bb.IsValid ? bb.Center : Point3d.Unset;
    }
  }

  private static bool IsInsideOrOn(Point3d pt, List<Curve> closed, Plane plane, double tol)
  {
    if (!pt.IsValid) return false;
    foreach (var c in closed)
    {
      var r = c.Contains(pt, plane, tol);
      if (r == PointContainment.Inside || r == PointContainment.Coincident)
        return true;
    }
    return false;
  }

  private static Guid AddObjectToDoc(RhinoDoc doc, GeometryBase geom, ObjectAttributes attr)
  {
    switch (geom)
    {
      case Curve c:                       return doc.Objects.AddCurve(c, attr);
      case TextEntity te:                 return doc.Objects.AddText(te, attr);
      case TextDot td:                    return doc.Objects.AddTextDot(td, attr);
      case Rhino.Geometry.Point pt:       return doc.Objects.AddPoint(pt.Location, attr);
      case Hatch h:                       return doc.Objects.AddHatch(h, attr);
      case Brep b:                        return doc.Objects.AddBrep(b, attr);
      case Mesh m:                        return doc.Objects.AddMesh(m, attr);
      default:                            return doc.Objects.Add(geom, attr);
    }
  }

  // Sets a per-object display color on the doc object corresponding to the given
  // Curve reference within seamSegs / seamDocIds parallel lists.
  private static void SetDocObjectColor(RhinoDoc doc, List<Curve> segs, List<Guid> ids, Curve? c, Color color)
  {
    if (c == null) return;
    var idx = segs.FindIndex(s => ReferenceEquals(s, c));
    if (idx < 0 || idx >= ids.Count || ids[idx] == Guid.Empty) return;
    var obj = doc.Objects.FindId(ids[idx]);
    if (obj == null) return;
    obj.Attributes.ColorSource = ObjectColorSource.ColorFromObject;
    obj.Attributes.ObjectColor = color;
    obj.CommitChanges();
  }

  // Trims a seam side curve to the vertical range of the pocket:
  // from the endpoint adjacent to adjSeam down to the zipper intersection.
  private static Curve? TrimToPocketHeight(Curve seamSide, Curve adjSeam, Curve zipper,
                                            double extLen, double tol)
  {
    // Pocket top: endpoint of seamSide closest to EITHER endpoint of adjSeam
    // (they share a corner; comparing to adjSeam midpoint gave the wrong end when curve is long)
    var adjP0  = adjSeam.PointAtStart;
    var adjP1  = adjSeam.PointAtEnd;
    var dStart = Math.Min(seamSide.PointAtStart.DistanceTo(adjP0), seamSide.PointAtStart.DistanceTo(adjP1));
    var dEnd   = Math.Min(seamSide.PointAtEnd.DistanceTo(adjP0),   seamSide.PointAtEnd.DistanceTo(adjP1));
    var tTop   = dStart < dEnd ? seamSide.Domain.T0 : seamSide.Domain.T1;
    L($"  TrimToPocketHeight: seamStart={seamSide.PointAtStart}  seamEnd={seamSide.PointAtEnd}");
    L($"  adjP0={adjP0}  adjP1={adjP1}  dStart={dStart:F3}  dEnd={dEnd:F3}  tTop={tTop:F4} (={seamSide.PointAt(tTop)})");

    // Pocket bottom: intersection of extended seamSide with extended zipper
    var seamExt = seamSide.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line) ?? seamSide.DuplicateCurve();
    var zipExt  = zipper.Extend(CurveEnd.Both, extLen, CurveExtensionStyle.Line)   ?? zipper.DuplicateCurve();
    var xEvents = Intersection.CurveCurve(seamExt, zipExt, tol, tol);
    L($"  xEvents={(xEvents?.Count ?? 0)}  zipMid={zipper.PointAt(zipper.Domain.Mid)}");

    double tBot;
    if (xEvents != null && xEvents.Count > 0)
    {
      var xPt = xEvents[0].PointA;
      L($"  intersection xPt={xPt}");
      if (!seamSide.ClosestPoint(xPt, out tBot)) { L($"  ClosestPoint on seamSide failed — return null"); return null; }
    }
    else
    {
      // Fallback: project zipper midpoint onto seamSide
      L($"  no intersection — fallback: project zipper mid onto seamSide");
      if (!seamSide.ClosestPoint(zipper.PointAt(zipper.Domain.Mid), out tBot)) { L($"  fallback ClosestPoint failed — return null"); return null; }
    }

    L($"  tBot={tBot:F4} (={seamSide.PointAt(tBot)})");
    if (Math.Abs(tTop - tBot) < RhinoMath.ZeroTolerance) { L($"  tTop==tBot — return null"); return null; }
    var trimmed = seamSide.Trim(Math.Min(tTop, tBot), Math.Max(tTop, tBot));
    L($"  trimmed={(trimmed != null ? $"len={trimmed.GetLength():F2}" : "null")}");
    return trimmed;
  }
}
