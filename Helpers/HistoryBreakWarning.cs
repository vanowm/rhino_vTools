using System;
using System.Collections.Generic;
using Rhino;
using Rhino.ApplicationSettings;
using Rhino.UI;

namespace vTools;

/// <summary>
/// Confirms direct document edits before they can break Rhino History.
/// Commands delegated to Rhino retain Rhino's native warning.
/// </summary>
internal static class HistoryBreakWarning
{
  internal static bool ConfirmEdits(RhinoDoc doc, string commandName, params Guid[] objectIds) =>
    ConfirmEdits(doc, commandName, (IEnumerable<Guid>)objectIds);

  internal static bool ConfirmEdits(RhinoDoc doc, string commandName, IEnumerable<Guid> objectIds)
  {
    if (!HistorySettings.BrokenRecordWarningEnabled || doc.Objects.HistoryRecordCount == 0)
      return true;

    var records = new HashSet<Guid>();
    var inspected = new HashSet<Guid>();
    foreach (var id in objectIds)
      if (id != Guid.Empty && inspected.Add(id))
        records.UnionWith(CaptureAffectedRecords(doc, id));
    return Confirm(doc, commandName, records);
  }

  internal static HashSet<Guid> CaptureAffectedRecords(RhinoDoc doc, Guid objectId)
  {
    var records = new HashSet<Guid>();
    if (!HistorySettings.BrokenRecordWarningEnabled)
      return records;

    var obj = doc.Objects.FindId(objectId);
    if (obj == null)
      return records;

    try
    {
      if (obj.HasHistoryRecord())
        records.Add(obj.Id);

      foreach (var childId in obj.HistoryChildren() ?? Array.Empty<Guid>())
      {
        var child = doc.Objects.FindId(childId);
        if (child?.HasHistoryRecord() == true)
          records.Add(childId);
      }
    }
    catch (Exception ex)
    {
      Log.Write("History", $"could not inspect {objectId}: {ex.Message}");
    }

    return records;
  }

  internal static bool Confirm(
    RhinoDoc doc,
    string commandName,
    IReadOnlyCollection<Guid> affectedRecords)
  {
    if (!HistorySettings.BrokenRecordWarningEnabled || affectedRecords.Count == 0)
      return true;

    var objectLabel = affectedRecords.Count == 1 ? "object" : "objects";
    var message = $"Continuing with {commandName} may break history on {affectedRecords.Count} {objectLabel}. Continue?";
    ShowMessageResult result;
    using (var highlight = new PreviewDisplay.ObjectHighlighter(doc, PreviewDisplay.HistoryWarningStyle))
    {
      highlight.SetObjects(affectedRecords);
      result = Dialogs.ShowMessage(
        message,
        $"Rhino {RhinoApp.Version.Major}  History Warning",
        ShowMessageButton.OKCancel,
        ShowMessageIcon.Warning);
    }

    var accepted = result == ShowMessageResult.OK;
    Log.Write("History",
      $"{commandName} pending records={affectedRecords.Count} accepted={accepted}");
    return accepted;
  }
}
