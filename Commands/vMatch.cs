namespace vTools.Commands
{
  using System;
  using System.Collections.Generic;
  using System.Drawing;
  using System.Globalization;
  using System.Linq;
  using Rhino;
  using Rhino.Commands;
  using Rhino.DocObjects;
  using Rhino.Display;
  using Rhino.Geometry;
  using Rhino.Input;
  using Rhino.Input.Custom;

  /// <summary>
  /// vMatch — click near an edge mate dot on a flat unrolled part;
  /// the neighbour part is moved and rotated so its mating edge aligns
  /// with the selected edge at the specified gap distance.
  /// Auto sub-mode assembles a whole selection via BFS (with optional
  /// StartFrom / RandNext controls).
  /// </summary>
  public sealed partial class vMatch : vToolsCommand
  {
    // Option defaults
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.DefaultDistance", "Separation in model units; zero or greater.", OptionKeys = "distance")] private const double DefaultDistance = 2.0; // Separation in model units; zero or greater.

    private static readonly double ConfiguredDefaultDistance = global::vTools.CommandDefaults.Get("vMatch", "vTools.Commands.vMatch.DefaultDistance", DefaultDistance); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.DefaultStartFrom", "Random chooses the first part; Pick requests a stationary center part and alternates outward sides.", OptionKeys = "startFrom")] private const AutoStartMode DefaultStartFrom = AutoStartMode.Pick; // Random chooses the first part; Pick requests a stationary center part and alternates outward sides.

    private static readonly AutoStartMode ConfiguredDefaultStartFrom = global::vTools.CommandDefaults.Get("vMatch", "vTools.Commands.vMatch.DefaultStartFrom", DefaultStartFrom); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandChoicesAttribute("vMatch", "startFrom", false, "Random", "Pick")] private static readonly string[] StartFromNames = global::vTools.CommandChoices.Values(typeof(global::vTools.Commands.vMatch), nameof(StartFromNames)); // Auto start modes in AutoStartMode enum order.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.DefaultCenteredSide", "Initial preferred root-axis side; +1 then -1 alternate after successful placements.")] private const int DefaultCenteredSide = 1; // Initial preferred root-axis side; +1 then -1 alternate after successful placements.

    private static readonly int ConfiguredDefaultCenteredSide = global::vTools.CommandDefaults.Get("vMatch", "vTools.Commands.vMatch.DefaultCenteredSide", DefaultCenteredSide); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.CenteredAxisTolerance", "Model-unit threshold for treating root mate-dot positions as coincident.")] private const double CenteredAxisTolerance = 1e-10; // Model-unit threshold for treating root mate-dot positions as coincident.

    private static readonly double ConfiguredCenteredAxisTolerance = global::vTools.CommandDefaults.Get("vMatch", "vTools.Commands.vMatch.CenteredAxisTolerance", CenteredAxisTolerance); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.DefaultRandNext", "In Random start mode, true randomizes subsequent parts and false is deterministic; Pick always alternates deterministically.", OptionKeys = "randNext")] private const bool DefaultRandNext = true; // In Random start mode, true randomizes subsequent parts and false is deterministic; Pick always alternates deterministically.

    private static readonly bool ConfiguredDefaultRandNext = global::vTools.CommandDefaults.Get("vMatch", "vTools.Commands.vMatch.DefaultRandNext", DefaultRandNext); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.AutoLiveRefreshMilliseconds", "Minimum milliseconds between automatic-match highlight/display updates; final results always refresh.")] private const int AutoLiveRefreshMilliseconds = 150; // Minimum milliseconds between automatic-match highlight/display updates; final results always refresh.

    private static readonly int ConfiguredAutoLiveRefreshMilliseconds = global::vTools.CommandDefaults.Get("vMatch", "vTools.Commands.vMatch.AutoLiveRefreshMilliseconds", AutoLiveRefreshMilliseconds); // Resolved once from advanced defaults; restart Rhino after changes.
    [CommandHighlightDefault("vMatch","vTools.Commands.vMatch.MiddlePartStyle","Middle part","#FFFF00FF","#FF8B008B","#FFFFFFFF",0.55)]
    private static readonly PreviewDisplay.ObjectHighlightStyle MiddlePartStyle = CommandDefaults.Highlight("vMatch","vTools.Commands.vMatch.MiddlePartStyle",new( // Magenta body/dark outline and 0-1 transparency distinguish the fixed middle from selection and cyan matching.
      Color.Magenta,Color.DarkMagenta,Color.White,0.45));

    // ── Constants shared with vUnrollSrf / MultiUnroll2.py ────────────────
    internal const string EdgeMateName        = "MultiUnroll_EdgeMate"; // Object name assigned to generated matching edge dots.
    internal const string EdgeMateIdKey       = "MultiUnrollEdgeMateId"; // User-data key for the shared match identifier.
    internal const string EdgePartNumKey      = "MultiUnrollPartNumber"; // User-data key for the dot's owning part number.
    internal const string EdgeMatePartNumKey  = "MultiUnrollMatePartNumber"; // User-data key for the mating part number.
    internal const string EdgeMateReversedKey = "MultiUnrollMateReversed"; // User-data key for matching-edge direction reversal.

    // ── Persistent settings ───────────────────────────────────────────────
    private const string SectionName   = "vMatch";
    private const string KeyDist       = "distance";
    private const string KeyRandStart  = "randStart";
    private const string KeyStartFrom = "startFrom";
    private const string KeyRandNext   = "randNext";

    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.EdgeHoverRadiusPixels", "Maximum edge hover distance in display pixels; greater than zero.")] private const double EdgeHoverRadiusPixels = 12.0; // Maximum edge hover distance in display pixels; greater than zero.

    private static readonly double ConfiguredEdgeHoverRadiusPixels = global::vTools.CommandDefaults.Get("vMatch", "vTools.Commands.vMatch.EdgeHoverRadiusPixels", EdgeHoverRadiusPixels); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.CursorReleaseRadiusPixels", "Cursor travel in display pixels required before re-enabling edge snap after a match; zero or greater.")] private const double CursorReleaseRadiusPixels = 12.0; // Cursor travel in display pixels required before re-enabling edge snap after a match; zero or greater.

    private static readonly double ConfiguredCursorReleaseRadiusPixels = global::vTools.CommandDefaults.Get("vMatch", "vTools.Commands.vMatch.CursorReleaseRadiusPixels", CursorReleaseRadiusPixels); // Resolved once from advanced defaults; restart Rhino after changes.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.SourceEdgeHighlightColor", "Hovered source-edge highlight color.", "#FFFFA500")] private static readonly Color SourceEdgeHighlightColor = global::vTools.CommandDefaults.GetColor("vMatch", "vTools.Commands.vMatch.SourceEdgeHighlightColor", Color.Orange); // Hovered source-edge highlight color.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.SourceDotHighlightColor", "Chosen source-dot highlight color.", "#FFFFD700")] private static readonly Color SourceDotHighlightColor = global::vTools.CommandDefaults.GetColor("vMatch", "vTools.Commands.vMatch.SourceDotHighlightColor", Color.Gold); // Chosen source-dot highlight color.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.MateDotHighlightColor", "Matching destination-dot highlight color.", "#FFFF00FF")] private static readonly Color MateDotHighlightColor = global::vTools.CommandDefaults.GetColor("vMatch", "vTools.Commands.vMatch.MateDotHighlightColor", Color.Magenta); // Matching destination-dot highlight color.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.vMatch.MatePartHighlightColor", "Matching destination-part highlight color.", "#FF00FFFF")] private static readonly Color MatePartHighlightColor = global::vTools.CommandDefaults.GetColor("vMatch", "vTools.Commands.vMatch.MatePartHighlightColor", Color.Cyan); // Matching destination-part highlight color.

    private static double _distance   = ConfiguredDefaultDistance;
    private static AutoStartMode _startFrom = ConfiguredDefaultStartFrom;
    private static bool   _randNext   = ConfiguredDefaultRandNext;

    private static readonly Random _rng = new Random();
    private enum AutoStartMode { Random,Pick }

    public override string EnglishName => "vMatch";

    // ── Dot record ─────────────────────────────────────────────────────────
    private sealed class Dot
    {
      public Guid    Id       { get; set; }
      public Point3d Position { get; set; }
      public string  MateId   { get; }
      public string  PartNum  { get; }
      public Dot(Guid id, Point3d pos, string mateId, string partNum)
      { Id = id; Position = pos; MateId = mateId; PartNum = partNum; }
    }

    private sealed class MateEdge
    {
      public int GroupIndex { get; }
      public Curve Curve { get; }
      public Point3d[] Samples { get; }
      public List<Dot> Dots { get; } = new List<Dot>();

      public MateEdge(int groupIndex, Curve curve)
      {
        GroupIndex = groupIndex;
        Curve = curve;
        Samples = CurveScreenSamples(curve);
      }
    }

    private sealed class MatchMove
    {
      public List<Guid> ObjectIds { get; set; }
      public Transform Forward { get; }
      public Transform Reverse { get; }

      public MatchMove(IEnumerable<Guid> objectIds, Transform forward, Transform reverse)
      {
        ObjectIds = objectIds.ToList();
        Forward = forward;
        Reverse = reverse;
      }
    }

    private sealed class MatchHistoryRequest
    {
      public bool Redo { get; }
      public MatchHistoryRequest(bool redo) { Redo = redo; }
    }

    private sealed class MateEdgePicker : GetPoint
    {
      private readonly RhinoDoc _doc;
      private readonly IReadOnlyList<Dot> _dots;
      private readonly IReadOnlyList<MateEdge> _edges;
      private readonly System.Drawing.Point? _releasePoint;
      private MateEdge? _activeEdge;
      private bool _waitingForCursorRelease;

      public MateEdgePicker(
        RhinoDoc doc,
        IReadOnlyList<Dot> dots,
        IReadOnlyList<MateEdge> edges,
        System.Drawing.Point? releasePoint)
      {
        _doc = doc;
        _dots = dots;
        _edges = edges;
        _releasePoint = releasePoint;
        _waitingForCursorRelease = releasePoint.HasValue;
        PermitObjectSnap(false);
        EnableObjectSnapCursors(false);
        PermitOrthoSnap(false);
        PermitTabMode(false);
      }

      public Dot? SourceDot { get; private set; }
      public Dot? MateDot { get; private set; }
      public System.Drawing.Point LastWindowPoint { get; private set; }
      public bool HasWindowPoint { get; private set; }

      public void ReleaseSnap()
      {
        ClearConstraints();
        ClearSnapPoints();
        _activeEdge = null;
        SourceDot = null;
        MateDot = null;
      }

      protected override void OnMouseMove(GetPointMouseEventArgs e)
      {
        LastWindowPoint = e.WindowPoint;
        HasWindowPoint = true;

        if (_waitingForCursorRelease && _releasePoint.HasValue)
        {
          double dx = e.WindowPoint.X - _releasePoint.Value.X;
          double dy = e.WindowPoint.Y - _releasePoint.Value.Y;
          if ((dx * dx) + (dy * dy) <= ConfiguredCursorReleaseRadiusPixels * ConfiguredCursorReleaseRadiusPixels)
          {
            ReleaseSnap();
            base.OnMouseMove(e);
            return;
          }

          _waitingForCursorRelease = false;
        }

        var nextEdge = FindHoveredEdge(
          _edges, e.Viewport, e.WindowPoint.X, e.WindowPoint.Y, out var edgePoint);

        if (!ReferenceEquals(nextEdge, _activeEdge))
        {
          ClearConstraints();
          _activeEdge = nextEdge;
          if (_activeEdge != null)
            Constrain(_activeEdge.Curve, true);
        }

        SourceDot = _activeEdge?.Dots
          .OrderBy(dot => dot.Position.DistanceToSquared(edgePoint))
          .FirstOrDefault();
        MateDot = SourceDot == null
          ? null
          : FindClosestMate(_doc, _dots, SourceDot);

        if (MateDot == null)
          SourceDot = null;

        base.OnMouseMove(e);
      }

      protected override void OnDynamicDraw(GetPointDrawEventArgs e)
      {
        if (_activeEdge != null && SourceDot != null && MateDot != null)
        {
          DrawMateHighlight(_doc, e.Display, MateDot);
          PreviewDisplay.DrawCurve(e.Display, _activeEdge.Curve, SourceEdgeHighlightColor, 2);
          DrawDotHighlight(_doc, e.Display, SourceDot, SourceDotHighlightColor);
        }

        base.OnDynamicDraw(e);
      }
    }

    // ── Entry point ────────────────────────────────────────────────────────
    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      LoadSettings();
      var initialAutoSelection = SelectedAutoPartIds(doc);

      var dots = ScanDots(doc);
      if (dots.Count == 0)
      {
        RhinoApp.WriteLine("vMatch: no edge mate dots found — run vUnrollSrf with EdgeDots=On first");
        return Result.Nothing;
      }

      var undoMoves = new Stack<MatchMove>();
      var redoMoves = new Stack<MatchMove>();
      var mateEdges = BuildMateEdges(doc, dots);
      using var overlapPreview = new MatchOverlapPreview(doc);
      using var shortcutSession = new LocalUndoRedoShortcutSession(
        "vMatch",
        redo => new MatchHistoryRequest(redo));
      System.Drawing.Point? cursorReleasePoint = null;
      while (true)
      {
          using var gp = new MateEdgePicker(doc, dots, mateEdges, cursorReleasePoint);
          gp.EnableTransparentCommands(true);
          gp.SetCommandPrompt("Click a highlighted edge to match its part");
          int idxDist = gp.AddOption("Distance", $"{_distance:G}");
          int idxAuto = gp.AddOption("Auto");
          int idxOverlaps = gp.AddOption("Overlaps");
          gp.AcceptNumber(true, true);
          gp.AcceptNothing(false);
          gp.AcceptCustomMessage(true);

          var res = gp.Get();
          var src = gp.SourceDot;
          var mate = gp.MateDot;
          cursorReleasePoint = res == GetResult.Point && gp.HasWindowPoint
            ? gp.LastWindowPoint
            : null;
          gp.ReleaseSnap();
          if (res != GetResult.Point)
            doc.Views.Redraw();

          if (res == GetResult.CustomMessage &&
              gp.CustomMessage() is MatchHistoryRequest historyRequest)
          {
            if (ApplyMatchHistory(doc, dots, undoMoves, redoMoves, historyRequest.Redo, out int changedGroup))
            {
              RefreshMateEdges(doc, dots, mateEdges, changedGroup);
              overlapPreview.Refresh();
            }
            continue;
          }

          if (gp.CommandResult() == Result.Cancel) break;

          if (res == GetResult.Number)
          {
            double v = gp.Number();
            if (v >= 0.0) { _distance = v; SaveSettings(); }
            continue;
          }

          if (res == GetResult.Option)
          {
            var opt = gp.Option();
            if (opt != null && opt.Index == idxAuto)
            {
              var autoSelection = SelectedAutoPartIds(doc);
              if(autoSelection.Count==0) autoSelection=new HashSet<Guid>(initialAutoSelection);
              initialAutoSelection.Clear();
              gp.Dispose();
              overlapPreview.DeferUpdates = true;
              try
              {
                using var autoMembersPreview = new PreviewDisplay.ObjectHighlighter(doc);
                using var middlePreview = new PreviewDisplay.ObjectHighlighter(doc,MiddlePartStyle);
                try { dots = AutoAlign(doc, dots, _distance, overlapPreview,middlePreview,autoMembersPreview,autoSelection); }
                finally { middlePreview.RedrawOnChange = autoMembersPreview.RedrawOnChange = false; }
              }
              finally
              {
                overlapPreview.DeferUpdates = false;
                doc.Views.Redraw();
                overlapPreview.Refresh();
              }
              mateEdges = BuildMateEdges(doc, dots);
              undoMoves.Clear();
              redoMoves.Clear();
              continue;
            }
            if (opt != null && opt.Index == idxOverlaps)
            {
              overlapPreview.TrackGroups(dots.Select(dot => GrpOf(doc, dot.Id)),reportCount:true);
              continue;
            }
            // Distance — sub-prompt (memory rule: no AddOptionDouble)
            using var gs = new GetString();
            gs.SetCommandPrompt($"Gap distance");
            gs.SetDefaultString($"{_distance:G}");
            gs.AcceptNothing(true);
            if (gs.Get() == GetResult.String &&
                double.TryParse(gs.StringResult().Trim(),
                                NumberStyles.Any, CultureInfo.InvariantCulture, out double v)
                && v >= 0.0)
            {
              _distance = v;
              SaveSettings();
            }
            continue;
          }

          if (gp.CommandResult() != Result.Success) break;

          SaveSettings();
          if (src == null || mate == null) continue;
          var moveTimer = System.Diagnostics.Stopwatch.StartNew();

          int srcGrp  = GrpOf(doc, src.Id);
          int mateGrp = GrpOf(doc, mate.Id);
          if (mateGrp < 0) continue;

          var srcObjs  = srcGrp >= 0 ? ObjsInGrp(doc, srcGrp) : new List<Guid>();
          var mateObjs = ObjsInGrp(doc, mateGrp);
          if (mateObjs.Count == 0) continue;

          var srcTang  = Tang2d(src.Position,  NakedEdges(doc, srcObjs));
          var mateTang = Tang2d(mate.Position, NakedEdges(doc, mateObjs));
          if (srcTang == null || mateTang == null) continue;

          var srcOut = Outward2d(doc, src.Position, srcTang.Value, srcObjs);
          var target = new Point3d(src.Position.X + srcOut.X * _distance,
                                   src.Position.Y + srcOut.Y * _distance, 0.0);

          vTools.Log.Write("vMatch",
            $"match id={src.MateId} source_part={src.PartNum} mate_part={mate.PartNum}" +
            $" src_tangent={srcTang.Value} mate_tangent={mateTang.Value}" +
            $" source_out={srcOut} distance={_distance:G}");

          var xf = PlaceXform(doc, srcTang.Value, srcOut, target,
                               mate.Position, mateTang.Value, mateObjs);
          if (!xf.HasValue || !xf.Value.TryGetInverse(out var inverse)) continue;

          if (!HistoryBreakWarning.ConfirmEdits(doc, nameof(vMatch), mateObjs)) continue;
          var move = new MatchMove(mateObjs, xf.Value, inverse);
          if (!ApplyMatchMove(doc, dots, move, true)) continue;
          long transformMilliseconds = moveTimer.ElapsedMilliseconds;
          undoMoves.Push(move);
          initialAutoSelection.Clear();
          redoMoves.Clear();
          RefreshMateEdges(doc, dots, mateEdges, mateGrp);
          overlapPreview.TrackGroups(new[] { srcGrp, mateGrp });
          vTools.Log.Write("vMatch",
            $"move timing transform={transformMilliseconds}ms" +
            $" refresh={moveTimer.ElapsedMilliseconds - transformMilliseconds}ms" +
            $" total={moveTimer.ElapsedMilliseconds}ms objects={mateObjs.Count}");
      }

      return Result.Success;
    }

    private static bool ApplyMatchHistory(
      RhinoDoc doc,
      IReadOnlyList<Dot> dots,
      Stack<MatchMove> undoMoves,
      Stack<MatchMove> redoMoves,
      bool redo,
      out int changedGroup)
    {
      changedGroup = -1;
      var source = redo ? redoMoves : undoMoves;
      var destination = redo ? undoMoves : redoMoves;
      if (!source.TryPop(out var move))
        return false;

      if (!ApplyMatchMove(doc, dots, move, redo))
      {
        source.Push(move);
        return false;
      }

      destination.Push(move);
      if (move.ObjectIds.Count > 0)
        changedGroup = GrpOf(doc, move.ObjectIds[0]);
      return true;
    }

    private static bool ApplyMatchMove(
      RhinoDoc doc,
      IReadOnlyList<Dot> dots,
      MatchMove move,
      bool forward)
    {
      var transform = forward ? move.Forward : move.Reverse;
      List<Guid> transformedIds;

      doc.Views.RedrawEnabled = false;
      try
      {
        transformedIds = TransformObjectsAndDots(doc, dots, move.ObjectIds, transform);
      }
      finally
      {
        doc.Views.RedrawEnabled = true;
      }

      if (transformedIds.Count == 0)
        return false;

      move.ObjectIds = transformedIds;
      doc.Views.Redraw();
      return true;
    }

    private static List<Guid> TransformObjectsAndDots(
      RhinoDoc doc,
      IReadOnlyList<Dot> dots,
      IEnumerable<Guid> objectIds,
      Transform transform)
    {
      var ids = objectIds.ToList();
      var transformedIds = new List<Guid>(ids.Count);
      var replacements = new Dictionary<Guid, Guid>(ids.Count);
      foreach (var id in ids)
      {
        var transformedId = doc.Objects.Transform(id, transform, true);
        if (transformedId == Guid.Empty)
          continue;

        transformedIds.Add(transformedId);
        replacements[id] = transformedId;
      }

      foreach (var dot in dots)
      {
        if (!replacements.TryGetValue(dot.Id, out var transformedId))
          continue;

        var position = dot.Position;
        position.Transform(transform);
        dot.Id = transformedId;
        dot.Position = position;
      }

      return transformedIds;
    }

    // ── Auto sub-mode — inner loop with persistent multi-selection ─────────
    private static List<Dot> AutoAlign(RhinoDoc doc, List<Dot> allDots, double distance, MatchOverlapPreview overlapPreview,
      PreviewDisplay.ObjectHighlighter middlePreview,PreviewDisplay.ObjectHighlighter autoMembersPreview,IReadOnlyCollection<Guid> preselection)
    {
      var selGrpSet=preselection.Select(id=>GrpOf(doc,id)).Where(group=>group>=0).ToHashSet();
      RestoreAutoBatchSelection(doc,selGrpSet);

      while (true)
      {
        middlePreview.SetObjects(Array.Empty<Guid>());
        autoMembersPreview.SetObjects(Array.Empty<Guid>());
        if(!TrySelectAutoBatch(doc,selGrpSet)) return ScanDots(doc);

        doc.Objects.UnselectAll();
        autoMembersPreview.SetObjects(MatchSurfaces(doc,selGrpSet).Select(obj=>obj.Id));
        distance=_distance;
        int rootGrp = _startFrom==AutoStartMode.Random ? selGrpSet.ElementAt(_rng.Next(selGrpSet.Count)) :
          PickAutoRoot(doc,selGrpSet);
        if(rootGrp<0)
        {
          RestoreAutoBatchSelection(doc,selGrpSet);
          continue;
        }
        Log.Write("vMatch","auto run start={0} requested={1} root_group={2}",_startFrom,selGrpSet.Count,rootGrp);
        if(_startFrom==AutoStartMode.Pick)
        {
          autoMembersPreview.SetObjects(MatchSurfaces(doc,selGrpSet.Where(group=>group!=rootGrp)).Select(obj=>obj.Id));
          middlePreview.SetObjects(MatchSurfaces(doc,new[]{rootGrp}).Select(obj=>obj.Id));
          RhinoApp.WriteLine("vMatch: matching outward from the magenta middle part.");
          RhinoApp.Wait();
        }

        // mate_id → dots lookup
        var mateMap = new Dictionary<string, List<Dot>>();
        foreach (var d in allDots)
        {
          if (!mateMap.TryGetValue(d.MateId, out var lst))
            mateMap[d.MateId] = lst = new List<Dot>();
          lst.Add(d);
        }

        if (!HistoryBreakWarning.ConfirmEdits(doc, nameof(vMatch),
              selGrpSet.Where(group => group != rootGrp).SelectMany(group => ObjsInGrp(doc, group))))
          return allDots;

        var placed = new HashSet<int> { rootGrp };
        var queue  = new List<int>    { rootGrp };
        var placementTimer=System.Diagnostics.Stopwatch.StartNew();
        using var parts=new AutoMatchParts(doc,allDots);
        void RefreshHighlights(IEnumerable<int> groups) => autoMembersPreview.SetObjects(
          MatchSurfaces(doc,groups.Where(group=>_startFrom!=AutoStartMode.Pick||group!=rootGrp)).Select(obj=>obj.Id));
        doc.Objects.UnselectAll();
        RefreshHighlights(selGrpSet);
        var displayTimer=System.Diagnostics.Stopwatch.StartNew();
        int displayRefreshes=0;
        long displayMilliseconds=0;
        Action placementUpdated=()=>
        {
          if(!ShouldRefreshAutoDisplay(displayTimer.ElapsedMilliseconds)) return;
          var started=System.Diagnostics.Stopwatch.StartNew();
          bool redrawBefore=doc.Views.RedrawEnabled;
          try { doc.Views.EnableRedraw(false,false,false); RefreshHighlights(selGrpSet); }
          finally { doc.Views.EnableRedraw(redrawBefore,false,false); }
          doc.Views.ActiveView?.Redraw(); RhinoApp.Wait();
          displayMilliseconds+=started.ElapsedMilliseconds; displayRefreshes++; displayTimer.Restart();
        };
        if(_startFrom==AutoStartMode.Pick)
          AssembleFromMiddle(doc,allDots,mateMap,selGrpSet,rootGrp,distance,placed,parts,placementUpdated);
        else
        {
          while (queue.Count > 0)
          {
            int qi      = _randNext && queue.Count > 1 ? _rng.Next(queue.Count) : 0;
            int currGrp = queue[qi];
            queue.RemoveAt(qi);

            foreach (var src in parts.Dots(currGrp))
            {
              if (!mateMap.TryGetValue(src.MateId, out var mList)) continue;
              var mateInfo = FindClosestMate(doc, mList, src,
                group => selGrpSet.Contains(group) && !placed.Contains(group),parts.Group);
              if (mateInfo == null) continue;

              int mateGrp = parts.Group(mateInfo);
              if (!selGrpSet.Contains(mateGrp) || placed.Contains(mateGrp)) continue;

              if(!TryAutoPlace(doc,allDots,src,mateInfo,currGrp,mateGrp,distance,parts,placementUpdated)) continue;

              placed.Add(mateGrp);
              queue.Add(mateGrp);
            }
          }
        }

        if(placed.Count==1)
        {
          RhinoApp.WriteLine("vMatch: No other part could be matched from the starting part. Change the batch or choose another starting part.");
          Log.Write("vMatch","auto placed no parts requested={0} root_group={1}",selGrpSet.Count,rootGrp);
          RestoreAutoBatchSelection(doc,selGrpSet);
          continue;
        }

        long placementMilliseconds=placementTimer.ElapsedMilliseconds;
        overlapPreview.TrackGroups(placed);
        allDots = ScanDots(doc);

        RhinoApp.WriteLine("vMatch: Matched {0}/{1} parts, including the fixed starting part.",placed.Count,selGrpSet.Count);
        Log.Write("vMatch","auto placement_ms={0} display_refreshes={1} display_ms={2} placed={3} boundary_builds={4} boundary_hits={5}",
          placementMilliseconds,displayRefreshes,displayMilliseconds,placed.Count,parts.EdgeBuilds,parts.EdgeHits);
        return allDots;
      }
    }

    // ── Geometry helpers ───────────────────────────────────────────────────

    private static Dot? FindClosestMate(
      RhinoDoc doc, IEnumerable<Dot> dots, Dot source, Func<int, bool>? eligibleGroup = null,Func<Dot,int>? groupOf=null)
    {
      int Group(Dot dot)=>groupOf==null?GrpOf(doc,dot.Id):groupOf(dot);
      int sourceGroup=Group(source);
      Dot? best=null;
      double bestDistance=0;
      foreach(var dot in dots)
      {
        if(dot.Id==source.Id||!string.Equals(dot.MateId,source.MateId,StringComparison.Ordinal))continue;
        int group=Group(dot);
        if(group<0||group==sourceGroup||(eligibleGroup!=null&&!eligibleGroup(group)))continue;
        double distance=source.Position.DistanceToSquared(dot.Position);
        int comparison=distance.CompareTo(bestDistance);
        if(best==null||comparison<0||(comparison==0&&dot.Id.CompareTo(best.Id)<0))
        {best=dot;bestDistance=distance;}
      }
      return best;
    }

    private static List<Dot> ScanDots(RhinoDoc doc)
    {
      var result = new List<Dot>();
      var settings = new ObjectEnumeratorSettings
      {
        ObjectTypeFilter = ObjectType.TextDot,
        NormalObjects = true,
        LockedObjects = true,
        HiddenObjects = true,
        DeletedObjects = false
      };
      foreach (var obj in doc.Objects.GetObjectList(settings))
      {
        if (obj.ObjectType != ObjectType.TextDot) continue;
        if (obj.Attributes.Name != EdgeMateName) continue;
        string mateId  = obj.Attributes.GetUserString(EdgeMateIdKey)  ?? string.Empty;
        string partNum = obj.Attributes.GetUserString(EdgePartNumKey) ?? string.Empty;
        if (string.IsNullOrEmpty(mateId)) continue;
        if (obj.Geometry is TextDot td)
          result.Add(new Dot(obj.Id, td.Point, mateId, partNum));
      }
      return result;
    }

    private static List<MateEdge> BuildMateEdges(
      RhinoDoc doc,
      IReadOnlyList<Dot> dots,
      ISet<int>? groupFilter = null)
    {
      var validDots = dots
        .Where(dot => dots.Any(other =>
          other.Id != dot.Id &&
          string.Equals(other.MateId, dot.MateId, StringComparison.Ordinal)))
        .ToList();
      var result = new List<MateEdge>();
      double associationTolerance = Math.Max(doc.ModelAbsoluteTolerance * 100.0, 0.05);

      foreach (var group in validDots.GroupBy(dot => GrpOf(doc, dot.Id)))
      {
        if (group.Key < 0 || (groupFilter != null && !groupFilter.Contains(group.Key)))
          continue;

        var edges = NakedEdges(doc, ObjsInGrp(doc, group.Key))
          .Select(curve => new MateEdge(group.Key, curve))
          .Where(edge => edge.Samples.Length >= 2)
          .ToList();

        foreach (var dot in group)
        {
          MateEdge? closest = null;
          double closestDistance = double.PositiveInfinity;
          foreach (var edge in edges)
          {
            if (!edge.Curve.ClosestPoint(dot.Position, out double parameter))
              continue;
            double distance = dot.Position.DistanceTo(edge.Curve.PointAt(parameter));
            if (distance < closestDistance)
            {
              closestDistance = distance;
              closest = edge;
            }
          }

          if (closest != null && closestDistance <= associationTolerance)
            closest.Dots.Add(dot);
        }

        result.AddRange(edges.Where(edge => edge.Dots.Count > 0));
      }

      return result;
    }

    private static void RefreshMateEdges(
      RhinoDoc doc,
      IReadOnlyList<Dot> dots,
      List<MateEdge> mateEdges,
      int groupIndex)
    {
      if (groupIndex < 0)
        return;

      mateEdges.RemoveAll(edge => edge.GroupIndex == groupIndex);
      mateEdges.AddRange(BuildMateEdges(doc, dots, new HashSet<int> { groupIndex }));
    }

    private static Point3d[] CurveScreenSamples(Curve curve)
    {
      if (curve.TryGetPolyline(out var polyline) && polyline.Count >= 2)
        return polyline.ToArray();

      try
      {
        var parameters = curve.DivideByCount(96, true);
        if (parameters != null && parameters.Length >= 2)
          return parameters.Select(curve.PointAt).ToArray();
      }
      catch
      {
      }

      return new[] { curve.PointAtStart, curve.PointAtEnd };
    }

    private static MateEdge? FindHoveredEdge(
      IReadOnlyList<MateEdge> edges,
      RhinoViewport viewport,
      int clientX,
      int clientY,
      out Point3d edgePoint)
    {
      MateEdge? bestEdge = null;
      edgePoint = Point3d.Unset;
      double bestDistanceSquared = ConfiguredEdgeHoverRadiusPixels * ConfiguredEdgeHoverRadiusPixels;

      foreach (var edge in edges)
      {
        if (!TryScreenCurvePoint(
              viewport, edge.Samples, clientX, clientY,
              out var candidatePoint, out var distanceSquared) ||
            distanceSquared > bestDistanceSquared)
          continue;

        bestDistanceSquared = distanceSquared;
        bestEdge = edge;
        edgePoint = candidatePoint;
      }

      return bestEdge;
    }

    private static bool TryScreenCurvePoint(
      RhinoViewport viewport,
      IReadOnlyList<Point3d> samples,
      int clientX,
      int clientY,
      out Point3d edgePoint,
      out double distanceSquared)
    {
      edgePoint = Point3d.Unset;
      distanceSquared = double.PositiveInfinity;
      if (samples.Count < 2)
        return false;

      Point2d previousClient;
      try { previousClient = viewport.WorldToClient(samples[0]); }
      catch { return false; }

      for (int i = 1; i < samples.Count; i++)
      {
        Point2d currentClient;
        try { currentClient = viewport.WorldToClient(samples[i]); }
        catch
        {
          try { previousClient = viewport.WorldToClient(samples[i]); }
          catch { }
          continue;
        }

        double segmentX = currentClient.X - previousClient.X;
        double segmentY = currentClient.Y - previousClient.Y;
        double segmentLengthSquared = (segmentX * segmentX) + (segmentY * segmentY);
        double u = segmentLengthSquared <= 1.0e-12
          ? 0.0
          : (((clientX - previousClient.X) * segmentX) +
             ((clientY - previousClient.Y) * segmentY)) / segmentLengthSquared;
        u = Math.Max(0.0, Math.Min(1.0, u));

        double projectedX = previousClient.X + (segmentX * u);
        double projectedY = previousClient.Y + (segmentY * u);
        double dx = clientX - projectedX;
        double dy = clientY - projectedY;
        double candidateDistanceSquared = (dx * dx) + (dy * dy);
        if (candidateDistanceSquared < distanceSquared)
        {
          distanceSquared = candidateDistanceSquared;
          edgePoint = samples[i - 1] + ((samples[i] - samples[i - 1]) * u);
        }

        previousClient = currentClient;
      }

      return edgePoint.IsValid;
    }

    private static void DrawMateHighlight(
      RhinoDoc doc,
      DisplayPipeline display,
      Dot mate)
    {
      int groupIndex = GrpOf(doc, mate.Id);
      if (groupIndex >= 0)
      {
        var material = new DisplayMaterial(MatePartHighlightColor)
        {
          Transparency = 0.55,
          BackTransparency = 0.55
        };

        foreach (var id in ObjsInGrp(doc, groupIndex))
        {
          if (id == mate.Id)
            continue;

          var geometry = doc.Objects.FindId(id)?.Geometry;
          switch (geometry)
          {
            case Brep brep:
              display.DrawBrepShaded(brep, material);
              PreviewDisplay.DrawBrepWires(display, brep, MatePartHighlightColor, 1);
              break;
            case Extrusion extrusion:
            {
              using var extrusionBrep = extrusion.ToBrep();
              if (extrusionBrep != null)
              {
                display.DrawBrepShaded(extrusionBrep, material);
                PreviewDisplay.DrawBrepWires(display, extrusionBrep, MatePartHighlightColor, 1);
              }
              break;
            }
            case Surface surface:
            {
              using var surfaceBrep = surface.ToBrep();
              if (surfaceBrep != null)
              {
                display.DrawBrepShaded(surfaceBrep, material);
                PreviewDisplay.DrawBrepWires(display, surfaceBrep, MatePartHighlightColor, 1);
              }
              break;
            }
          }
        }
      }

      DrawDotHighlight(doc, display, mate, MateDotHighlightColor);
    }

    private static void DrawDotHighlight(
      RhinoDoc doc,
      DisplayPipeline display,
      Dot dot,
      Color color)
    {
      if (doc.Objects.FindId(dot.Id)?.Geometry is TextDot textDot)
        display.DrawDot(textDot, Color.Black, color, color);
    }

    private static int GrpOf(RhinoDoc doc, Guid id)
    {
      var grps = doc.Objects.FindId(id)?.Attributes.GetGroupList();
      return grps != null && grps.Length > 0 ? grps[0] : -1;
    }

    private static List<Guid> ObjsInGrp(RhinoDoc doc, int grpIdx)
    {
      return (doc.Groups.GroupMembers(grpIdx) ?? Array.Empty<RhinoObject>())
        .Select(obj => obj.Id)
        .ToList();
    }

    private static IEnumerable<RhinoObject> MatchSurfaces(RhinoDoc doc,IEnumerable<int> groups) =>
      groups.SelectMany(group=>doc.Groups.GroupMembers(group)??Array.Empty<RhinoObject>())
        .Where(obj=>!obj.IsDeleted&&!obj.IsHidden&&obj.Geometry is Brep or Surface or Extrusion);

    private static List<Curve> NakedEdges(RhinoDoc doc, IEnumerable<Guid> ids)
    {
      var curves = new List<Curve>();
      foreach (var id in ids)
      {
        var geometry=doc.Objects.FindId(id)?.Geometry;
        using var converted=geometry switch {Extrusion e=>e.ToBrep(),Surface s=>s.ToBrep(),_=>null};
        var brep=geometry as Brep??converted;
        if (brep == null) continue;
        foreach (var c in brep.DuplicateEdgeCurves(true) ?? Array.Empty<Curve>())
          if (c != null) curves.Add(c);
      }
      return curves;
    }

    private static Point3d? AreaCentroid2d(RhinoDoc doc, IEnumerable<Guid> ids)
    {
      double area = 0, wx = 0, wy = 0;
      foreach (var id in ids)
      {
        var obj  = doc.Objects.FindId(id);
        Brep? brep = null;
        if      (obj?.Geometry is Brep    b) brep = b;
        else if (obj?.Geometry is Extrusion e) brep = e.ToBrep();
        else if (obj?.Geometry is Surface  s) brep = s.ToBrep();
        if (brep == null) continue;
        var amp = AreaMassProperties.Compute(brep);
        if (amp == null || amp.Area <= 1e-12) continue;
        area += amp.Area;
        wx   += amp.Centroid.X * amp.Area;
        wy   += amp.Centroid.Y * amp.Area;
      }
      if (area > 1e-12)
        return new Point3d(wx / area, wy / area, 0.0);
      // Fallback: bbox average
      var bbox = BoundingBox.Empty;
      bool hasBox = false;
      foreach (var id in ids)
      {
        var bb = doc.Objects.FindId(id)?.Geometry.GetBoundingBox(true) ?? BoundingBox.Empty;
        if (!bb.IsValid) continue;
        bbox.Union(bb);
        hasBox = true;
      }
      return hasBox ? bbox.Center : (Point3d?)null;
    }

    private static Vector3d? Tang2d(Point3d pt, IEnumerable<Curve> edges)
    {
      Curve? best = null;
      double bestT = 0, bestD = double.MaxValue;
      foreach (var crv in edges)
      {
        if (!crv.ClosestPoint(pt, out double t)) continue;
        double d = pt.DistanceTo(crv.PointAt(t));
        if (d < bestD) { bestD = d; best = crv; bestT = t; }
      }
      if (best == null) return null;
      var tang = best.TangentAt(bestT);
      double mag = Math.Sqrt(tang.X * tang.X + tang.Y * tang.Y);
      return mag > 1e-12 ? new Vector3d(tang.X / mag, tang.Y / mag, 0.0) : (Vector3d?)null;
    }

    /// <summary>
    /// Returns the perpendicular to <paramref name="tang"/> that points AWAY
    /// from the source brep interior.  Uses brep face containment as primary
    /// test; falls back to centroid direction.
    /// </summary>
    private static Vector3d Outward2d(RhinoDoc doc, Point3d dotPt, Vector3d tang, IEnumerable<Guid> srcIds)
    {
      double tx = tang.X, ty = tang.Y;
      var pa = new Vector3d(-ty,  tx, 0.0); // 90° CCW
      var pb = new Vector3d( ty, -tx, 0.0); // 90° CW

      double tol = Math.Max(doc.ModelAbsoluteTolerance, RhinoMath.ZeroTolerance);
      var sourceIds = srcIds.ToList();
      var box = BoundingBox.Empty;
      bool hasBox = false;
      foreach (var id in sourceIds)
      {
        var obj = doc.Objects.FindId(id);
        var objectBox = obj?.Geometry.GetBoundingBox(true) ?? BoundingBox.Empty;
        if (objectBox.IsValid)
        {
          if (hasBox) box.Union(objectBox);
          else { box = objectBox; hasBox = true; }
        }
      }

      double scale = hasBox ? Math.Max(box.Diagonal.Length, tol * 100.0) : tol * 100.0;
      double start = Math.Max(tol * 2.0, scale * 1.0e-7);
      double limit = Math.Max(start, Math.Min(scale * 0.02, tol * 100.0));
      for (double eps = start; eps <= limit * 1.001; eps *= 2.0)
      {
        var testA = new Point3d(dotPt.X + pa.X * eps, dotPt.Y + pa.Y * eps, 0.0);
        var testB = new Point3d(dotPt.X + pb.X * eps, dotPt.Y + pb.Y * eps, 0.0);
        bool aIn = false;
        bool bIn = false;
        foreach (var id in sourceIds)
        {
          var obj = doc.Objects.FindId(id);
          Brep? brep = null;
          if      (obj?.Geometry is Brep    b) brep = b;
          else if (obj?.Geometry is Extrusion e) brep = e.ToBrep();
          else if (obj?.Geometry is Surface  s) brep = s.ToBrep();
          if (brep == null) continue;

          foreach (var face in brep.Faces)
          {
            TestFacePoint(face, testA, tol, ref aIn);
            TestFacePoint(face, testB, tol, ref bIn);
          }
        }
        if (aIn != bIn)
        {
          var outward = aIn ? pb : pa;
          vTools.Log.Write("vMatch",
            $"outward local point={dotPt} epsilon={eps:G6}" +
            $" a_inside={aIn} b_inside={bIn} result={outward}");
          return outward;
        }
      }

      // Fallback: centroid direction
      var centroid = AreaCentroid2d(doc, sourceIds);
      if (!centroid.HasValue) return pa;
      var diff = dotPt - centroid.Value;
      var fallback = (-ty * diff.X + tx * diff.Y) >= 0.0 ? pa : pb;
      vTools.Log.Write("vMatch",
        $"outward centroid point={dotPt} centroid={centroid.Value} result={fallback}");
      return fallback;
    }

    private static void TestFacePoint(BrepFace face, Point3d pt, double tol, ref bool inside)
    {
      if (inside) return;
      if (!face.ClosestPoint(pt, out double u, out double v)) return;
      if (face.PointAt(u, v).DistanceTo(pt) > tol * 50.0) return;
      try
      {
        if (face.IsPointOnFace(u, v) != PointFaceRelation.Exterior)
          inside = true;
      }
      catch { }
    }

    /// <summary>
    /// Builds the rigid transform that moves <paramref name="mateDot"/> to
    /// <paramref name="target"/> and aligns the mate edge tangent to
    /// src_tang (antiparallel first, then parallel). Picks the rotation whose
    /// moved-part exterior points back toward the source, placing the moved
    /// part's interior on the source edge's outward side.
    /// </summary>
    private static Transform? PlaceXform(
        RhinoDoc doc,
        Vector3d srcTang, Vector3d srcOut, Point3d target,
        Point3d mateDot, Vector3d mateTang, List<Guid> mateIds)
    {
      Transform? best = null;
      double bestSideScore = double.MinValue;
      double bestCentroidScore = double.MinValue;
      var mateOut = Outward2d(doc, mateDot, mateTang, mateIds);
      var mateCentroid = AreaCentroid2d(doc, mateIds);
      int candidateIndex = 0;

      foreach (var (fx, fy) in new[] { (-srcTang.X, -srcTang.Y), (srcTang.X, srcTang.Y) })
      {
        double mx = mateTang.X, my = mateTang.Y;
        double angle = Math.Atan2(mx * fy - my * fx, mx * fx + my * fy);
        var xf = Transform.Translation(target - mateDot)
               * Transform.Rotation(angle, Vector3d.ZAxis, mateDot);

        var transformedOut = mateOut;
        transformedOut.Transform(xf);
        transformedOut.Z = 0.0;
        if (!transformedOut.Unitize())
          transformedOut = mateOut;
        double sideScore = -(transformedOut.X * srcOut.X + transformedOut.Y * srcOut.Y);

        double centroidScore = 0.0;
        if (mateCentroid.HasValue)
        {
          var transformedCentroid = mateCentroid.Value;
          transformedCentroid.Transform(xf);
          var centroidOffset = transformedCentroid - target;
          centroidScore = centroidOffset.X * srcOut.X + centroidOffset.Y * srcOut.Y;
        }

        vTools.Log.Write("vMatch",
          $"candidate={candidateIndex} angle_deg={RhinoMath.ToDegrees(angle):G6}" +
          $" moved_out={transformedOut} side_score={sideScore:G6}" +
          $" centroid_score={centroidScore:G6}");

        if (sideScore > bestSideScore + 1.0e-9 ||
            Math.Abs(sideScore - bestSideScore) <= 1.0e-9 && centroidScore > bestCentroidScore)
        {
          bestSideScore = sideScore;
          bestCentroidScore = centroidScore;
          best = xf;
        }
        candidateIndex++;
      }

      vTools.Log.Write("vMatch",
        $"orientation chosen side_score={bestSideScore:G6}" +
        $" centroid_score={bestCentroidScore:G6} mate_out={mateOut}");
      return best;
    }

    // ── Settings ───────────────────────────────────────────────────────────

    private static void LoadSettings()
    {
      ToolsOptionStore.Read<int>(SectionName, s =>
      {
        if (ToolsOptionStore.TryGetDouble(s, KeyDist, out var d) && d >= 0.0)
          _distance = d;

        if(ToolsOptionStore.TryGetString(s,KeyStartFrom,out var start)&&Enum.TryParse(start,true,out AutoStartMode parsed)&&Enum.IsDefined(parsed))
          _startFrom=parsed;
        else if (ToolsOptionStore.TryGetBool(s, KeyRandStart, out var rs))
          _startFrom = rs?AutoStartMode.Random:AutoStartMode.Pick;
        else if (ToolsOptionStore.TryGetDouble(s, KeyRandStart, out var oldRs))
          _startFrom = oldRs>0.5?AutoStartMode.Random:AutoStartMode.Pick;
        else _startFrom=ConfiguredDefaultStartFrom;

        if (ToolsOptionStore.TryGetBool(s, KeyRandNext, out var rn))
          _randNext = rn;
        else if (ToolsOptionStore.TryGetDouble(s, KeyRandNext, out var oldRn))
          _randNext = oldRn > 0.5;

        return 0;
      });
    }

    private static void SaveSettings()
    {
      var saved = ToolsOptionStore.Update(SectionName, s =>
      {
        s[KeyDist]      = _distance;
        s[KeyStartFrom] = _startFrom.ToString();
        s[KeyRandNext]  = _randNext;
      });
      if (!saved)
        RhinoApp.WriteLine($"vMatch: failed to save options: {ToolsOptionStore.LastError}");
    }
  }
}

namespace vTools.Commands
{
  using Rhino;
  using Rhino.DocObjects;
  using Rhino.Geometry;
  using Rhino.Input;
  using Rhino.Input.Custom;
  using Rhino.UI;


  public sealed partial class vMatch
  {
    private static HashSet<Guid> SelectedAutoPartIds(RhinoDoc doc) => doc.Objects.GetSelectedObjects(false,false)
      .Where(obj=>obj.Geometry is Brep or Surface or Extrusion).Select(obj=>obj.Id).ToHashSet();

    private static void RestoreAutoBatchSelection(RhinoDoc doc,IEnumerable<int> groups)
    {
      doc.Objects.UnselectAll();
      foreach(var obj in MatchSurfaces(doc,groups).DistinctBy(obj=>obj.Id))
        obj.Select(true);
      doc.Views.Redraw();
    }

    private static bool TrySelectAutoBatch(RhinoDoc doc,HashSet<int> groups)
    {
      while(true)
      {
        using var go=CreateAutoPicker(doc,group=>true,batch:true);
        go.SetCommandPrompt("Select parts to match");
        go.AcceptNothing(true);
        go.AcceptNumber(true,true);
        go.EnableClearObjectsOnEntry(false);
        go.EnableUnselectObjectsOnExit(false);
        // Seed the waiting picker so Rhino can deselect preselected and newly picked parts the same way.
        foreach(var id in SelectedAutoPartIds(doc).Where(id=>GrpOf(doc,id)>=0))
        {
          using var reference=new ObjRef(doc,id);
          go.AppendToPickList(reference);
        }

        int back=go.AddOption("Back");
        int dist=go.AddOption("Distance",$"{_distance:G}");
        int start=go.AddOptionList("StartFrom",StartFromNames,(int)_startFrom);
        var randomNext=new OptionToggle(_randNext,"Off","On");
        go.AddOptionToggle("RandNext",ref randomNext);

        GetResult result;
        using(var selection=new AutoBatchAdditiveClick(doc,go) { Enabled=true })
          result=go.GetMultiple(1,0);
        if(result is GetResult.Object or GetResult.Nothing)
        {
          // The live selection includes surviving preselection and reflects native deselection.
          groups.Clear();
          groups.UnionWith(SelectedAutoPartIds(doc).Select(id=>GrpOf(doc,id)).Where(group=>group>=0));
          if(groups.Count>=2) return true;
          RhinoApp.WriteLine("vMatch: Select at least two parts to match.");
          continue;
        }
        if(result==GetResult.Number)
        {
          if(go.Number()>=0) { _distance=go.Number(); SaveSettings(); }
          continue;
        }
        if(result!=GetResult.Option||go.Option() is not {} option) return false;
        if(option.Index==back) return false;
        if(option.Index==start)
        {
          _startFrom=(AutoStartMode)option.CurrentListOptionIndex;
          SaveSettings();
        }
        else if(option.Index==dist)
        {
          using var gs=new GetString();
          gs.SetCommandPrompt("Gap distance");
          gs.SetDefaultString($"{_distance:G}");
          gs.AcceptNothing(true);
          if(gs.Get()==GetResult.String&&double.TryParse(gs.StringResult().Trim(),
            System.Globalization.NumberStyles.Any,System.Globalization.CultureInfo.InvariantCulture,out double value)&&value>=0)
          {
            _distance=value;
            SaveSettings();
          }
        }
        else if(randomNext.CurrentValue!=_randNext)
        {
          _randNext=randomNext.CurrentValue;
          SaveSettings();
        }
      }
    }

    private sealed class AutoBatchAdditiveClick(RhinoDoc doc,GetObject picker) : MouseCallback,IDisposable
    {
      private HashSet<Guid>? _beforePress;

      private bool IsAddGesture(MouseCallbackEventArgs e) =>
        !e.Cancel&&e.MouseButton==MouseButton.Left&&!e.CtrlKeyDown&&
        e.View?.Document?.RuntimeSerialNumber==doc.RuntimeSerialNumber&&
        GetObject.ActiveGetObject(doc)?.SerialNumber==picker.SerialNumber;

      protected override void OnMouseDown(MouseCallbackEventArgs e)
      {
        if(e.MouseButton!=MouseButton.Left) return;
        _beforePress=IsAddGesture(e)?SelectedAutoPartIds(doc):null;
      }

      protected override void OnEndMouseDown(MouseCallbackEventArgs e) => PreserveSelection(e);

      protected override void OnEndMouseUp(MouseCallbackEventArgs e)
      {
        if(e.MouseButton!=MouseButton.Left) return;
        try { PreserveSelection(e); }
        finally { _beforePress=null; }
      }

      private void PreserveSelection(MouseCallbackEventArgs e)
      {
        if(_beforePress is not { Count: > 0 } saved||!IsAddGesture(e)) return;
        var lost=saved.Select(doc.Objects.FindId).OfType<RhinoObject>()
          .Where(obj=>obj.IsSelected(false)==0).ToArray();
        if(lost.Length==0) return;

        // Keep Rhino's gesture and its pick list, but restore parts dropped by a plain click.
        var registered=new HashSet<Guid>();
        for(int i=0;i<picker.ObjectCount;i++)
        {
          using var reference=picker.Object(i);
          registered.Add(reference.ObjectId);
        }
        foreach(var obj in lost)
        {
          if(obj.Select(true)==0||!registered.Add(obj.Id)) continue;
          using var reference=new ObjRef(obj);
          picker.AppendToPickList(reference);
        }
        e.View?.Redraw();
      }

      public void Dispose()
      {
        Enabled=false;
        _beforePress=null;
      }
    }

    private static bool ShouldRefreshAutoDisplay(long elapsedMilliseconds) => elapsedMilliseconds>=ConfiguredAutoLiveRefreshMilliseconds;

    private sealed record AutoFrontier(Dot Source,int Group,int Side,int Depth);

    private static GetObject CreateAutoPicker(RhinoDoc doc,Func<int,bool> include,bool batch)
    {
      var getter=new GetObject();
      getter.EnableTransparentCommands(true);
      getter.EnableHighlight(batch);
      getter.EnablePressEnterWhenDonePrompt(batch);
      getter.GeometryFilter=ObjectType.Brep|ObjectType.Surface|ObjectType.Extrusion;
      getter.GroupSelect=batch;
      getter.SubObjectSelect=false;
      getter.EnablePreSelect(false,true);
      getter.DeselectAllBeforePostSelect=false;
      getter.SetCustomGeometryFilter((obj,_,_)=>
      {
        int group=GrpOf(doc,obj.Id);
        return group>=0&&include(group);
      });
      return getter;
    }

    private static int PickAutoRoot(RhinoDoc doc,HashSet<int> groups)
    {
      using var getter=CreateAutoPicker(doc,groups.Contains,batch:false);
      getter.SetCommandPrompt("Pick the middle part to keep fixed");
      try
      {
        if(getter.Get()!=GetResult.Object) return -1;
        using var hit=getter.Object(0);
        return GrpOf(doc,hit.ObjectId);
      }
      finally { doc.Objects.UnselectAll(); }
    }

    private static void AssembleFromMiddle(RhinoDoc doc,List<Dot> dots,Dictionary<string,List<Dot>> mates,HashSet<int> groups,
      int root,double distance,HashSet<int> placed,AutoMatchParts parts,Action? placementUpdated=null)
    {
      var rootDots=parts.Dots(root);
      var bounds=BoundingBox.Empty;
      if(rootDots.Length>1) foreach(var dot in rootDots) bounds.Union(dot.Position);
      else foreach(var id in parts.Members(root)) if(doc.Objects.FindId(id) is {} obj) bounds.Union(obj.Geometry.GetBoundingBox(true));
      var center=bounds.IsValid?bounds.Center:rootDots.Select(dot=>dot.Position).FirstOrDefault();
      var axis=CenteredStartAxis(rootDots.Select(dot=>dot.Position).ToArray());
      var frontier=new List<AutoFrontier>();
      void Add(int group,int side,int depth)
      {
        foreach(var dot in parts.Dots(group))
        {
          int branch=side==0?((dot.Position-center)*axis<0?-1:1):side;
          frontier.Add(new(dot,group,branch,depth));
        }
      }
      Add(root,0,1); int desired=ConfiguredDefaultCenteredSide;
      Log.Write("vMatch","auto center group={0} axis={1}",root,axis);
      while(frontier.Count>0)
      {
        int index=NextCenteredFrontier(frontier.Select(item=>item.Side).ToArray(),frontier.Select(item=>item.Depth).ToArray(),desired,false);
        var item=frontier[index]; frontier.RemoveAt(index);
        if(!mates.TryGetValue(item.Source.MateId,out var candidates)) continue;
        var mate=FindClosestMate(doc,candidates,item.Source,group=>groups.Contains(group)&&!placed.Contains(group),parts.Group);
        if(mate==null) continue;
        int target=parts.Group(mate);
        if(!TryAutoPlace(doc,dots,item.Source,mate,item.Group,target,distance,parts,placementUpdated)) continue;
        placed.Add(target); Add(target,item.Side,item.Depth+1); desired=-item.Side;
        Log.Write("vMatch","auto middle step group={0} side={1} depth={2}",target,item.Side,item.Depth);
      }
    }

    private static Vector3d CenteredStartAxis(IReadOnlyList<Point3d> points)
    {
      double longest=0,x=1,y=0;
      for(int first=0;first<points.Count;first++) for(int second=first+1;second<points.Count;second++)
      {
        double dx=points[second].X-points[first].X,dy=points[second].Y-points[first].Y,length=dx*dx+dy*dy;
        if(length>longest) { longest=length; x=dx; y=dy; }
      }
      double magnitude=Math.Sqrt(x*x+y*y);
      if(magnitude<=ConfiguredCenteredAxisTolerance) return Vector3d.XAxis;
      if(x<0||Math.Abs(x)<=ConfiguredCenteredAxisTolerance&&y<0) { x=-x; y=-y; }
      return new(x/magnitude,y/magnitude,0);
    }

    private static int NextCenteredFrontier(IReadOnlyList<int> sides,IReadOnlyList<int> depths,int desired,bool random)
    {
      int depth=depths.Min();
      var layer=Enumerable.Range(0,sides.Count).Where(index=>depths[index]==depth).ToArray();
      var preferred=layer.Where(index=>sides[index]==desired).ToArray();
      var available=preferred.Length>0?preferred:layer;
      return available[random?_rng.Next(available.Length):0];
    }

    private sealed class AutoMatchParts : IDisposable
    {
      private readonly RhinoDoc _doc;
      private readonly Dictionary<Dot,int> _groups=[];
      private readonly Dictionary<int,Dot[]> _dots;
      private readonly Dictionary<int,List<Guid>> _members=[];
      private readonly Dictionary<Guid,HashSet<int>> _groupsByMember=[];
      private readonly Dictionary<int,List<Curve>> _edges=[];
      internal int EdgeBuilds {get;private set;}
      internal int EdgeHits {get;private set;}

      internal AutoMatchParts(RhinoDoc doc,IEnumerable<Dot> dots)
      {
        _doc=doc;
        _dots=dots.GroupBy(dot=>_groups[dot]=GrpOf(doc,dot.Id)).ToDictionary(group=>group.Key,group=>group.ToArray());
      }
      internal int Group(Dot dot)=>_groups[dot];
      internal Dot[] Dots(int group)=>_dots.GetValueOrDefault(group)??[];
      internal List<Guid> Members(int group)
      {
        if(_members.TryGetValue(group,out var members))return members;
        members=ObjsInGrp(_doc,group);
        _members.Add(group,members);
        foreach(var id in members)
        {
          if(!_groupsByMember.TryGetValue(id,out var groups))_groupsByMember.Add(id,groups=[]);
          groups.Add(group);
        }
        return members;
      }
      internal List<Curve> Edges(int group)
      {
        if(_edges.TryGetValue(group,out var edges)){EdgeHits++;return edges;}
        EdgeBuilds++;
        return _edges[group]=NakedEdges(_doc,Members(group));
      }
      internal void Invalidate(IEnumerable<Guid> moved)
      {
        var affected=new HashSet<int>();
        foreach(var id in moved)
          if(_groupsByMember.TryGetValue(id,out var groups))affected.UnionWith(groups);
        foreach(var group in affected)
        {
          if(_members.Remove(group,out var members))
            foreach(var id in members)
              if(_groupsByMember.TryGetValue(id,out var groups)&&groups.Remove(group)&&groups.Count==0)_groupsByMember.Remove(id);
          if(_edges.Remove(group,out var edges))foreach(var edge in edges)edge.Dispose();
        }
      }
      public void Dispose()
      {
        foreach(var edges in _edges.Values)foreach(var edge in edges)edge.Dispose();
      }
    }

    private static bool TryAutoPlace(RhinoDoc doc,IReadOnlyList<Dot> dots,Dot source,Dot mate,int sourceGroup,int mateGroup,double distance,
      AutoMatchParts parts,Action? placementUpdated=null)
    {
      var placementTimer=System.Diagnostics.Stopwatch.StartNew();
      var sourceObjects=parts.Members(sourceGroup); var mateObjects=parts.Members(mateGroup);
      if(sourceObjects.Count==0||mateObjects.Count==0) return false;
      var sourceTangent=Tang2d(source.Position,parts.Edges(sourceGroup));
      var mateTangent=Tang2d(mate.Position,parts.Edges(mateGroup));
      if(sourceTangent==null||mateTangent==null) return false;
      var outward=Outward2d(doc,source.Position,sourceTangent.Value,sourceObjects);
      var target=new Point3d(source.Position.X+outward.X*distance,source.Position.Y+outward.Y*distance,0);
      var transform=PlaceXform(doc,sourceTangent.Value,outward,target,mate.Position,mateTangent.Value,mateObjects);
      if(!transform.HasValue) return false;
      long prepareMilliseconds=placementTimer.ElapsedMilliseconds;
      bool redrawBefore=doc.Views.RedrawEnabled;
      List<Guid> moved;
      try { doc.Views.EnableRedraw(false,false,false); moved=TransformObjectsAndDots(doc,dots,mateObjects,transform.Value); }
      finally { doc.Views.EnableRedraw(redrawBefore,false,false); }
      if(moved.Count==0) return false;
      parts.Invalidate(mateObjects);
      long transformMilliseconds=placementTimer.ElapsedMilliseconds-prepareMilliseconds;
      if(placementUpdated!=null) placementUpdated();
      else { doc.Views.Redraw(); RhinoApp.Wait(); }
      Log.Write("vMatch","auto match id={0} source_part={1} mate_part={2} source_group={3} mate_group={4} source_out={5} elapsed_ms={6} prepare_ms={7} transform_ms={8}",
        source.MateId,source.PartNum,mate.PartNum,sourceGroup,mateGroup,outward,placementTimer.ElapsedMilliseconds,prepareMilliseconds,transformMilliseconds);
      return true;
    }
  }
}

namespace vTools.Commands
{
  using Rhino;
  using Rhino.DocObjects;
  using Rhino.Geometry;
  using Rhino.UI;
  using System.Collections.Concurrent;
  using System.Drawing;


  internal sealed class MatchOverlapPreview : IDisposable
  {
    // Defaults and customizable detection tolerances
    private const int ProgressRefreshMilliseconds = 250; // UI polling interval for the status meter and new overlap highlights.
    [global::vTools.CommandDefault("vMatch", "vTools.Commands.MatchOverlapPreview.FaceCoincidenceToleranceFactor", "Document absolute-tolerance multiplier for comparing face planes; one or greater.")] private const double FaceCoincidenceToleranceFactor = 5.0; // Document absolute-tolerance multiplier for comparing face planes; one or greater.

    private static readonly double ConfiguredFaceCoincidenceToleranceFactor = global::vTools.CommandDefaults.Get("vMatch", "vTools.Commands.MatchOverlapPreview.FaceCoincidenceToleranceFactor", FaceCoincidenceToleranceFactor); // Resolved once from advanced defaults; restart Rhino after changes.
    [CommandHighlightDefault("vMatch","vTools.Commands.MatchOverlapPreview.OverlapHighlightStyle","Overlapping match","#FFFF8000","#FF5A2D00","#FF5A2D00",0.45)]
    private static readonly PreviewDisplay.ObjectHighlightStyle OverlapHighlightStyle = CommandDefaults.Highlight("vMatch","vTools.Commands.MatchOverlapPreview.OverlapHighlightStyle",new( // Overlap-only palette; RGB colors and shading transparency distinguish it from the cyan matching preview.
      BodyColor: Color.FromArgb(255, 128, 0), // RGB orange face/wire overlay color.
      OutlineColor: Color.FromArgb(90, 45, 0), // RGB dark-orange outline around overlapping objects.
      DotBackground: Color.FromArgb(90, 45, 0), // RGB background for highlighted dots, if present.
      Transparency: 0.55)); // Shaded transparency from 0.0 opaque through 1.0 invisible.
    private static readonly SemaphoreSlim GeometryWorker = new(1, 1); // One detached overlap scan at a time, even across canceled command sessions.

    private readonly RhinoDoc _doc;
    private readonly HashSet<int> _groups = [];
    private readonly Dictionary<Guid, ObjectState> _objects = [];
    private readonly HashSet<Guid> _changedObjects = [];
    private readonly HashSet<FaceOverlapFinder.FacePair> _overlappingPairs = [];
    private readonly HashSet<Guid> _liveOverlapObjects = [];
    private readonly PreviewDisplay.ObjectHighlighter _highlighter;
    private readonly System.Windows.Forms.Timer _progressTimer = new() { Interval = ProgressRefreshMilliseconds };
    private double _tolerance;
    private Scan? _pending;
    private bool _dirty;
    private bool _disposed;
    private bool _reportCount;
    private bool _ownsProgressMeter;
    private string? _progressLabel;
    private int _progressValue;

    private readonly record struct ObjectState(int Group, uint SerialNumber);
    private sealed record Scan(Dictionary<Guid, ObjectState> Objects, HashSet<Guid> Changed,
      double Tolerance, int GroupCount, long CopyMilliseconds, CancellationTokenSource Cancellation)
    {
      private int _completedPairs;
      private int _totalPairs = -1; // Unknown until the bounding-box and changed-object filters have run.
      private readonly HashSet<Guid> _reportedOverlapObjects = []; // Worker-owned; queue each surface only once per scan.

      internal readonly System.Diagnostics.Stopwatch Elapsed = System.Diagnostics.Stopwatch.StartNew();
      internal readonly FaceOverlapFinder.SearchProfile Profile = new();
      internal readonly ConcurrentQueue<Guid> NewOverlapObjects = new();
      internal volatile bool Searching;
      internal (int Completed, int Total) Progress => (Volatile.Read(ref _completedPairs), Volatile.Read(ref _totalPairs));

      internal void ReportProgress(int completed, int total)
      {
        if (completed == 0) Volatile.Write(ref _totalPairs, total);
        Volatile.Write(ref _completedPairs, completed);
      }

      internal void ReportOverlap(FaceOverlapFinder.FacePair pair)
      {
        if (_reportedOverlapObjects.Add(pair.First.ObjectId)) NewOverlapObjects.Enqueue(pair.First.ObjectId);
        if (_reportedOverlapObjects.Add(pair.Second.ObjectId)) NewOverlapObjects.Enqueue(pair.Second.ObjectId);
      }
    }
    private sealed record FaceCopy(FaceOverlapFinder.FaceReference Reference, Brep Geometry);

    internal bool DeferUpdates { get; set; }

    internal MatchOverlapPreview(RhinoDoc doc)
    {
      _doc = doc;
      _highlighter = new PreviewDisplay.ObjectHighlighter(doc, OverlapHighlightStyle);
      _progressTimer.Tick += UpdateProgress;
      RhinoDoc.AddRhinoObject += OnObjectChanged;
      RhinoDoc.DeleteRhinoObject += OnObjectChanged;
      RhinoDoc.UndeleteRhinoObject += OnObjectChanged;
      RhinoDoc.ReplaceRhinoObject += OnObjectReplaced;
      RhinoDoc.ModifyObjectAttributes += OnAttributesChanged;
      RhinoApp.Idle += OnIdle;
    }

    internal void TrackGroups(IEnumerable<int> groups, bool reportCount = false)
    {
      int previousCount = _groups.Count;
      _groups.UnionWith(groups.Where(index => index >= 0));
      if (_groups.Count != previousCount) Invalidate();
      _reportCount |= reportCount;
      Refresh();
      if (reportCount && _reportCount)
        RhinoApp.WriteLine("vMatch: Checking overlaps in the background.");
    }

    internal void Refresh()
    {
      if (_disposed || DeferUpdates) return;
      if (_pending is {} pending)
      {
        if (pending.Cancellation.IsCancellationRequested) RemoveOutdatedHighlights();
        return;
      }
      _dirty = false;
      var timer = System.Diagnostics.Stopwatch.StartNew();
      try
      {
        var current = SurfaceObjects(_doc, _groups);
        var states = current.ToDictionary(entry => entry.Key,
          entry => new ObjectState(entry.Value.Group, entry.Value.Object.RuntimeSerialNumber));
        foreach (var (id, state) in states)
        {
          if (!_objects.TryGetValue(id, out var previous) || previous != state)
            _changedObjects.Add(id);
        }
        foreach (var id in _objects.Keys)
          if (!current.ContainsKey(id)) _changedObjects.Add(id);

        double tolerance = Math.Max(_doc.ModelAbsoluteTolerance, RhinoMath.ZeroTolerance);
        if (tolerance != _tolerance) _changedObjects.UnionWith(current.Keys);
        if (_changedObjects.Count == 0)
        {
          ReportIfRequested();
          return;
        }
        RemoveOutdatedHighlights();
        var copies = CaptureFaces(current);
        var scan = new Scan(states, new HashSet<Guid>(_changedObjects), tolerance, _groups.Count,
          timer.ElapsedMilliseconds, new CancellationTokenSource());
        _pending = scan;
        _ = Task.Run(() => CheckOverlaps(scan,copies));
        _progressTimer.Start();
      }
      catch (Exception ex)
      {
        ReportFailure(ex);
      }
    }

    private async Task CheckOverlaps(Scan scan, List<FaceCopy> copies)
    {
      var cancellation = scan.Cancellation.Token;
      var timer = System.Diagnostics.Stopwatch.StartNew();
      FaceOverlapFinder.Result? result = null;
      Exception? failure = null;
      bool entered = false;
      try
      {
        await GeometryWorker.WaitAsync(cancellation).ConfigureAwait(false);
        entered = true;
        scan.Searching = true;
        timer.Restart();
        var faces = copies.Select(copy => new FaceOverlapFinder.FaceItem(copy.Reference, copy.Geometry.Faces[0])).ToArray();
        result = FaceOverlapFinder.Find(faces, scan.Tolerance * ConfiguredFaceCoincidenceToleranceFactor, scan.Tolerance,
          (first, second) => scan.Objects[first.ObjectId].Group != scan.Objects[second.ObjectId].Group &&
            (scan.Changed.Contains(first.ObjectId) || scan.Changed.Contains(second.ObjectId)),
          cancellation, scan.ReportProgress, scan.ReportOverlap, scan.Profile);
      }
      catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
      catch (Exception ex) { failure = ex; }
      finally
      {
        foreach (var copy in copies) copy.Geometry.Dispose();
        if (entered) GeometryWorker.Release();
      }
      long elapsed = timer.ElapsedMilliseconds;
      RhinoApp.InvokeOnUiThread((Action)(() => FinishScan(scan,result,failure,elapsed)));
    }

    private void FinishScan(Scan scan, FaceOverlapFinder.Result? result, Exception? failure, long elapsedMilliseconds)
    {
      bool canceled = scan.Cancellation.IsCancellationRequested;
      scan.Cancellation.Dispose();
      _pending = null;
      if (_disposed) return;
      StopProgress();
      if (canceled || scan.Tolerance != Math.Max(_doc.ModelAbsoluteTolerance, RhinoMath.ZeroTolerance))
      {
        RemoveOutdatedHighlights();
        _dirty = true;
        Refresh();
        return;
      }
      if (failure != null)
      {
        RemoveOutdatedHighlights();
        ReportFailure(failure);
        return;
      }
      if (result == null)
      {
        RemoveOutdatedHighlights();
        return;
      }

      // Only unchanged pairs survived invalidation; publish this snapshot on the document thread.
      _liveOverlapObjects.Clear();
      _overlappingPairs.UnionWith(result.OverlappingPairs);
      var overlaps = OverlappingObjectIds(_overlappingPairs);
      _objects.Clear();
      foreach (var (id, state) in scan.Objects) _objects.Add(id, state);
      _tolerance = scan.Tolerance;
      _changedObjects.Clear();
      _highlighter.SetObjects(overlaps);
      Log.Write("vMatch", $"overlap groups={scan.GroupCount} changed={scan.Changed.Count} " +
        $"faces={result.FaceCount} checks={result.PairChecks} surfaces={overlaps.Count} " +
        $"copy_ms={scan.CopyMilliseconds} elapsed={elapsedMilliseconds}ms background=true {scan.Profile}");
      ReportIfRequested();
    }

    private void UpdateProgress(object? sender, EventArgs e)
    {
      if (_disposed || _pending is not {} scan) return;
      if (!scan.Cancellation.IsCancellationRequested && scan.Tolerance != Math.Max(_doc.ModelAbsoluteTolerance, RhinoMath.ZeroTolerance))
        Invalidate();
      bool restarting = scan.Cancellation.IsCancellationRequested;
      if (restarting)
      {
        if (_liveOverlapObjects.Count > 0) RemoveOutdatedHighlights();
      }
      else if (!DeferUpdates)
      {
        bool changed = false;
        while (scan.NewOverlapObjects.TryDequeue(out Guid id)) changed |= _liveOverlapObjects.Add(id);
        if (changed) _highlighter.SetObjects(OverlappingObjectIds(_overlappingPairs).Concat(_liveOverlapObjects));
      }
      if (_disposed || !ReferenceEquals(_pending, scan)) return;

      var (completed, total) = scan.Progress;
      var elapsed = scan.Elapsed.Elapsed;
      string time = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
      string activity = restarting ? "Overlap recheck queued" : !scan.Searching ? "Overlap check queued" :
        total < 0 ? "Finding overlap candidates" : $"Overlaps {completed:N0}/{total:N0}";
      string label = $"{activity} | {time}";
      int value = restarting || total <= 0 ? 0 : (int)(completed * 100L / total);
      uint docSerial = _doc.RuntimeSerialNumber;
      if (!_ownsProgressMeter)
      {
        // Another Rhino operation may already own the meter. Never update or hide that meter.
        _ownsProgressMeter = StatusBar.ShowProgressMeter(docSerial, 0, 100, label,
          embedLabel:false, showPercentComplete:true) == 1;
        if (!_ownsProgressMeter) return;
        _progressLabel = null;
      }
      if (_progressLabel == label && _progressValue == value) return;
      StatusBar.UpdateProgressMeter(docSerial,label,value,absolute:true);
      _progressLabel = label;
      _progressValue = value;
    }

    private void StopProgress()
    {
      _progressTimer.Stop();
      if (!_ownsProgressMeter) return;
      _ownsProgressMeter = false;
      StatusBar.HideProgressMeter(_doc.RuntimeSerialNumber);
    }

    private void RemoveOutdatedHighlights()
    {
      bool removed = _overlappingPairs.RemoveWhere(pair =>
        _changedObjects.Contains(pair.First.ObjectId) || _changedObjects.Contains(pair.Second.ObjectId)) > 0;
      if (_liveOverlapObjects.Count > 0 || removed)
      {
        _liveOverlapObjects.Clear();
        _highlighter.SetObjects(OverlappingObjectIds(_overlappingPairs));
      }
    }

    private void Invalidate()
    {
      _dirty = true;
      _pending?.Cancellation.Cancel();
    }

    private void ReportIfRequested()
    {
      if (!_reportCount) return;
      _reportCount = false;
      RhinoApp.WriteLine("vMatch: Overlapping surfaces: {0}.", OverlappingObjectIds(_overlappingPairs).Count);
    }

    private void ReportFailure(Exception error)
    {
      if (_reportCount)
      {
        _reportCount = false;
        RhinoApp.WriteLine("vMatch: Could not check overlaps. See the diagnostic log.");
      }
      Log.Write("vMatch", $"overlap detection failed: {error.Message}");
    }

    private static Dictionary<Guid, (RhinoObject Object, int Group)> SurfaceObjects(
      RhinoDoc doc, IReadOnlyCollection<int> groups)
    {
      var objects = new Dictionary<Guid, (RhinoObject, int)>();
      foreach (int group in groups)
        foreach (var obj in doc.Groups.GroupMembers(group) ?? Array.Empty<RhinoObject>())
          if (!obj.IsDeleted && !obj.IsHidden && obj.IsValid &&
              obj.Geometry is Brep or Extrusion or Surface)
            objects.TryAdd(obj.Id, (obj, group));
      return objects;
    }

    private static HashSet<Guid> OverlappingObjectIds(IEnumerable<FaceOverlapFinder.FacePair> pairs) =>
      pairs.SelectMany(pair => new[] { pair.First.ObjectId, pair.Second.ObjectId }).ToHashSet();

    private static List<FaceCopy> CaptureFaces(Dictionary<Guid, (RhinoObject Object, int Group)> objects)
    {
      var faces = new List<FaceCopy>();
      try
      {
        foreach (var (id, entry) in objects)
        {
          var geometry = entry.Object.Geometry;
          using var converted = geometry switch
          {
            Extrusion extrusion => extrusion.ToBrep(),
            Surface surface => surface.ToBrep(),
            _ => null
          };
          var brep = geometry as Brep ?? converted;
          if (brep == null) continue;
          foreach (var face in brep.Faces)
            faces.Add(new FaceCopy(new(id, face.FaceIndex), face.DuplicateFace(duplicateMeshes:false)));
        }
        return faces;
      }
      catch
      {
        foreach (var copy in faces) copy.Geometry.Dispose();
        throw;
      }
    }

    private bool IsTracked(RhinoObject? obj) =>
      obj?.Document?.RuntimeSerialNumber == _doc.RuntimeSerialNumber &&
      (obj.Attributes.GetGroupList() ?? Array.Empty<int>()).Any(_groups.Contains);

    private void OnObjectChanged(object? sender, RhinoObjectEventArgs e)
    {
      if (IsTracked(e.TheObject))
      {
        _changedObjects.Add(e.TheObject.Id);
        Invalidate();
      }
    }

    private void OnObjectReplaced(object? sender, RhinoReplaceObjectEventArgs e)
    {
      if (IsTracked(e.OldRhinoObject) || IsTracked(e.NewRhinoObject))
      {
        if (e.OldRhinoObject != null) _changedObjects.Add(e.OldRhinoObject.Id);
        if (e.NewRhinoObject != null) _changedObjects.Add(e.NewRhinoObject.Id);
        Invalidate();
      }
    }

    private void OnAttributesChanged(object? sender, RhinoModifyObjectAttributesEventArgs e)
    {
      if (e.Document.RuntimeSerialNumber == _doc.RuntimeSerialNumber &&
          ((e.OldAttributes.GetGroupList() ?? Array.Empty<int>()).Any(_groups.Contains) || IsTracked(e.RhinoObject)))
      {
        _changedObjects.Add(e.RhinoObject.Id);
        Invalidate();
      }
    }

    private void OnIdle(object? sender, EventArgs e)
    {
      if (_dirty) Refresh();
    }

    public void Dispose()
    {
      if (_disposed) return;
      _disposed = true;
      _pending?.Cancellation.Cancel();
      StopProgress();
      _progressTimer.Dispose();
      RhinoDoc.AddRhinoObject -= OnObjectChanged;
      RhinoDoc.DeleteRhinoObject -= OnObjectChanged;
      RhinoDoc.UndeleteRhinoObject -= OnObjectChanged;
      RhinoDoc.ReplaceRhinoObject -= OnObjectReplaced;
      RhinoDoc.ModifyObjectAttributes -= OnAttributesChanged;
      RhinoApp.Idle -= OnIdle;
      _groups.Clear();
      _objects.Clear();
      _changedObjects.Clear();
      _overlappingPairs.Clear();
      _liveOverlapObjects.Clear();
      _highlighter.Dispose();
    }
  }
}
