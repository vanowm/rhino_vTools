using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using Eto.Forms;
using Rhino.Display;
using Rhino.UI;
using EtoRectangle = Eto.Drawing.Rectangle;
using EtoSize = Eto.Drawing.Size;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace vTools.Commands;

/// <summary>
/// Draws an argyle diamond pattern on PLOT, a bounding rectangle on CUT1,
/// and a size label on Reference.  Ported from Diamonds.py.
/// </summary>
public sealed class vDiamonds : vToolsCommand
{
  private const string SettingsSection = "vDiamonds";
  private const string WidthKey        = "width";
  private const string HeightKey       = "height";
  private const string CountWidthKey   = "countWidth";
  private const string CountHeightKey  = "countHeight";
  private const string ShowBoundaryKey = "showBoundary";
  private const string ShowSizeKey     = "showSize";
  private const string ShowCountKey    = "showCount";
  private const string LabelInsideKey  = "labelInside";
  private const string BySizeWKey      = "bySizeW";
  private const string BySizeHKey      = "bySizeH";
  private const string RoundToDiamondKey = "roundToDiamond";
  private const string LayerPlotKey    = "layerPlot";
  private const string LayerCutKey     = "layerCut";
  private const string LayerRefKey     = "layerRef";
  private const string LabelExportKey  = "vDiamonds.PatternSmithReference";
  private const string BoundaryKey     = "vDiamonds.Boundary"; // Identifies the cut rectangle on placed and copied patterns.
  private const string GuiBoxModeKey   = "windowBoxMode"; // true selects box dimensions; false selects columns and rows.
  private const string GuiBoundsKey    = "windowBounds"; // Invariant X,Y,width,height in Eto screen units.
  private const string ProjectPlacementKey = "lastPlacement"; // Saved Rhino document entry for world X, Y, Z and box width.

  // Option defaults
  private const int WindowWidth = 390; // Initial content width in Eto screen units.
  private const int WindowHeight = 504; // Initial content height in Eto screen units.
  private const int MinimumWindowWidth = 320; // Minimum outer width in Eto screen units; the content scrolls in smaller layouts.
  private const int MinimumWindowHeight = 310; // Minimum outer height in Eto screen units.
  private const int WindowPadding = 14; // Padding around the window content in Eto screen units.
  private const int SectionPadding = 10; // Padding and spacing inside a section in Eto screen units.
  private const int ControlGap = 6; // Gap between adjacent controls in Eto screen units.
  private const int NumberArrowWidth = 16; // Width of the stacked step buttons in Eto screen units.
  private const string NumberUpArrow = "M0,4 L4,0 L8,4 Z"; // Up triangle in an 8-by-4 device-independent canvas.
  private const string NumberDownArrow = "M0,0 L8,0 L4,4 Z"; // Down triangle in an 8-by-4 device-independent canvas.
  private const double DimensionStep = 1.0 / 16; // Model units added or subtracted by a dimension step.
  private const double CountStep = 0.5; // Diamonds added or subtracted by a count step.
  private const double MaximumInputValue = int.MaxValue - 1.0; // Largest dimension or count representable in the fraction formatter.
  private const double EditDelay = 0.12; // Seconds of typing inactivity before rebuilding the preview.
  private const int MaximumGridCount = 5000; // Maximum combined columns and rows for the live preview and interactive placement.
  private const int MaximumProjectPlacementLength = 256; // Maximum JSON length for four persisted placement numbers.

  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultLayerPlot", "Rhino layer name or full layer path.", OptionKeys = "layerPlot")] private const string DefaultLayerPlot = "PLOT"; // Rhino layer name or full layer path.

  private static readonly string ConfiguredDefaultLayerPlot = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultLayerPlot", DefaultLayerPlot); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultLayerCut", "Rhino layer name or full layer path.", OptionKeys = "layerCut")] private const string DefaultLayerCut = "CUT1"; // Rhino layer name or full layer path.

  private static readonly string ConfiguredDefaultLayerCut = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultLayerCut", DefaultLayerCut); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultLayerReference", "Rhino layer name or full layer path.", OptionKeys = "layerRef")] private const string DefaultLayerReference = "Reference"; // Rhino layer name or full layer path.

  private static readonly string ConfiguredDefaultLayerReference = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultLayerReference", DefaultLayerReference); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultWidth", "Diamond width in model units; greater than zero.", OptionKeys = "width")] private const double DefaultWidth  = 2.0; // Diamond width in model units; greater than zero.

  private static readonly double ConfiguredDefaultWidth = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultWidth", DefaultWidth); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultHeight", "Diamond height in model units; greater than zero.", OptionKeys = "height")] private const double DefaultHeight = 2.0; // Diamond height in model units; greater than zero.

  private static readonly double ConfiguredDefaultHeight = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultHeight", DefaultHeight); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultCW", "Number of diamonds across; one or greater.", OptionKeys = "countWidth")] private const double DefaultCW     = 3.0; // Number of diamonds across; one or greater.

  private static readonly double ConfiguredDefaultCW = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultCW", DefaultCW); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultCH", "Number of diamonds high; one or greater.", OptionKeys = "countHeight")] private const double DefaultCH     = 3.0; // Number of diamonds high; one or greater.

  private static readonly double ConfiguredDefaultCH = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultCH", DefaultCH); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultShowBoundary", "true creates the bounding rectangle; false omits it.", OptionKeys = "showBoundary")] private const bool DefaultShowBoundary = true; // true creates the bounding rectangle; false omits it.

  private static readonly bool ConfiguredDefaultShowBoundary = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultShowBoundary", DefaultShowBoundary); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultShowSize", "true creates the size label; false omits it.", OptionKeys = "showSize")] private const bool DefaultShowSize = true; // true creates the size label; false omits it.

  private static readonly bool ConfiguredDefaultShowSize = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultShowSize", DefaultShowSize); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultShowCount", "true includes diamond counts in the label; false omits them.", OptionKeys = "showCount")] private const bool DefaultShowCount = true; // true includes diamond counts in the label; false omits them.

  private static readonly bool ConfiguredDefaultShowCount = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultShowCount", DefaultShowCount); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultLabelInside", "FitAll centers the fitted stack; Fit bottom-aligns it. Both fit within the padded boundary. No places labels above.", OptionKeys = "labelInside")] private const LabelInsideMode DefaultLabelInside = LabelInsideMode.No; // FitAll centers the fitted stack; Fit bottom-aligns it. Both fit within the padded boundary. No places labels above.

  private static readonly LabelInsideMode ConfiguredDefaultLabelInside = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultLabelInside", DefaultLabelInside); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultBySizeWidth", "Boundary width in model units; zero means unset.", OptionKeys = "bySizeW")] private const double DefaultBySizeWidth = 0.0; // Boundary width in model units; zero means unset.

  private static readonly double ConfiguredDefaultBySizeWidth = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultBySizeWidth", DefaultBySizeWidth); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultBySizeHeight", "Boundary height in model units; zero means unset.", OptionKeys = "bySizeH")] private const double DefaultBySizeHeight = 0.0; // Boundary height in model units; zero means unset.

  private static readonly double ConfiguredDefaultBySizeHeight = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultBySizeHeight", DefaultBySizeHeight); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DefaultRoundToDiamond", "Full rounds upward by whole diamonds; Half rounds upward by half diamonds; None preserves the requested boundary.", OptionKeys = "roundToDiamond")] private const DiamondRoundingMode DefaultRoundToDiamond = DiamondRoundingMode.None; // Full rounds upward by whole diamonds; Half rounds upward by half diamonds; None preserves the requested boundary.

  private static readonly DiamondRoundingMode ConfiguredDefaultRoundToDiamond = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DefaultRoundToDiamond", DefaultRoundToDiamond); // Resolved once from advanced defaults; restart Rhino after changes.

  private static string _layerPlot = ConfiguredDefaultLayerPlot;
  private static string _layerCut  = ConfiguredDefaultLayerCut;
  private static string _layerRef  = ConfiguredDefaultLayerReference;

  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.PlotColor", "Color assigned when the PLOT layer is created.", "#FF0F8A8A")] private static readonly Color PlotColor = global::vTools.CommandDefaults.GetColor("vDiamonds", "vTools.Commands.vDiamonds.PlotColor", Color.FromArgb(0x0F, 0x8A, 0x8A)); // Color assigned when the PLOT layer is created.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.CutColor", "Color assigned when the CUT1 layer is created.", "#FFCC3333")] private static readonly Color CutColor  = global::vTools.CommandDefaults.GetColor("vDiamonds", "vTools.Commands.vDiamonds.CutColor", Color.FromArgb(0xCC, 0x33, 0x33)); // Color assigned when the CUT1 layer is created.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.RefColor", "Color assigned when the Reference layer is created.", "#FFFFFFFF")] private static readonly Color RefColor  = global::vTools.CommandDefaults.GetColor("vDiamonds", "vTools.Commands.vDiamonds.RefColor", Color.White); // Color assigned when the Reference layer is created.

  private const double LabelGap = 0.125; // Minimum gap from the boundary to the label stack in model units; zero or greater.
  private const double InitialLabelHeightRatio = 0.1; // Starting text height as a share of boundary width before measuring glyphs.
  private const double LabelDisplayScale = 1.0; // Labels use full model size to match the fabrication boundary.
  private const double AdditionalLabelGapFactor = 0.25; // Extra gap below the heading as a fraction of its visible height.
  private const int BoundaryDisplayOrder = 1; // Positive native draw order puts the cut boundary ahead of ordinary plot lines.
  private const int LabelDisplayOrder = 2; // Native draw order above the boundary and plot lines.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.LabelLineGapFactor", "Gap above the details as a fraction of the visible size-label height; zero or greater.")] private const double LabelLineGapFactor = 0.1; // Gap above the details as a fraction of the visible size-label height; zero or greater.

  private static readonly double ConfiguredLabelLineGapFactor = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.LabelLineGapFactor", LabelLineGapFactor); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DetailsLineGapFactor", "Gap between the detail rows as a fraction of the visible count-label height; zero or greater.")] private const double DetailsLineGapFactor = 0.1; // Gap between the detail rows as a fraction of the visible count-label height; zero or greater.

  private static readonly double ConfiguredDetailsLineGapFactor = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DetailsLineGapFactor", DetailsLineGapFactor); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.DetailsTextWidthFactor", "Boundary-width share available to the two detail rows; greater than zero and less than one.")] private const double DetailsTextWidthFactor = 0.9; // Boundary-width share available to the two detail rows; greater than zero and less than one.

  private static readonly double ConfiguredDetailsTextWidthFactor = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.DetailsTextWidthFactor", DetailsTextWidthFactor); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.InsideLabelPaddingFraction", "Empty inset on each boundary side when LabelInside is enabled; from zero through less than 0.5.")] private const double InsideLabelPaddingFraction = 0.035; // Empty inset on each boundary side when LabelInside is enabled; from zero through less than 0.5.

  private static readonly double ConfiguredInsideLabelPaddingFraction = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.InsideLabelPaddingFraction", InsideLabelPaddingFraction); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vDiamonds", "vTools.Commands.vDiamonds.RoundUpRatioTolerance", "Dimensionless tolerance subtracted before ceiling a diamond-count increment; small positive value.")] private const double RoundUpRatioTolerance = 1e-10; // Dimensionless tolerance subtracted before ceiling a diamond-count increment; small positive value.

  private static readonly double ConfiguredRoundUpRatioTolerance = global::vTools.CommandDefaults.Get("vDiamonds", "vTools.Commands.vDiamonds.RoundUpRatioTolerance", RoundUpRatioTolerance); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandChoicesAttribute("vDiamonds", "roundToDiamond", false, "Full", "Half", "None")] private static readonly string[] RoundToDiamondNames = global::vTools.CommandChoices.Values(typeof(global::vTools.Commands.vDiamonds), nameof(RoundToDiamondNames)); // Command-line values in DiamondRoundingMode numeric order.
  [global::vTools.CommandChoicesAttribute("vDiamonds", "labelInside", false, "FitAll", "Fit", "No")] private static readonly string[] LabelInsideNames = global::vTools.CommandChoices.Values(typeof(global::vTools.Commands.vDiamonds), nameof(LabelInsideNames)); // Command-line values in LabelInsideMode numeric order.

  private enum DiamondRoundingMode
  {
    Full,
    Half,
    None
  }

  private enum LabelInsideMode
  {
    FitAll,
    Fit,
    No
  }

  private static double _width        = ConfiguredDefaultWidth;
  private static double _height       = ConfiguredDefaultHeight;
  private static double _cw           = ConfiguredDefaultCW;
  private static double _ch           = ConfiguredDefaultCH;
  private static bool   _showBoundary = ConfiguredDefaultShowBoundary;
  private static bool   _showSize     = ConfiguredDefaultShowSize;
  private static bool   _showCount    = ConfiguredDefaultShowCount;
  private static LabelInsideMode _labelInside = ConfiguredDefaultLabelInside;
  private static double _bySizeW      = ConfiguredDefaultBySizeWidth; // stored dims (always positive when ever set)
  private static double _bySizeH      = ConfiguredDefaultBySizeHeight;
  private static DiamondRoundingMode _roundToDiamond = ConfiguredDefaultRoundToDiamond;
  private static bool   _bySizeActive = false; // transient: true only during the current invocation

  public override string EnglishName => "vDiamonds";

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    LoadSettings();
    UpdateExistingOutput(doc);
    if (mode == RunMode.Interactive)
      return RunWithWindow(doc);

    _bySizeActive = false;  // never carry over across scripted invocations
    EnsureLayer(doc, _layerPlot, PlotColor);
    EnsureLayer(doc, _layerCut,  CutColor);
    EnsureLayer(doc, _layerRef,  RefColor);
    var lastPlacementPoint = Point3d.Unset;

    while (true)
    {
      var layout = GetLayout(_bySizeActive);
      using var pattern = BuildPattern(doc, layout, _bySizeActive);
      var bySizeMode = _roundToDiamond switch
      {
        DiamondRoundingMode.Full => "full-rounded",
        DiamondRoundingMode.Half => "half-rounded",
        _ => "centered"
      };
      var bySizeNote = _bySizeActive
        ? $"  ({bySizeMode} {FmtFrac(layout.Columns)} x {FmtFrac(layout.Rows)} diamonds)"
        : "";
      RhinoApp.WriteLine($"Boundary box: {FmtFrac(layout.Width)} x {FmtFrac(layout.Height)}{bySizeNote}");

      EventHandler<GetPointDrawEventArgs> onDraw = (_, e) =>
      {
        lastPlacementPoint = e.CurrentPoint;
        pattern.Draw(e.Display, e.CurrentPoint);
      };

      var togBoundary = new OptionToggle(_showBoundary, "No", "Yes");
      var togSize     = new OptionToggle(_showSize,     "No", "Yes");
      var togCount    = new OptionToggle(_showCount,    "No", "Yes");

      using var gp = new GetPoint();
      gp.EnableTransparentCommands(true);
      gp.SetCommandPrompt("Pick bottom-left corner of diamond pattern");
      gp.AcceptString(true);
      gp.AcceptNothing(true);
      var idxW        = gp.AddOption("Width",       FmtOpt(_width));
      var idxH        = gp.AddOption("Height",      FmtOpt(_height));
      var idxCW       = gp.AddOption("CountWidth",  FmtOpt(_cw));
      var idxCH       = gp.AddOption("CountHeight", FmtOpt(_ch));
      var idxBySize   = _bySizeActive
        ? gp.AddOption("BySize", $"{FmtOpt(_bySizeW)}x{FmtOpt(_bySizeH)}")
        : gp.AddOption("BySize");
      var idxBoundary = gp.AddOptionToggle("Boundary", ref togBoundary);
      var idxSize     = gp.AddOptionToggle("Size",     ref togSize);
      var idxCount    = gp.AddOptionToggle("Count",    ref togCount);
      var idxLabelInside = gp.AddOptionList(
        "LabelInside",
        LabelInsideNames,
        (int)_labelInside);

      gp.DynamicDraw += onDraw;
      var result = gp.Get();
      gp.DynamicDraw -= onDraw;

      if (result == GetResult.Cancel)
        return Result.Cancel;

      // Direct string input at placement: "widthxheight" sets diamond size
      if (result == GetResult.String)
      {
        var raw = gp.StringResult().Trim();
        var xi  = raw.IndexOf('x', StringComparison.OrdinalIgnoreCase);
        if (xi > 0)
        {
          var a = ParseFrac(raw[..xi]);
          var b = ParseFrac(raw[(xi + 1)..]);
          if (a.HasValue && b.HasValue)
          {
            if (a.Value > 0.0) _width  = a.Value;
            if (b.Value > 0.0) _height = b.Value;
          }
        }
        else
        {
          var v = ParseFrac(raw);
          if (v.HasValue && v.Value > 0.0) _width = v.Value;
        }
        SaveSettings();
        continue;
      }

      if (result == GetResult.Option)
      {
        var opt = gp.Option();
        if (opt == null) continue;

        if (opt.Index == idxW)
        {
          var v = GetDoubleSubprompt("Diamond width", _width);
          if (v == null) return Result.Cancel;
          if (v.Value > 0.0) _width = v.Value;
        }
        else if (opt.Index == idxH)
        {
          var v = GetDoubleSubprompt("Diamond height", _height);
          if (v == null) return Result.Cancel;
          if (v.Value > 0.0) _height = v.Value;
        }
        else if (opt.Index == idxCW)
        {
          var v = GetDoubleSubprompt("Number of diamonds wide", _cw);
          if (v == null) return Result.Cancel;
          if (v.Value >= 1.0) _cw = v.Value;
        }
        else if (opt.Index == idxCH)
        {
          var v = GetDoubleSubprompt("Number of diamonds tall", _ch);
          if (v == null) return Result.Cancel;
          if (v.Value >= 1.0) _ch = v.Value;
        }
        else if (opt.Index == idxBySize)
        {
          double curBsW = _bySizeW > 0.0 ? _bySizeW : layout.Width;
          double curBsH = _bySizeH > 0.0 ? _bySizeH : layout.Height;
          var v = GetBySizeSubprompt(
            "Boundary box size (0 to deactivate)",
            curBsW,
            curBsH,
            _roundToDiamond);
          if (v == null) return Result.Cancel;
          if (v.Value.A <= 0.0 || v.Value.B <= 0.0)
            _bySizeActive = false;  // deactivate only; stored dims are preserved
          else
          {
            _bySizeW = v.Value.A; _bySizeH = v.Value.B;
            _bySizeActive = true;
          }
          _roundToDiamond = v.Value.RoundToDiamond;
        }
        else if (opt.Index == idxBoundary) _showBoundary = togBoundary.CurrentValue;
        else if (opt.Index == idxSize)     _showSize     = togSize.CurrentValue;
        else if (opt.Index == idxCount)    _showCount    = togCount.CurrentValue;
        else if (opt.Index == idxLabelInside)
        {
          var selectedIndex = opt.CurrentListOptionIndex;
          selectedIndex = Math.Max(
            0,
            Math.Min(LabelInsideNames.Length - 1, selectedIndex));
          _labelInside = (LabelInsideMode)selectedIndex;
        }

        SaveSettings();
        continue;
      }

      if (result is GetResult.Point or GetResult.Nothing)
      {
        var placementPoint = result == GetResult.Point
          ? gp.Point()
          : lastPlacementPoint;
        if (!placementPoint.IsValid)
          placementPoint = Point3d.Origin;
        pattern.Place(doc, placementPoint);
        _bySizeActive = false;  // BySize is one-time; deactivate after placement (dims preserved)
        SaveSettings();
        doc.Views.Redraw();
        return Result.Success;
      }
    }
  }

  private Result RunWithWindow(RhinoDoc doc)
  {
    using var preview = new PlacementPreview(doc);
    using var window = new DiamondsWindow(doc, preview) { Owner = RhinoEtoApp.MainWindowForDocument(doc) };
    using var picker = new GetPoint { FullFrameRedrawDuringGet = true };
    using var shortcuts = new LocalUndoRedoShortcutSession(nameof(vDiamonds), window.QueueHistory);
    picker.AcceptCustomMessage(true);
    picker.AcceptNothing(true);
    picker.EnableTransparentCommands(true);
    picker.SetCommandPrompt("Pick the bottom-left corner, or press Enter to finish");
    picker.MouseMove += (_, e) => preview.MoveTo(e.Viewport, e.Point);
    bool finished = false;
    window.Closed += (_, _) =>
    {
      if (!finished)
        GetBaseClass.PostCustomMessage(window);
    };

    bool placed = false;
    try
    {
      window.Show();
      preview.Enabled = true;
      doc.Views.Redraw();
      while (!window.IsDisposed && window.Visible)
      {
        Point3d? point = null;
        if (window.TryTakeAction(out var action))
        {
          if (action != PlacementAction.Add)
          {
            preview.ApplyHistory(action == PlacementAction.Redo);
            window.UpdateAddButton();
            doc.Views.Redraw();
            continue;
          }
        }
        else
        {
          var result = picker.Get();
          if (window.IsDisposed || !window.Visible)
            break;
          if (result == GetResult.CustomMessage)
            continue;
          if (result != GetResult.Point)
            break;
          point = picker.Point();
        }

        if (window.Place(point))
          placed = true;
        doc.Views.Redraw();
      }
    }
    finally
    {
      finished = true;
      preview.Enabled = false;
      if (!window.IsDisposed && window.Visible)
        window.Close();
      doc.Views.Redraw();
    }

    return placed ? Result.Success : Result.Cancel;
  }

  private enum PlacementAction { Add, Undo, Redo }

  private sealed class DiamondsWindow : Form
  {
    private readonly RhinoDoc _doc;
    private readonly PlacementPreview _preview;
    private readonly UITimer _editTimer = new() { Interval = EditDelay };
    private readonly NumberInput _widthField, _heightField, _columnsField, _rowsField, _boxWidthField, _boxHeightField;
    private readonly RadioButton _countMode, _boxMode, _noLabel, _aboveLabel, _insideLabel;
    private readonly TextBox _additionalText = new() { PlaceholderText = "Additional text (optional)", ToolTip = "Heading above the label dimensions" };
    private readonly CheckBox _cutBoundary;
    private readonly DropDown _rounding;
    private readonly Label _diamondSize = new(), _boxSize = new();
    private readonly TableLayout _measurements;
    private readonly Label _status = new() { Wrap = WrapMode.Word, Visible = false };
    private readonly Button _add = new() { Text = "Add", Enabled = false };
    private readonly Queue<PlacementAction> _actions = new();
    private bool _pending;

    internal DiamondsWindow(RhinoDoc doc, PlacementPreview preview)
    {
      _doc = doc;
      _preview = preview;
      Title = "Diamonds";
      ClientSize = new EtoSize(WindowWidth, WindowHeight);
      MinimumSize = new EtoSize(MinimumWindowWidth, MinimumWindowHeight);
      Maximizable = false;
      ShowInTaskbar = true;

      var saved = ToolsOptionStore.Read(SettingsSection, section =>
      {
        ToolsOptionStore.TryGetBool(section, GuiBoxModeKey, out var boxMode);
        return (boxMode, Bounds: ToolsOptionStore.TryGetString(section, GuiBoundsKey, out var value) ? ParseBounds(value) : null);
      });

      _widthField = new(_width, "Diamond width");
      _heightField = new(_height, "Diamond height");
      _columnsField = new(_cw, "Columns", count: true);
      _rowsField = new(_ch, "Rows", count: true);
      _boxWidthField = new(_bySizeW > 0 ? _bySizeW : _width * _cw, "Box width");
      _boxHeightField = new(_bySizeH > 0 ? _bySizeH : _height * _ch, "Box height");
      _countMode = new RadioButton { Text = "Count", Checked = !saved.boxMode };
      _boxMode = new RadioButton(_countMode) { Text = "Box", Checked = saved.boxMode };
      _noLabel = new RadioButton { Text = "None", Checked = !_showSize && !_showCount };
      _aboveLabel = new RadioButton(_noLabel) { Text = "Above", Checked = !_noLabel.Checked && _labelInside == LabelInsideMode.No };
      _insideLabel = new RadioButton(_noLabel) { Text = "Inside", Checked = !_noLabel.Checked && _labelInside != LabelInsideMode.No };
      _cutBoundary = new CheckBox { Text = "Cut boundary", Checked = _showBoundary };
      _rounding = new DropDown { DataStore = new[] { "Whole diamonds", "Half diamonds", "Exact box size" }, SelectedIndex = (int)_roundToDiamond };

      var cell = new TableLayout { Spacing = new EtoSize(ControlGap, ControlGap), Rows = { DimensionRow(null, _widthField, _heightField) } };
      var dimensions = new TableLayout
      {
        Spacing = new EtoSize(ControlGap, ControlGap),
        Rows = { DimensionRow(_countMode, _columnsField, _rowsField), DimensionRow(_boxMode, _boxWidthField, _boxHeightField) }
      };
      var roundingRow = new TableLayout
      {
        Spacing = new EtoSize(ControlGap, 0),
        Rows = { new TableRow(new Label { Text = "Rounding", VerticalAlignment = VerticalAlignment.Center }, new TableCell(_rounding, true)) }
      };
      var pattern = new StackLayout
      {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Spacing = ControlGap,
        Items = { dimensions, roundingRow, _cutBoundary }
      };
      var labels = new StackLayout
      {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Spacing = ControlGap,
        Items = { _noLabel, _aboveLabel, _insideLabel, _additionalText }
      };
      _measurements = new TableLayout
      {
        Spacing = new EtoSize(SectionPadding, ControlGap),
        Rows =
        {
          new TableRow(new Label { Text = "Diamond size" }, new TableCell(_diamondSize, true)),
          new TableRow(new Label { Text = "Box size" }, new TableCell(_boxSize, true))
        }
      };
      _add.ToolTip = "Place to the right at the same Y (Enter). Click in the drawing to place the first pattern.";
      _add.Click += (_, _) => RequestAdd();
      if (ControlObject is System.Windows.Window nativeWindow)
        nativeWindow.AddHandler(System.Windows.Input.Keyboard.PreviewKeyDownEvent,
          new System.Windows.Input.KeyEventHandler(OnWindowKeyDown), handledEventsToo: true);
      var done = new Button { Text = "Done" };
      done.Click += (_, _) => Close();
      var footer = new TableLayout
      {
        Spacing = new EtoSize(ControlGap, 0),
        Rows = { new TableRow(new TableCell(null, true), _add, done) }
      };
      var sections = new StackLayout
      {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Padding = WindowPadding,
        Spacing = SectionPadding,
        Items =
        {
          Section("Diamond size", cell), Section("Pattern size", pattern), Section("Label type", labels),
          _measurements, _status, footer
        }
      };
      Content = new Scrollable { Border = BorderType.None, Content = sections };

      foreach (var field in new[] { _widthField, _heightField, _columnsField, _rowsField, _boxWidthField, _boxHeightField })
        field.TextChanged += (_, _) => QueueEdit();
      foreach (var radio in new[] { _countMode, _boxMode, _noLabel, _aboveLabel, _insideLabel })
        radio.CheckedChanged += (_, _) => QueueEdit();
      _additionalText.TextChanged += (_, _) => QueueEdit();
      _cutBoundary.CheckedChanged += (_, _) => QueueEdit();
      _rounding.SelectedIndexChanged += (_, _) => QueueEdit();
      _editTimer.Elapsed += (_, _) => RefreshPreview();

      Shown += (_, _) =>
      {
        if (saved.Bounds is { } bounds)
          Eto.Forms.Application.Instance.AsyncInvoke(() => { if (!IsDisposed && Visible) Bounds = FitBounds(bounds); });
      };
      Closing += (_, _) =>
      {
        _editTimer.Stop();
        if (_pending)
          RefreshPreview();
        var bounds = RestoreBounds;
        SaveSettings(bounds.Width > 0 && bounds.Height > 0 ? bounds : Bounds, _boxMode.Checked);
      };
      UpdateFieldAvailability();
      RefreshPreview();
    }

    private static TableRow DimensionRow(Control? mode, NumberInput first, NumberInput second)
    {
      var times = new Label { Text = "×", VerticalAlignment = VerticalAlignment.Center };
      return mode == null
        ? new TableRow(new TableCell(first, true), times, new TableCell(second, true))
        : new TableRow(mode, new TableCell(first, true), times, new TableCell(second, true));
    }

    private static GroupBox Section(string title, Control content) => new()
    {
      Text = title,
      Content = new Panel { Padding = SectionPadding, Content = content }
    };

    private static EtoRectangle? ParseBounds(string value)
    {
      var parts = value.Split(',');
      if (parts.Length != 4 ||
          !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
          !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
          !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int width) ||
          !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int height) ||
          width < MinimumWindowWidth || height < MinimumWindowHeight)
        return null;
      return new EtoRectangle(x, y, width, height);
    }

    private static EtoRectangle FitBounds(EtoRectangle bounds)
    {
      var areas = Screen.Screens.Select(screen => screen.WorkingArea).Where(area => area.Width > 0 && area.Height > 0).ToArray();
      if (areas.Length == 0)
        return bounds;

      var area = areas.OrderBy(candidate =>
      {
        double x = bounds.X + bounds.Width * 0.5, y = bounds.Y + bounds.Height * 0.5;
        double dx = x - Math.Clamp(x, candidate.Left, candidate.Right);
        double dy = y - Math.Clamp(y, candidate.Top, candidate.Bottom);
        return dx * dx + dy * dy;
      }).First();
      int width = Math.Min(Math.Max(MinimumWindowWidth, bounds.Width), (int)area.Width);
      int height = Math.Min(Math.Max(MinimumWindowHeight, bounds.Height), (int)area.Height);
      return new EtoRectangle(Math.Clamp(bounds.X, (int)area.Left, (int)area.Right - width),
        Math.Clamp(bounds.Y, (int)area.Top, (int)area.Bottom - height), width, height);
    }

    private void UpdateFieldAvailability()
    {
      bool byBox = _boxMode.Checked;
      _columnsField.Enabled = _rowsField.Enabled = !byBox;
      _boxWidthField.Enabled = _boxHeightField.Enabled = _rounding.Enabled = byBox;
      _additionalText.Enabled = !_noLabel.Checked;
    }

    private void QueueEdit()
    {
      UpdateFieldAvailability();
      _pending = true;
      _editTimer.Stop();
      _editTimer.Start();
    }

    private void RefreshPreview()
    {
      _editTimer.Stop();
      _pending = false;
      bool byBox = _boxMode.Checked;
      string? problem = null;
      DiamondPattern? pattern = null;
      if (!_widthField.TryRead(out var width) || !_heightField.TryRead(out var height))
        problem = "Enter a positive diamond width and height.";
      else
      {
        bool validCount = _columnsField.TryRead(out var columns) & _rowsField.TryRead(out var rows);
        bool validBox = _boxWidthField.TryRead(out var boxWidth) & _boxHeightField.TryRead(out var boxHeight);
        if (byBox ? !validBox : !validCount)
          problem = byBox ? "Enter a positive box width and height." : "Enter at least one column and one row.";
        else if ((byBox ? boxWidth / width + boxHeight / height : columns + rows) > MaximumGridCount)
          problem = "Reduce the number of diamonds to update the preview.";
        else
        {
          _width = width;
          _height = height;
          if (validCount) { _cw = columns; _ch = rows; }
          if (validBox) { _bySizeW = boxWidth; _bySizeH = boxHeight; }
          _roundToDiamond = (DiamondRoundingMode)_rounding.SelectedIndex;
          _showBoundary = _cutBoundary.Checked == true;
          _showSize = _showCount = !_noLabel.Checked;
          _labelInside = _insideLabel.Checked ? LabelInsideMode.FitAll : LabelInsideMode.No;
          var layout = GetLayout(byBox);
          if (layout.Width >= int.MaxValue || layout.Height >= int.MaxValue)
            problem = "Reduce the overall pattern size to update the preview.";
          else
          {
            try
            {
              pattern = BuildPattern(_doc, layout, byBox, _noLabel.Checked ? null : _additionalText.Text.Trim());
              _diamondSize.Text = $"{FormatLabelNumber(width)} × {FormatLabelNumber(height)}";
              _boxSize.Text = $"{FormatLabelNumber(layout.Width)} × {FormatLabelNumber(layout.Height)}";
            }
            catch (InvalidOperationException error)
            {
              problem = error.Message;
              Log.Write(nameof(vDiamonds), "{0}", error);
            }
          }
        }
      }
      _status.Text = problem ?? "";
      _status.Visible = problem != null;
      _measurements.Visible = problem == null;
      _preview.Update(pattern);
      UpdateAddButton();
      _doc.Views.Redraw();
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
      var modifiers = System.Windows.Input.Keyboard.Modifiers;
      if (e.Key == System.Windows.Input.Key.Enter && modifiers == System.Windows.Input.ModifierKeys.None &&
          _rounding.ControlObject is not System.Windows.Controls.ComboBox { IsDropDownOpen: true })
      {
        e.Handled = true;
        if (!e.IsRepeat)
          RequestAdd();
        return;
      }

      // Keep Ctrl+Z local to the text editor when a field has keyboard focus.
      if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase ||
          (modifiers != System.Windows.Input.ModifierKeys.Control &&
           modifiers != (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift)) ||
          e.Key is not (System.Windows.Input.Key.Z or System.Windows.Input.Key.Y))
        return;

      e.Handled = true;
      if (!e.IsRepeat)
        GetBaseClass.PostCustomMessage(QueueHistory(e.Key == System.Windows.Input.Key.Y ||
          modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)));
    }

    private void RequestAdd()
    {
      if (_pending)
        RefreshPreview();
      if (!_add.Enabled)
        return;

      _actions.Enqueue(PlacementAction.Add);
      UpdateAddButton();
      GetBaseClass.PostCustomMessage(this);
    }

    internal void UpdateAddButton() => _add.Enabled = _preview.CanAdd && !_actions.Contains(PlacementAction.Add);

    internal object QueueHistory(bool redo)
    {
      _actions.Enqueue(redo ? PlacementAction.Redo : PlacementAction.Undo);
      return this;
    }

    // The native custom message only wakes the picker. Read each queued action once.
    internal bool TryTakeAction(out PlacementAction action) => _actions.TryDequeue(out action);

    internal bool Place(Point3d? point)
    {
      if (_pending)
        RefreshPreview();
      var placement = _preview.Place(point);
      UpdateAddButton();
      return placement;
    }
  }

  private sealed class NumberInput : TableLayout
  {
    private readonly TextBox _editor;
    private readonly bool _count;

    internal NumberInput(double value, string title, bool count = false)
    {
      _count = count;
      _editor = new TextBox
      {
        Text = value.ToString("R", CultureInfo.InvariantCulture),
        PlaceholderText = title,
        ToolTip = title
      };

      var up = StepButton(1, NumberUpArrow, $"Increase {title}");
      var down = StepButton(-1, NumberDownArrow, $"Decrease {title}");
      var arrows = new System.Windows.Controls.Primitives.UniformGrid
      {
        Rows = 2, Columns = 1, Width = NumberArrowWidth, Children = { up, down }
      };
      Rows.Add(new TableRow(new TableCell(_editor, true), new NativeControlHost(arrows) { Width = NumberArrowWidth }));

      // Keep native keyboard stepping available while preserving editable fractions.
      if (_editor.ControlObject is System.Windows.Controls.TextBox editor)
        editor.PreviewKeyDown += (_, e) =>
        {
          if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None ||
              e.Key is not (System.Windows.Input.Key.Up or System.Windows.Input.Key.Down))
            return;
          Step(e.Key == System.Windows.Input.Key.Up ? 1 : -1);
          e.Handled = true;
        };

      _editor.TextChanged += (_, _) => UpdateArrows();
      UpdateArrows();

      void UpdateArrows()
      {
        bool valid = TryRead(out var current);
        up.IsEnabled = valid && current < MaximumInputValue;
        down.IsEnabled = valid && current > (_count ? 1 : DimensionStep);
      }
    }

    internal event EventHandler<EventArgs> TextChanged
    {
      add => _editor.TextChanged += value;
      remove => _editor.TextChanged -= value;
    }

    internal bool TryRead(out double value)
    {
      value = ParseFrac(_editor.Text) ?? double.NaN;
      return double.IsFinite(value) && value <= MaximumInputValue && (_count ? value >= 1 : value > RhinoMath.ZeroTolerance);
    }

    private System.Windows.Controls.Primitives.RepeatButton StepButton(int direction, string path, string name)
    {
      var arrow = new System.Windows.Shapes.Path { Data = System.Windows.Media.Geometry.Parse(path) };
      var button = new System.Windows.Controls.Primitives.RepeatButton
      {
        Content = arrow, Focusable = false, MinWidth = 0, MinHeight = 0,
        Padding = new System.Windows.Thickness(0), ToolTip = name
      };
      arrow.SetBinding(System.Windows.Shapes.Shape.FillProperty,
        new System.Windows.Data.Binding(nameof(button.Foreground)) { Source = button });
      System.Windows.Automation.AutomationProperties.SetName(button, name);
      button.Click += (_, e) => { Step(direction); e.Handled = true; };
      return button;
    }

    private void Step(int direction)
    {
      if (!TryRead(out double value))
        return;

      double increment = _count ? CountStep : DimensionStep;
      double minimum = _count ? 1 : Math.Min(value, DimensionStep);
      double next = Math.Clamp(value + direction * increment, minimum, MaximumInputValue);
      _editor.Text = next.ToString("R", CultureInfo.InvariantCulture);
    }
  }

  private sealed class PlacementPreview : DisplayConduit, IDisposable
  {
    private readonly RhinoDoc _doc;
    private Guid _viewport;
    private Point3d _point;
    private bool _followCursor;
    private DiamondPattern? _pattern;
    private PlacedPattern? _lastPlacement;
    private readonly Stack<PlacementChange> _undo = new(), _redo = new();

    private Point3d? AddAnchor => _pattern is { } pattern ? _lastPlacement?.NextAnchor(pattern.DiamondWidth) : null;
    private Point3d PreviewAnchor => _followCursor ? _point : AddAnchor ?? _point;

    internal bool CanAdd => AddAnchor is { IsValid: true };

    internal PlacementPreview(RhinoDoc doc)
    {
      _doc = doc;
      _lastPlacement = PlacedPattern.Read(doc);
      var viewport = doc.Views.ActiveView?.ActiveViewport;
      _viewport = viewport?.Id ?? Guid.Empty;
      _point = viewport?.ConstructionPlane().Origin ?? Point3d.Origin;
    }

    internal void MoveTo(RhinoViewport? viewport, Point3d point)
    {
      _viewport = viewport?.Id ?? Guid.Empty;
      _point = point;
      _followCursor = true;
    }

    internal void Update(DiamondPattern? pattern)
    {
      _pattern?.Dispose();
      _pattern = pattern;
    }

    internal bool Place(Point3d? point)
    {
      if (_pattern is not { } pattern)
        return false;

      var anchor = point ?? AddAnchor;
      if (anchor is not { IsValid: true } placement || pattern.Place(_doc, placement, _lastPlacement) is not { } saved)
        return false;

      _lastPlacement = saved.After;
      _undo.Push(saved);
      _redo.Clear();
      _viewport = _doc.Views.ActiveView?.ActiveViewport.Id ?? _viewport;
      _point = placement;
      _followCursor = false;
      return true;
    }

    internal void ApplyHistory(bool redo)
    {
      var source = redo ? _redo : _undo;
      var destination = redo ? _undo : _redo;
      if (!source.TryPeek(out var change))
        return;

      int applied = 0;
      while (applied < change.Objects.Count && SetVisible(change.Objects[applied], redo))
        applied++;

      if (applied != change.Objects.Count)
      {
        while (applied > 0)
          if (!SetVisible(change.Objects[--applied], !redo))
            Log.Write(nameof(vDiamonds), "Could not roll back diamond placement history for {0}.", change.Objects[applied].Id);
        RhinoApp.WriteLine("vDiamonds could not change the placement because its objects changed or are locked.");
        return;
      }

      source.Pop();
      destination.Push(change);
      _lastPlacement = redo ? change.After : change.Before;
      PlacedPattern.Remember(_doc, _lastPlacement);
      _point = change.After.Anchor;
      _followCursor = false;

      bool SetVisible((Guid Id, uint Serial) entry, bool visible)
      {
        if (visible)
          return _doc.Objects.Undelete(entry.Serial);

        var obj = _doc.Objects.FindId(entry.Id);
        return obj is { IsDeleted: false } && obj.RuntimeSerialNumber == entry.Serial && _doc.Objects.Delete(obj, quiet: true);
      }
    }

    protected override void DrawForeground(DrawEventArgs e)
    {
      if (_pattern is { } pattern && e.RhinoDoc.RuntimeSerialNumber == _doc.RuntimeSerialNumber &&
          e.Viewport.Id == _viewport && PreviewAnchor is { IsValid: true } anchor)
        pattern.Draw(e.Display, anchor);
    }

    public void Dispose()
    {
      Enabled = false;
      Update(null);
    }
  }

  private sealed record PlacementChange(PlacedPattern? Before, PlacedPattern After, IReadOnlyList<(Guid Id, uint Serial)> Objects);

  private readonly record struct PlacedPattern(Point3d Anchor, double Width)
  {
    internal Point3d NextAnchor(double gap) => new(Anchor.X + Width + gap, Anchor.Y, Anchor.Z);

    internal static PlacedPattern? Read(RhinoDoc doc) => Parse(doc.Strings.GetValue(SettingsSection, ProjectPlacementKey));

    internal static PlacedPattern? Parse(string? value)
    {
      if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumProjectPlacementLength)
        return null;

      try
      {
        var coordinates = System.Text.Json.JsonSerializer.Deserialize<double[]>(value);
        if (coordinates is { Length: 4 } &&
            new Point3d(coordinates[0], coordinates[1], coordinates[2]) is { IsValid: true } anchor &&
            RhinoMath.IsValidDouble(coordinates[3]) && coordinates[3] > 0)
          return new PlacedPattern(anchor, coordinates[3]);
      }
      catch (System.Text.Json.JsonException error)
      {
        Log.Write(nameof(vDiamonds), "Could not read the saved diamond placement: {0}", error.Message);
      }
      return null;
    }

    internal static void Remember(RhinoDoc doc, PlacedPattern? placement)
    {
      try
      {
        if (placement is { } saved)
        {
          doc.Strings.SetString(SettingsSection, ProjectPlacementKey,
            System.Text.Json.JsonSerializer.Serialize(new[] { saved.Anchor.X, saved.Anchor.Y, saved.Anchor.Z, saved.Width }));
        }
        else
          doc.Strings.Delete(SettingsSection, ProjectPlacementKey);
      }
      catch (Exception error)
      {
        Log.Write(nameof(vDiamonds), "Could not save the diamond placement: {0}", error.Message);
      }
    }
  }

  private readonly record struct DiamondLayout(double Width, double Height, double Columns, double Rows, double OffsetX = 0, double OffsetY = 0);

  private static DiamondLayout GetLayout(bool byBox)
  {
    if (!byBox)
      return new(_cw * _width, _ch * _height, _cw, _ch);

    if (_roundToDiamond != DiamondRoundingMode.None)
    {
      double increment = _roundToDiamond == DiamondRoundingMode.Half ? 0.5 : 1;
      double columns = DiamondCountAtLeast(_bySizeW, _width, increment);
      double rows = DiamondCountAtLeast(_bySizeH, _height, increment);
      return new(columns * _width, rows * _height, columns, rows);
    }

    double wholeColumns = Math.Max(1, Math.Floor(_bySizeW / _width));
    double wholeRows = Math.Max(1, Math.Floor(_bySizeH / _height));
    return new(_bySizeW, _bySizeH, wholeColumns, wholeRows,
      (_bySizeW - wholeColumns * _width) / 2, (_bySizeH - wholeRows * _height) / 2);
  }

  private static DiamondPattern BuildPattern(RhinoDoc doc, DiamondLayout layout, bool byBox, string? additionalText = null)
  {
    var pattern = new DiamondPattern(doc, layout, byBox);
    try
    {
      pattern.BuildLabels(doc, additionalText);
      return pattern;
    }
    catch
    {
      pattern.Dispose();
      throw;
    }
  }

  private sealed class DiamondPattern : IDisposable
  {
    private readonly DiamondLayout _layout;
    private readonly double _cellWidth = _width, _cellHeight = _height;
    private readonly List<NurbsCurve> _plot;
    private readonly PolylineCurve? _cut;
    private readonly Color _plotColor, _cutColor, _refColor;
    private readonly List<(TextEntity Text, double GapFactor)> _labels = []; // Ordered from bottom to top.

    internal DiamondPattern(RhinoDoc doc, DiamondLayout layout, bool byBox)
    {
      _layout = layout;
      _plot = BuildPlotCurves(_cellWidth, _cellHeight, layout.Columns, layout.Rows,
        layout.OffsetX, layout.OffsetY, byBox ? layout.Width : 0, byBox ? layout.Height : 0);
      if (_showBoundary)
      {
        var (width, height) = (layout.Width, layout.Height);
        _cut = new PolylineCurve(new[]
        {
          Point3d.Origin, new Point3d(width, 0, 0), new Point3d(width, height, 0),
          new Point3d(0, height, 0), Point3d.Origin
        });
      }
      _plotColor = FadeColor(LayerColor(doc, _layerPlot, PlotColor));
      _cutColor = FadeColor(LayerColor(doc, _layerCut, CutColor));
      _refColor = FadeColor(LayerColor(doc, _layerRef, RefColor));
    }

    internal void BuildLabels(RhinoDoc doc, string? additionalText)
    {
      double initialHeight = _layout.Width * InitialLabelHeightRatio;
      double detailWidth = _layout.Width * ConfiguredDetailsTextWidthFactor;
      double detailHeight = initialHeight;
      if (_showCount)
      {
        var boundary = AddRow(LabelDimensions(_layout.Width, _layout.Height), ConfiguredDetailsLineGapFactor);
        var count = AddRow(LabelDimensions(_layout.Columns, _layout.Rows), ConfiguredDetailsLineGapFactor);
        CalibrateTextHeight(detailWidth, [boundary, count]);
        detailHeight = count.TextHeight;
      }

      if (_showSize)
      {
        var size = AddRow(LabelDimensions(_cellWidth, _cellHeight), ConfiguredLabelLineGapFactor);
        CalibrateTextHeight(_layout.Width, [size]);
      }
      if (!string.IsNullOrWhiteSpace(additionalText))
      {
        var heading = AddRow(additionalText, ConfiguredLabelLineGapFactor + AdditionalLabelGapFactor);
        heading.TextHeight = detailHeight;
        CalibrateTextHeight(detailWidth, [heading], grow: false);
      }
      LayoutLabels(_layout.Width, _layout.Height, _labelInside, _labels);

      TextEntity AddRow(string text, double gapFactor)
      {
        var row = CreateLabel(doc, text, initialHeight);
        _labels.Add((row, gapFactor));
        return row;
      }
    }

    internal void Draw(DisplayPipeline display, Point3d point)
    {
      if (!point.IsValid)
        return;

      var transform = Transform.Translation(point - Point3d.Origin);
      display.PushModelTransform(transform);
      try
      {
        foreach (var curve in _plot)
          PreviewDisplay.DrawCurve(display, curve, _plotColor);
        if (_cut != null)
          PreviewDisplay.DrawCurve(display, _cut, _cutColor);
      }
      finally { display.PopModelTransform(); }

      display.PushDepthTesting(false);
      display.PushDepthWriting(false);
      try
      {
        foreach (var (text, _) in _labels)
        {
          using var row = TranslatedLabel(text, transform);
          display.DrawAnnotation(row, _refColor);
        }
      }
      finally
      {
        display.PopDepthWriting();
        display.PopDepthTesting();
      }
    }

    internal double DiamondWidth => _cellWidth;

    internal PlacementChange? Place(RhinoDoc doc, Point3d point, PlacedPattern? previous = null)
    {
      var objects = AddToDoc(doc, _plot, _cut, _labels.Select(row => row.Text), Transform.Translation(point - Point3d.Origin),
        _cellWidth, _cellHeight, _layout.Columns, _layout.Rows);
      if (objects.Length == 0)
        return null;

      var placement = new PlacedPattern(point, _layout.Width);
      PlacedPattern.Remember(doc, placement);
      return new PlacementChange(previous, placement, objects);
    }

    public void Dispose()
    {
      foreach (var curve in _plot)
        curve.Dispose();
      _cut?.Dispose();
      foreach (var (text, _) in _labels)
        text.Dispose();
    }
  }

  // ── Geometry ────────────────────────────────────────────────────────────────

  private static List<NurbsCurve> BuildPlotCurves(double width, double height, double cw, double ch,
                  double offsetX = 0.0, double offsetY = 0.0,
                  double clipW = 0.0, double clipH = 0.0)
  {
    // clipW/clipH > 0: clip lines to this full bbox (BySize mode).
    // offsetX/offsetY: shift the diamond grid origin within that bbox.
    double innerH = ch * height;
    double W = clipW > 0.0 ? clipW : cw * width;
    double H = clipH > 0.0 ? clipH : innerH;
    double s = height / width;

    int cwCeil = (int)Math.Ceiling(cw);
    int chCeil = (int)Math.Ceiling(ch);
    // Widen the loop range in BySize mode so lines reach all four bbox edges.
    int extra = clipW > 0.0 ? 2 : 0;

    var plotCurves = new List<NurbsCurve>();

    // ↗ family (slope +s): y = s*x + b_n, intercept adjusted for grid offset
    for (int n = -extra; n < cwCeil + chCeil + extra; n++)
    {
      double b        = innerH - ((n + 0.5) * height);
      double bShifted = b + offsetY - s * offsetX;
      var r = ClipLineToBbox(s, bShifted, W, H);
      if (r.HasValue)
        plotCurves.Add(new Line(r.Value.A, r.Value.B).ToNurbsCurve());
    }

    // ↘ family (slope -s): y = -s*x + c_k, intercept adjusted for grid offset
    for (int k = -chCeil - extra; k < cwCeil + extra; k++)
    {
      double c        = innerH + ((k + 0.5) * height);
      double cShifted = c + offsetY + s * offsetX;
      var r = ClipLineToBbox(-s, cShifted, W, H);
      if (r.HasValue)
        plotCurves.Add(new Line(r.Value.A, r.Value.B).ToNurbsCurve());
    }

    return plotCurves;
  }

  private static (Point3d A, Point3d B)? ClipLineToBbox(double slope, double intercept, double W, double H)
  {
    const double tol = 1e-9;
    var pts = new List<Point3d>();

    // x = 0
    double y = intercept;
    if (y >= -tol && y <= H + tol)
      pts.Add(new Point3d(0.0, Math.Max(0.0, Math.Min(H, y)), 0.0));

    // x = W
    y = (slope * W) + intercept;
    if (y >= -tol && y <= H + tol)
      pts.Add(new Point3d(W, Math.Max(0.0, Math.Min(H, y)), 0.0));

    if (Math.Abs(slope) > tol)
    {
      // y = 0 (strict interior in x)
      double x = -intercept / slope;
      if (x > tol && x < W - tol)
        pts.Add(new Point3d(x, 0.0, 0.0));

      // y = H (strict interior in x)
      x = (H - intercept) / slope;
      if (x > tol && x < W - tol)
        pts.Add(new Point3d(x, H, 0.0));
    }

    var unique = new List<Point3d>();
    foreach (var p in pts)
    {
      if (!unique.Exists(u => p.DistanceTo(u) < 1e-6))
        unique.Add(p);
    }

    if (unique.Count < 2 || unique[0].DistanceTo(unique[1]) < 1e-6)
      return null;

    return (unique[0], unique[1]);
  }

  private static string LabelDimensions(double width, double height) =>
    $"{FormatLabelNumber(width)} x {FormatLabelNumber(height)}";

  private static TextEntity CreateLabel(RhinoDoc doc, string content, double textHeight)
  {
    var style = doc.DimStyles.Current;
    var text = new TextEntity
    {
      Plane = Plane.WorldXY,
      ParentDimensionStyle = style,
      DimensionStyleId = style.Id,
      PlainText = content,
      TextOrientation = TextOrientation.InPlane,
      DrawForward = false
    };
    if (!AnnotationTextTransform.ApplyFixedDisplayTextHeight(
          doc, text, doc.Views.ActiveView?.ActiveViewport, textHeight, LabelDisplayScale) ||
        !SetCenteredAlignment(text, style))
    {
      text.Dispose();
      throw new InvalidOperationException("Could not set the diamond label size and alignment.");
    }
    return text;
  }

  private static bool SetCenteredAlignment(TextEntity text, DimensionStyle parent)
  {
    text.ParentDimensionStyle = parent;
    using var style = text.GetDimensionStyle(parent);
    if (style == null)
      return false;

    style.TextHorizontalAlignment = TextHorizontalAlignment.Center;
    style.TextVerticalAlignment = TextVerticalAlignment.Middle;
    style.SetFieldOverride(DimensionStyle.Field.TextHorizontalAlignment);
    style.SetFieldOverride(DimensionStyle.Field.TextVerticalAlignment);
    return text.SetOverrideDimStyle(style);
  }

  private static void UpdateExistingOutput(RhinoDoc doc)
  {
    int cutLayer = doc.Layers.FindByFullPath(_layerCut, -1);
    foreach (var obj in doc.Objects.GetObjectList(ObjectType.Annotation | ObjectType.Curve).ToArray())
    {
      var attributes = obj.Attributes;
      if (obj.IsDeleted || obj.IsLocked || obj.IsReference || attributes.IsInstanceDefinitionObject)
        continue;

      var label = attributes.GetUserString(LabelExportKey) == "true" ? obj.Geometry as TextEntity : null;
      bool markedBoundary = attributes.GetUserString(BoundaryKey) == "true";
      bool legacyBoundary = !markedBoundary && attributes.LayerIndex == cutLayer &&
        IsLegacyBoundary(doc, obj, cutLayer);
      int order = label != null ? LabelDisplayOrder : markedBoundary || legacyBoundary ? BoundaryDisplayOrder : 0;
      if (order == 0)
        continue;

      var id = obj.Id;
      using var front = attributes.DisplayOrder < order || legacyBoundary ? attributes.Duplicate() : null;
      if (label is { TextHorizontalAlignment: TextHorizontalAlignment.Left, TextVerticalAlignment: TextVerticalAlignment.Bottom })
        CenterExistingLabel(doc, id, label);
      if (front != null)
      {
        front.DisplayOrder = Math.Max(front.DisplayOrder, order);
        if (legacyBoundary)
          front.SetUserString(BoundaryKey, "true");
        if (!doc.Objects.ModifyAttributes(id, front, quiet: true))
          Log.Write(nameof(vDiamonds), "Could not bring diamond output {0} forward.", id);
      }
    }
  }

  private static bool IsLegacyBoundary(RhinoDoc doc, RhinoObject obj, int cutLayer)
  {
    bool IsRectangle(RhinoObject candidate)
    {
      if (candidate.IsDeleted || candidate.Attributes.LayerIndex != cutLayer ||
          candidate.Geometry is not PolylineCurve { IsClosed: true, PointCount: 5 } curve ||
          !curve.TryGetPolyline(out var points))
        return false;
      var rectangle = Rectangle3d.CreateFromPolyline(points, out double deviation, out double angleDeviation);
      return rectangle.IsValid && deviation <= doc.ModelAbsoluteTolerance &&
        Math.Abs(angleDeviation) <= doc.ModelAngleToleranceRadians;
    }

    if (!IsRectangle(obj))
      return false;

    foreach (int group in obj.Attributes.GetGroupList() ?? [])
      if (IsDiamondGroup(doc.Groups[group]) && doc.Groups.GroupMembers(group).Where(IsRectangle).Take(2).Count() == 1)
        return true;
    return false;
  }

  private static void CenterExistingLabel(RhinoDoc doc, Guid id, TextEntity source)
  {
    using var copy = (TextEntity)source.Duplicate();
    var parent = doc.DimStyles.FindId(copy.DimensionStyleId) ?? doc.DimStyles.Current;
    copy.ParentDimensionStyle = parent;
    var plane = copy.Plane;
    var previous = copy.GetBoundingBox(plane);
    if (!previous.IsValid || !SetCenteredAlignment(copy, parent))
      return;

    var centered = copy.GetBoundingBox(plane);
    if (!centered.IsValid)
      return;

    // Offset in the original text plane so the visible label stays where it was.
    plane.Origin = plane.PointAt(previous.Center.X - centered.Center.X, previous.Center.Y - centered.Center.Y);
    copy.Plane = plane;
    if (!doc.Objects.Replace(id, copy))
      Log.Write(nameof(vDiamonds), "Could not update the alignment of diamond label {0}.", id);
  }

  private static BoundingBox LabelInkBounds(TextEntity text)
  {
    var layout = text.GetBoundingBox(Plane.WorldXY);
    if (!layout.IsValid)
      return layout;

    var outline = AnnotationTextTransform.TextBounds(text);
    if (!outline.IsValid)
      return layout;

    // Outlines measure the ink without annotation padding. Use the native annotation center
    // because the outline API can omit the text justification offset.
    var center = layout.Center;
    var half = new Vector3d(Math.Min(layout.Diagonal.X, outline.Diagonal.X) * 0.5,
      Math.Min(layout.Diagonal.Y, outline.Diagonal.Y) * 0.5, layout.Diagonal.Z * 0.5);
    return new BoundingBox(center - half, center + half);
  }

  private static void CalibrateTextHeight(double targetWidth, IReadOnlyList<TextEntity> labels, bool grow = true)
  {
    var widest = 0.0;
    foreach (var label in labels)
    {
      var ink = LabelInkBounds(label);
      if (ink.IsValid)
        widest = Math.Max(widest, ink.Max.X - ink.Min.X);
    }

    if (widest <= RhinoMath.ZeroTolerance || (!grow && widest <= targetWidth))
      return;

    foreach (var label in labels)
      label.TextHeight *= targetWidth / widest;
  }

  private static void LayoutLabels(
    double width, double height, LabelInsideMode mode, IReadOnlyList<(TextEntity Text, double GapFactor)> rows)
  {
    var centerX = width * 0.5;
    var bounds = StackLabelRows(centerX, mode == LabelInsideMode.No ? height + LabelGap : 0, rows);
    if (mode == LabelInsideMode.No || !bounds.IsValid)
      return;

    var stackWidth = bounds.Max.X - bounds.Min.X;
    var stackHeight = bounds.Max.Y - bounds.Min.Y;
    var padding = ConfiguredInsideLabelPaddingFraction;
    var availableWidth = width * (1 - 2 * padding);
    var availableHeight = height * (1 - 2 * padding);
    if (stackWidth <= RhinoMath.ZeroTolerance || stackHeight <= RhinoMath.ZeroTolerance ||
        availableWidth <= RhinoMath.ZeroTolerance || availableHeight <= RhinoMath.ZeroTolerance)
      return;

    var scale = Math.Min(availableWidth / stackWidth, availableHeight / stackHeight);
    foreach (var (row, _) in rows)
      row.TextHeight *= scale;

    var fitted = StackLabelRows(centerX, 0, rows);
    if (!fitted.IsValid)
      return;

    var offsetY = mode == LabelInsideMode.FitAll
      ? height * 0.5 - fitted.Center.Y
      : height * padding - fitted.Min.Y;
    foreach (var (row, _) in rows)
    {
      var plane = row.Plane;
      plane.Origin += Vector3d.YAxis * offsetY;
      row.Plane = plane;
    }
  }

  private static BoundingBox StackLabelRows(
    double centerX, double bottomY, IReadOnlyList<(TextEntity Text, double GapFactor)> rows)
  {
    var stack = BoundingBox.Empty;
    foreach (var (row, gapFactor) in rows)
    {
      row.Plane = Plane.WorldXY;
      var ink = LabelInkBounds(row);
      if (!ink.IsValid)
        continue;

      var rowHeight = ink.Max.Y - ink.Min.Y;
      var rowBottom = stack.IsValid ? stack.Max.Y + rowHeight * gapFactor : bottomY;
      var origin = new Point3d(centerX - ink.Center.X, rowBottom - ink.Min.Y, 0);
      row.Plane = new Plane(origin, Vector3d.XAxis, Vector3d.YAxis);
      var shift = origin - Point3d.Origin;
      stack.Union(new BoundingBox(ink.Min + shift, ink.Max + shift));
    }
    return stack;
  }

  private static (Guid Id, uint Serial)[] AddToDoc(
    RhinoDoc doc,
    List<NurbsCurve> plotCurves,
    PolylineCurve? cutCurve,
    IEnumerable<TextEntity> labels,
    Transform xform,
    double width, double height, double cw, double ch)
  {
    var plotAttr = new ObjectAttributes { LayerIndex = EnsureLayer(doc, _layerPlot, PlotColor) };
    var cutAttr  = new ObjectAttributes { LayerIndex = EnsureLayer(doc, _layerCut, CutColor), DisplayOrder = BoundaryDisplayOrder };
    cutAttr.SetUserString(BoundaryKey, "true");
    var refAttr  = new ObjectAttributes { LayerIndex = EnsureLayer(doc, _layerRef, RefColor), DisplayOrder = LabelDisplayOrder };
    refAttr.SetUserString(LabelExportKey, "true");

    var addedIds = new List<Guid>();

    foreach (var crv in plotCurves)
    {
      var c = crv.DuplicateCurve();
      c.Transform(xform);
      var id = doc.Objects.AddCurve(c, plotAttr);
      if (id != Guid.Empty) addedIds.Add(id);
    }

    if (cutCurve != null)
    {
      var cut = cutCurve.DuplicateCurve();
      cut.Transform(xform);
      var cutId = doc.Objects.AddCurve(cut, cutAttr);
      if (cutId != Guid.Empty) addedIds.Add(cutId);
    }

    foreach (var text in labels)
    {
      using var copy = TranslatedLabel(text, xform);
      var textId = doc.Objects.AddText(copy, refAttr);
      if (textId != Guid.Empty)
        addedIds.Add(textId);
    }

    if (addedIds.Count > 1)
    {
      var shortId   = Guid.NewGuid().ToString()[..8];
      var groupName = $"Diamonds_{FmtFrac(width)}x{FmtFrac(height)}_({FmtFrac(cw)}x{FmtFrac(ch)})_{shortId}";
      var groupIdx  = doc.Groups.Add(groupName);
      foreach (var id in addedIds)
      {
        var obj = doc.Objects.FindId(id);
        if (obj == null) continue;
        var a = obj.Attributes.Duplicate();
        a.AddToGroup(groupIdx);
        doc.Objects.ModifyAttributes(id, a, false);
      }
    }

    return addedIds.Select(doc.Objects.FindId).OfType<RhinoObject>()
      .Select(obj => (obj.Id, obj.RuntimeSerialNumber)).ToArray();
  }

  private static TextEntity TranslatedLabel(TextEntity source, Transform translation)
  {
    var copy = (TextEntity)source.Duplicate();
    var plane = copy.Plane;
    plane.Origin = translation * plane.Origin;
    copy.Plane = plane;
    return copy;
  }

  internal static bool IsExportLabel(RhinoDoc doc, RhinoObject obj)
  {
    if (obj.Geometry is not TextEntity)
      return false;

    var attributes = obj.Attributes;
    if (attributes.GetUserString(LabelExportKey) == "true")
      return true;

    foreach (int index in attributes.GetGroupList() ?? [])
      if (IsDiamondGroup(doc.Groups[index]))
        return true;

    // Older nested copies keep a link to their original part group.
    return attributes.GetUserString(PartGroupData.SourceSettingsKey) is { } key &&
      key.StartsWith("group-", StringComparison.Ordinal) && Guid.TryParse(key[6..], out var groupId) &&
      IsDiamondGroup(doc.Groups.FindId(groupId));
  }

  private static bool IsDiamondGroup(Group? group) =>
    group is { IsDeleted: false, Name: { } name } &&
    System.Text.RegularExpressions.Regex.IsMatch(name,
      @"^Diamonds_[^_]+x[^_]+_\([^_]+x[^_]+\)_[0-9a-f]{8}$",
      System.Text.RegularExpressions.RegexOptions.IgnoreCase);

  // ── Settings ─────────────────────────────────────────────────────────────

  private static void LoadSettings()
  {
    (_width, _height, _cw, _ch, _showBoundary, _showSize, _showCount, _labelInside, _bySizeW, _bySizeH, _roundToDiamond, _layerPlot, _layerCut, _layerRef) = ToolsOptionStore.Read(SettingsSection, section =>
    {
      var w   = _width;
      var h   = _height;
      var cw  = _cw;
      var ch  = _ch;
      var sb  = _showBoundary;
      var ss  = _showSize;
      var sc  = _showCount;
      var labelInside = _labelInside;
      var bsW = _bySizeW;
      var bsH = _bySizeH;
      var roundToDiamond = _roundToDiamond;
      var lp  = _layerPlot;
      var lc  = _layerCut;
      var lr  = _layerRef;

      if (ToolsOptionStore.TryGetDouble(section, WidthKey,       out var pw)  && pw  > 0.0) w   = pw;
      if (ToolsOptionStore.TryGetDouble(section, HeightKey,      out var ph)  && ph  > 0.0) h   = ph;
      if (ToolsOptionStore.TryGetDouble(section, CountWidthKey,  out var pcw) && pcw >= 1.0) cw  = pcw;
      if (ToolsOptionStore.TryGetDouble(section, CountHeightKey, out var pch) && pch >= 1.0) ch  = pch;
      if (ToolsOptionStore.TryGetBool(section, ShowBoundaryKey, out var psb)) sb  = psb;
      if (ToolsOptionStore.TryGetBool(section, ShowSizeKey,     out var pss)) ss  = pss;
      if (ToolsOptionStore.TryGetBool(section, ShowCountKey,    out var psc)) sc  = psc;
      if (ToolsOptionStore.TryGetString(section, LabelInsideKey, out var pli) &&
          Enum.TryParse(pli, true, out LabelInsideMode parsedLabelInside))
      {
        labelInside = parsedLabelInside;
      }
      else if (ToolsOptionStore.TryGetBool(section, LabelInsideKey, out var legacyLabelInside))
      {
        labelInside = legacyLabelInside
          ? LabelInsideMode.FitAll
          : LabelInsideMode.No;
      }
      if (ToolsOptionStore.TryGetDouble(section, BySizeWKey,    out var pbsW) && pbsW > 0.0) bsW = pbsW;
      if (ToolsOptionStore.TryGetDouble(section, BySizeHKey,    out var pbsH) && pbsH > 0.0) bsH = pbsH;
      if (ToolsOptionStore.TryGetString(section, RoundToDiamondKey, out var prtd) &&
          Enum.TryParse(prtd, true, out DiamondRoundingMode parsedRounding))
      {
        roundToDiamond = parsedRounding;
      }
      else if (ToolsOptionStore.TryGetBool(section, RoundToDiamondKey, out var legacyRounding))
      {
        roundToDiamond = legacyRounding
          ? DiamondRoundingMode.Full
          : DiamondRoundingMode.None;
      }
      if (ToolsOptionStore.TryGetString(section, LayerPlotKey,  out var plp) && !string.IsNullOrWhiteSpace(plp)) lp = plp;
      if (ToolsOptionStore.TryGetString(section, LayerCutKey,   out var plc) && !string.IsNullOrWhiteSpace(plc)) lc = plc;
      if (ToolsOptionStore.TryGetString(section, LayerRefKey,   out var plr) && !string.IsNullOrWhiteSpace(plr)) lr = plr;

      return (w, h, cw, ch, sb, ss, sc, labelInside, bsW, bsH, roundToDiamond, lp, lc, lr);
    });
  }

  private static void SaveSettings(EtoRectangle? windowBounds = null, bool? boxMode = null) =>
    ToolsOptionStore.Update(SettingsSection, section =>
    {
      if (boxMode.HasValue)
        section[GuiBoxModeKey] = boxMode.Value;
      if (windowBounds is { Width: > 0, Height: > 0 } bounds)
        section[GuiBoundsKey] = FormattableString.Invariant($"{bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}");
      section[WidthKey]        = _width;
      section[HeightKey]       = _height;
      section[CountWidthKey]   = _cw;
      section[CountHeightKey]  = _ch;
      section[ShowBoundaryKey] = _showBoundary;
      section[ShowSizeKey]     = _showSize;
      section[ShowCountKey]    = _showCount;
      section[LabelInsideKey]  = _labelInside.ToString();
      section[BySizeWKey]      = _bySizeW;
      section[BySizeHKey]      = _bySizeH;
      section[RoundToDiamondKey] = _roundToDiamond.ToString();
      section[LayerPlotKey]    = _layerPlot;
      section[LayerCutKey]     = _layerCut;
      section[LayerRefKey]     = _layerRef;
    });

  // ── Helpers ──────────────────────────────────────────────────────────────

  private static int EnsureLayer(RhinoDoc doc, string name, Color createColor)
  {
    var idx = doc.Layers.FindByFullPath(name, -1);
    if (idx >= 0) return idx;
    var layer = new Layer { Name = name, Color = createColor };
    var added = doc.Layers.Add(layer);
    return added >= 0 ? added : doc.Layers.CurrentLayerIndex;
  }

  private static Color LayerColor(RhinoDoc doc, string name, Color fallback)
  {
    var idx = doc.Layers.FindByFullPath(name, -1);
    return idx >= 0 ? doc.Layers[idx].Color : fallback;
  }

  private static Color FadeColor(Color c) =>
    Color.FromArgb((c.R + 255) / 2, (c.G + 255) / 2, (c.B + 255) / 2);

  private static double? GetDoubleSubprompt(string prompt, double current)
  {
    var gs = new GetString();
    gs.SetCommandPrompt($"{prompt} ({FmtFrac(current)})");
    gs.AcceptNothing(true);
    var res = gs.Get();
    if (res == GetResult.Nothing) return current;
    if (res == GetResult.String)
    {
      var raw = gs.StringResult().Trim();
      if (string.IsNullOrEmpty(raw)) return current;
      var v = ParseFrac(raw);
      return v.HasValue ? v.Value : current;
    }
    return null;
  }

  private static (double A, double B, DiamondRoundingMode RoundToDiamond)? GetBySizeSubprompt(
    string prompt,
    double curA,
    double curB,
    DiamondRoundingMode roundToDiamond)
  {
    while (true)
    {
      var gs = new GetString();
      gs.SetCommandPrompt($"{prompt} ({FmtFrac(curA)} x {FmtFrac(curB)})");
      gs.AcceptNothing(true);
      var roundOption = gs.AddOptionList(
        "RoundToDiamond",
        RoundToDiamondNames,
        (int)roundToDiamond);
      var res = gs.Get();
      if (res == GetResult.Nothing)
        return (curA, curB, roundToDiamond);
      if (res == GetResult.Option && gs.Option()?.Index == roundOption)
      {
        var selectedIndex = gs.Option()?.CurrentListOptionIndex ?? (int)roundToDiamond;
        selectedIndex = Math.Max(
          0,
          Math.Min(RoundToDiamondNames.Length - 1, selectedIndex));
        roundToDiamond = (DiamondRoundingMode)selectedIndex;
        continue;
      }
      if (res == GetResult.String)
      {
        var raw = gs.StringResult().Trim();
        if (string.IsNullOrEmpty(raw))
          return (curA, curB, roundToDiamond);
        var xi = raw.IndexOf('x', StringComparison.OrdinalIgnoreCase);
        if (xi > 0)
        {
          var a = ParseFrac(raw[..xi]);
          var b = ParseFrac(raw[(xi + 1)..]);
          if (a.HasValue && b.HasValue && a.Value > 0.0 && b.Value > 0.0)
            return (a.Value, b.Value, roundToDiamond);
        }
        var single = ParseFrac(raw);
        if (single.HasValue)
        {
          if (single.Value <= 0.0)
            return (0.0, 0.0, roundToDiamond);  // 0 = deactivate signal
          return (single.Value, curB, roundToDiamond);
        }
        return (curA, curB, roundToDiamond);
      }
      return null;
    }
  }

  private static double DiamondCountAtLeast(
    double minimumBoundarySize,
    double diamondSize,
    double countIncrement)
  {
    var incrementUnits =
      minimumBoundarySize / (diamondSize * countIncrement);
    var count = Math.Max(
      countIncrement,
      Math.Ceiling(incrementUnits - ConfiguredRoundUpRatioTolerance) * countIncrement);

    while (count * diamondSize < minimumBoundarySize - RhinoMath.ZeroTolerance)
      count += countIncrement;

    return count;
  }

  /// <summary>
  /// Parses decimal, fraction (N+P/Q or N-P/Q or P/Q), or plain integer.
  /// Returns null if input cannot be parsed.
  /// </summary>
  private static double? ParseFrac(string s)
  {
    s = NestTableMeasurements.PlainFractions(s).Trim();
    if (string.IsNullOrEmpty(s)) return null;

    // Plain decimal / integer
    if (double.TryParse(s, System.Globalization.NumberStyles.Float,
          System.Globalization.CultureInfo.InvariantCulture, out var d))
      return d;

    // Mixed number separators: a space, plus, or dash after the whole number.
    int sep = s.IndexOfAny([' ', '+', '-'], 1);
    if (sep > 0)
    {
      var sl = s.IndexOf('/', sep + 1);
      if (sl > sep + 1 &&
          double.TryParse(s[..sep], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var whole) &&
          double.TryParse(s[(sep + 1)..sl], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var num) &&
          double.TryParse(s[(sl + 1)..], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var den) &&
          den != 0)
        return whole + num / den;
    }

    // Pure fraction P/Q
    var psl = s.IndexOf('/');
    if (psl > 0 &&
        double.TryParse(s[..psl], System.Globalization.NumberStyles.Float,
          System.Globalization.CultureInfo.InvariantCulture, out var pn) &&
        double.TryParse(s[(psl + 1)..], System.Globalization.NumberStyles.Float,
          System.Globalization.CultureInfo.InvariantCulture, out var pd) &&
        pd != 0)
      return pn / pd;

    return null;
  }


  private static (int Whole, int Num, int Den) ToFraction(double v, int den = 16)
  {
    int whole = (int)v;
    int num   = (int)Math.Round((v - whole) * den);
    if (num >= den) { whole++; num = 0; }
    if (num == 0) return (whole, 0, 1);
    int a = num, b = den;
    while (b != 0) { int t = b; b = a % b; a = t; }
    return (whole, num / a, den / a);
  }

  private static string FmtFrac(double v)
  {
    var (whole, num, den) = ToFraction(v);
    return num == 0 ? whole.ToString() : $"{whole}+{num}/{den}";
  }

  private static string FormatLabelNumber(double value)
  {
    var (whole, numerator, denominator) = ToFraction(value);
    if (numerator == 0)
      return whole.ToString(System.Globalization.CultureInfo.InvariantCulture);

    var fraction = FormattableString.Invariant($"{numerator}/{denominator}");
    var mixed = whole == 0 ? fraction : FormattableString.Invariant($"{whole} {fraction}");
    return NestTableMeasurements.CompactFraction(mixed);
  }

  private static string FmtOpt(double v)
  {
    var (whole, num, den) = ToFraction(v);
    return num == 0 ? whole.ToString() : $"{whole}-{num}/{den}";
  }
}
