using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Input;
using Rhino.Input.Custom;

namespace vTools.Commands;

/// <summary>Inspects saved Rhino History links without changing the drawing.</summary>
public sealed class vHistory : vToolsCommand
{
  // Defaults and customizable constants
  private const string PickPrompt = "Click an object to trace History; Enter to finish"; // One whole object per click.

  public override string EnglishName => "vHistory";

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    using var inputs = new PreviewDisplay.ObjectHighlighter(doc) { RedrawOnChange = false };
    using var dependents = new PreviewDisplay.ObjectHighlighter(doc, PreviewDisplay.HistoryWarningStyle) { RedrawOnChange = false };
    var selection = doc.Objects.GetSelectedObjects(true, false).Select(obj => obj.Id).ToHashSet();
    using var picker = new GetObject
    {
      GeometryFilter = ObjectType.AnyObject,
      SubObjectSelect = false,
      GroupSelect = false,
      OneByOnePostSelect = true,
      AlreadySelectedObjectSelect = true,
      DeselectAllBeforePostSelect = false
    };
    picker.SetCommandPrompt(PickPrompt);
    picker.EnablePreSelect(false, true);
    picker.EnableHighlight(false);
    picker.EnableSelPrevious(false);
    picker.EnableUnselectObjectsOnExit(false);
    picker.AcceptNothing(true);

    try
    {
      if (selection.Count > 0)
        ShowLinks(selection);
      while (true)
      {
        var result = picker.Get();
        if (result != GetResult.Object)
          return result is GetResult.Cancel or GetResult.Nothing ? Result.Success : picker.CommandResult();

        using var reference = picker.Object(0);
        if (reference.Object() is not { } obj)
          continue;
        if (!selection.Contains(obj.Id) && obj.IsSelected(false) != 0)
          obj.Select(false);
        ShowLinks(new HashSet<Guid> { obj.Id });
      }
    }
    finally
    {
      inputs.SetObjects([]);
      dependents.SetObjects([]);
      doc.Views.Redraw();
    }

    void ShowLinks(IReadOnlySet<Guid> roots)
    {
      var upstream = Trace(doc, roots, obj => obj.HistoryParents());
      var downstream = Trace(doc, roots, obj => LiveChildren(doc, obj));
      upstream.ExceptWith(downstream);
      var visibleInputs = upstream.Where(IsVisible).ToArray();
      var visibleDependents = downstream.Where(IsVisible).ToArray();
      inputs.SetObjects(visibleInputs);
      dependents.SetObjects(visibleDependents);
      doc.Views.Redraw();

      var hidden = upstream.Count + downstream.Count - visibleInputs.Length - visibleDependents.Length;
      var hiddenMessage = hidden == 0 ? "" : $" {hidden} hidden.";
      RhinoApp.WriteLine(upstream.Count + downstream.Count == 0
        ? "vHistory: No linked objects."
        : $"vHistory: {upstream.Count} {(upstream.Count == 1 ? "input" : "inputs")}, " +
          $"{downstream.Count} {(downstream.Count == 1 ? "dependent" : "dependents")}.{hiddenMessage}");
    }

    bool IsVisible(Guid id) => doc.Objects.FindId(id)?.Visible == true;
  }

  private static IEnumerable<Guid> LiveChildren(RhinoDoc doc, RhinoObject parent)
  {
    foreach (var id in parent.HistoryChildren() ?? [])
      if (doc.Objects.FindId(id) is { IsDeleted: false } child && child.HasHistoryRecord() &&
          child.HistoryParents()?.Contains(parent.Id) == true)
        yield return id;
  }

  private static HashSet<Guid> Trace(RhinoDoc doc, IReadOnlySet<Guid> roots, Func<RhinoObject, IEnumerable<Guid>?> links)
  {
    var visited = new HashSet<Guid>(roots);
    var found = new HashSet<Guid>();
    var pending = new Queue<Guid>(roots);
    while (pending.TryDequeue(out var id))
    {
      if (doc.Objects.FindId(id) is not { IsDeleted: false } obj)
        continue;
      if (!roots.Contains(id))
        found.Add(id);
      foreach (var linkedId in links(obj) ?? [])
        if (linkedId != Guid.Empty && visited.Add(linkedId))
          pending.Enqueue(linkedId);
    }
    return found;
  }
}
