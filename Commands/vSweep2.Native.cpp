#define RHINO_V6_READY
#include "RhinoSdkStdafxPreamble.h"
#include <ole2.h>
#include <commdlg.h>
#include <algorithm>
#include <vector>
#pragma warning(push)
#pragma warning(disable : 4251) // Rhino SDK headers export classes with private template members.
#include "RhinoSdk.h"
#pragma warning(pop)
#include "rhinoSdkPlugInLinkingPragmas.h"
#include "vSweep2.Native.h"

namespace
{
using namespace Sweep2History;

// Keep these values in sync with the managed interop result enum.
enum class ApplyResult : int
{
  Success = 0,
  InvalidSource,
  UnsupportedHistory,
  DownstreamHistory,
  NativeReplayFailed,
  CouldNotPrepare,
  ReplaceFailed,
  OrientationRestored,
  HistoryRestored,
  ReplayRestored,
  RestoreFailed,
  DownstreamHistoryRestored
};

enum class HistoryKind : int { Other, Native, Integrated, Legacy };
enum class Action : int { FlipNew, Migrate, Toggle };
constexpr int LegacyManagedSweepVersion = 1; // History layout from the original managed sweep.
constexpr int LegacyManagedLinkedVersion = 2; // History layout for visible copies linked to hidden sweeps.

struct DependentHistory
{
  ON_UUID objectId;
  ON_UUID recordId;
  bool missingInputs;
};

std::vector<DependentHistory> CaptureLiveDependents(const CRhinoObject& source, CRhinoDoc& doc)
{
  ON_SimpleArray<ON_UUID> candidates;
  doc.m_history_record_table.GetHistoryDescendants(&source, candidates);
  const auto sourceId = source.Attributes().m_uuid;
  ON_UuidList seen;
  std::vector<DependentHistory> live;
  live.reserve(candidates.Count());
  // The genealogy can outlive a deleted object or a changed History record.
  for (int i = 0; i < candidates.Count(); ++i)
  {
    const auto& id = candidates[i];
    const auto* dependent = doc.LookupObject(id);
    const auto* record = dependent && !dependent->IsDeleted() ? dependent->HistoryRecord() : nullptr;
    if (!record || 0 == ON_UuidCompare(id, sourceId) || !seen.AddUuid(id))
      continue;
    ON_UuidList inputs;
    record->GetAntecedents(inputs);
    if (inputs.FindUuid(sourceId))
      live.push_back({ id, record->HistoryRecordId(), record->MissingAntecedents() });
  }
  std::sort(live.begin(), live.end(), [](const auto& a, const auto& b)
    { return ON_UuidCompare(a.objectId, b.objectId) < 0; });
  return live;
}

bool HasExpectedDependents(const CRhinoObject& source, const std::vector<DependentHistory>& expected,
                           CRhinoDoc& doc)
{
  const auto current = CaptureLiveDependents(source, doc);
  return std::equal(expected.begin(), expected.end(), current.begin(), current.end(), [](const auto& a, const auto& b)
    {
      return 0 == ON_UuidCompare(a.objectId, b.objectId) && 0 == ON_UuidCompare(a.recordId, b.recordId) &&
        a.missingInputs == b.missingInputs;
    });
}

HistoryKind Classify(const CRhinoHistoryRecord* record, const CRhinoCommand* nativeSweep)
{
  if (!record)
    return HistoryKind::Other;
  const auto owner = record->m_hr.m_command_id;
  if (0 == ON_UuidCompare(owner, ManagedCommandId))
    return record->HistoryVersion() == LegacyManagedSweepVersion || record->HistoryVersion() == LegacyManagedLinkedVersion
      ? HistoryKind::Other : HistoryKind::Integrated;
  if (0 == ON_UuidCompare(owner, LegacyCommandId))
    return HistoryKind::Legacy;
  return nativeSweep && 0 == ON_UuidCompare(owner, nativeSweep->CommandId()) ? HistoryKind::Native : HistoryKind::Other;
}

ApplyResult Apply(CRhinoDoc& doc, const CRhinoObject& source, Action action)
{
  auto* nativeSweep = RhinoApp().FindCommand(NativeSweepName);
  auto* managedSweep = RhinoApp().FindCommand(ManagedSweepName);
  const auto* original = ON_Brep::Cast(source.Geometry());
  const auto* record = source.HistoryRecord();
  if (!original || source.IsReference() || original->IsSolid() || !record)
    return ApplyResult::InvalidSource;
  if (!nativeSweep || !managedSweep || 0 != ON_UuidCompare(managedSweep->CommandId(), ManagedCommandId))
    return ApplyResult::CouldNotPrepare;

  const auto oldOwner = record->m_hr.m_command_id;
  const auto kind = Classify(record, nativeSweep);
  const bool migrate = action == Action::Migrate;
  if (kind == HistoryKind::Other || (migrate && kind != HistoryKind::Legacy) ||
      (action == Action::FlipNew && kind != HistoryKind::Native) || !IsSingleSweepResult(*record, source))
    return ApplyResult::UnsupportedHistory;
  auto& nextOwner = kind == HistoryKind::Native || migrate ? *managedSweep : *nativeSweep;
  const auto nextOwnerId = nextOwner.CommandId();

  auto& historyTable = doc.m_history_record_table;
  const auto downstream = CaptureLiveDependents(source, doc);
  if (!downstream.empty() && action != Action::Toggle)
    return ApplyResult::DownstreamHistory;
  if (!ReplayReversed(*nativeSweep, *record, source))
    return ApplyResult::NativeReplayFailed;

  const ON_Brep before(*original);
  auto geometry = migrate ? std::make_unique<ON_Brep>(before) : ReversedBrep(before);
  auto previous = EditableHistory(*record);
  auto next = EditableHistory(*record);
  auto* historyManager = RhinoHistoryManager(&doc);
  if (!geometry || !previous || !next || !historyManager || !next->SetCommand(nextOwner))
    return ApplyResult::CouldNotPrepare;

  const auto id = source.Attributes().m_uuid;
  const auto version = record->HistoryVersion();
  ON_UuidList inputs;
  record->GetAntecedents(inputs);

  ScopedHistoryRecording recording(*historyManager);
  const auto* changed = ReplaceKeepingHistory(doc, source, *geometry);
  if (!changed)
    return ApplyResult::ReplaceFailed;

  ApplyResult rejected = ApplyResult::ReplayRestored;
  try
  {
    if (0 != ON_UuidCompare(changed->Attributes().m_uuid, id) || !HasExpectedOrientation(*changed, *geometry))
      rejected = ApplyResult::OrientationRestored;
    else if (!historyTable.CreateObjectHistory(const_cast<CRhinoObject*>(changed), *next) ||
             !HasExpectedHistory(*changed, nextOwnerId, version, inputs))
      rejected = ApplyResult::HistoryRestored;
    // Let Rhino update each dependent normally. Its own record and reference to this sweep must survive.
    else if (!HasExpectedDependents(*changed, downstream, doc))
      rejected = ApplyResult::DownstreamHistoryRestored;
    else if (CanReplay(nextOwner, *changed->HistoryRecord(), *changed))
      return ApplyResult::Success;
  }
  catch (...)
  {
    // Treat an exception during verification the same as a rejected replay.
  }

  try
  {
    const auto* restored = ReplaceKeepingHistory(doc, *changed, before);
    if (restored && 0 == ON_UuidCompare(restored->Attributes().m_uuid, id) &&
        HasExpectedOrientation(*restored, before) &&
        (HasExpectedHistory(*restored, oldOwner, version, inputs) ||
         (historyTable.CreateObjectHistory(const_cast<CRhinoObject*>(restored), *previous) &&
          HasExpectedHistory(*restored, oldOwner, version, inputs))) &&
        HasExpectedDependents(*restored, downstream, doc))
      return rejected;
  }
  catch (...)
  {
  }
  return ApplyResult::RestoreFailed;
}
}

extern "C" __declspec(dllexport) int __cdecl VToolsSweep2_HostMajor() noexcept
{
  return VTOOLS_SWEEP2_RHINO_MAJOR;
}

extern "C" __declspec(dllexport) int __cdecl VToolsSweep2_Apply(unsigned int document, const ON_UUID* id, int action) noexcept
{
  try
  {
    auto* doc = CRhinoDoc::FromRuntimeSerialNumber(document);
    const auto* source = doc && id ? doc->LookupObject(*id) : nullptr;
    if (!source || action < static_cast<int>(Action::FlipNew) || action > static_cast<int>(Action::Toggle))
      return static_cast<int>(ApplyResult::InvalidSource);
    return static_cast<int>(Apply(*doc, *source, static_cast<Action>(action)));
  }
  catch (...)
  {
    return static_cast<int>(ApplyResult::CouldNotPrepare);
  }
}

extern "C" __declspec(dllexport) int __cdecl VToolsSweep2_HistoryKind(unsigned int document, const ON_UUID* id) noexcept
{
  const auto* doc = CRhinoDoc::FromRuntimeSerialNumber(document);
  const auto* source = doc && id ? doc->LookupObject(*id) : nullptr;
  const auto* record = source ? source->HistoryRecord() : nullptr;
  return static_cast<int>(Classify(record, RhinoApp().FindCommand(Sweep2History::NativeSweepName)));
}

extern "C" __declspec(dllexport) int __cdecl VToolsSweep2_Replay(unsigned int document, const ON_UUID* id,
  const ON_UUID* historyId, ON_Brep* destination) noexcept
{
  try
  {
    const auto* doc = CRhinoDoc::FromRuntimeSerialNumber(document);
    const auto* source = doc && id ? doc->LookupObject(*id) : nullptr;
    const auto* record = source ? source->HistoryRecord() : nullptr;
    auto* nativeSweep = RhinoApp().FindCommand(Sweep2History::NativeSweepName);
    if (!destination || !historyId || !source || !record || !nativeSweep ||
        0 != ON_UuidCompare(record->HistoryRecordId(), *historyId) ||
        0 != ON_UuidCompare(record->m_hr.m_command_id, Sweep2History::ManagedCommandId) ||
        !Sweep2History::IsSingleSweepResult(*record, *source))
      return 0;

    auto reversed = Sweep2History::ReplayReversed(*nativeSweep, *record, *source);
    if (!reversed)
      return 0;
    *destination = *reversed;
    return 1;
  }
  catch (...)
  {
    return 0;
  }
}
