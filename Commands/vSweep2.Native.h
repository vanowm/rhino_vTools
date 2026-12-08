#pragma once

#include <memory>
#include <unordered_set>

namespace Sweep2History
{
constexpr wchar_t NativeSweepName[] = L"_Sweep2"; // English name of the built-in command used for replay.
constexpr wchar_t ManagedSweepName[] = L"_vSweep2"; // English name of the command that owns integrated flips.
const GUID LegacyCommandId = { 0xe58a5284, 0x34b3, 0x4637, { 0xb1, 0xe6, 0x8f, 0xfd, 0x6e, 0x72, 0x85, 0x5a } };
const GUID ManagedCommandId = { 0x54c9165a, 0x6efe, 0x48b5, { 0x8c, 0xe9, 0x28, 0x5a, 0xa9, 0x17, 0xfe, 0xc9 } };

class ReplayOutput final
{
public:
  explicit ReplayOutput(const CRhinoObject& source) : m_source(source)
  {
    auto& pair = results.AppendNew();
    pair.m_object[0] = const_cast<CRhinoObject*>(&source);
    pair.m_object[1] = nullptr;
  }

  ~ReplayOutput()
  {
    std::unordered_set<const CRhinoObject*> released;
    for (int i = 0; i < results.Count(); ++i)
    {
      const auto* replacement = results[i].m_object[1];
      if (replacement && released.insert(replacement).second &&
          replacement != &m_source && !replacement->Document())
        delete replacement;
    }
  }

  ReplayOutput(const ReplayOutput&) = delete;
  ReplayOutput& operator=(const ReplayOutput&) = delete;
  ON_SimpleArray<CRhinoObjectPair> results;

private:
  const CRhinoObject& m_source;
};

inline const ON_Brep* ReplayBrep(CRhinoCommand& owner, const CRhinoHistoryRecord& record,
                                const CRhinoObject& source, ReplayOutput& output)
{
  if (!owner.ReplayHistory(record, output.results) || output.results.Count() != 1 ||
      output.results[0].m_object[0] != &source)
    return nullptr;

  const auto* replacement = output.results[0].m_object[1];
  return replacement && replacement != &source && !replacement->Document()
    ? ON_Brep::Cast(replacement->Geometry()) : nullptr;
}

inline std::unique_ptr<ON_Brep> ReversedBrep(const ON_Brep& brep)
{
  if (brep.m_F.Count() == 0 || brep.IsSolid())
    return {};
  auto reversed = std::make_unique<ON_Brep>(brep);
  reversed->Flip();
  if (!reversed->IsValid() || reversed->m_F.Count() != brep.m_F.Count())
    return {};
  for (int i = 0; i < brep.m_F.Count(); ++i)
    if (reversed->m_F[i].m_bRev == brep.m_F[i].m_bRev)
      return {};
  return reversed;
}

inline std::unique_ptr<ON_Brep> ReplayReversed(CRhinoCommand& nativeSweep, const CRhinoHistoryRecord& record,
                                              const CRhinoObject& source)
{
  ReplayOutput output(source);
  const auto* replayed = ReplayBrep(nativeSweep, record, source, output);
  return replayed ? ReversedBrep(*replayed) : nullptr;
}

inline bool IsSingleSweepResult(const CRhinoHistoryRecord& record, const CRhinoObject& source)
{
  ON_SimpleArray<ON_UUID> descendants;
  return !record.MissingAntecedents() && record.GetDescendants(descendants) == 1 &&
    0 == ON_UuidCompare(descendants[0], source.Attributes().m_uuid);
}

inline bool HasExpectedHistory(const CRhinoObject& object, ON_UUID owner, int version, const ON_UuidList& inputs)
{
  const auto* record = object.HistoryRecord();
  if (!record || 0 != ON_UuidCompare(record->m_hr.m_command_id, owner) || record->HistoryVersion() != version ||
      !IsSingleSweepResult(*record, object))
    return false;
  ON_UuidList actual;
  record->GetAntecedents(actual);
  return actual == inputs;
}

inline std::unique_ptr<CRhinoHistory> EditableHistory(const CRhinoHistoryRecord& record)
{
  // CRhinoHistory(record) only borrows the attached record; SetCommand cannot edit it.
  auto copy = std::make_unique<ON_HistoryRecord>(record.m_hr);
  if (!copy->ClearId())
    return {};
  copy->m_descendants.Empty();
  auto* raw = copy.get();
  auto history = std::make_unique<CRhinoHistory>(raw);
  if (raw)
    return {};
  copy.release();
  return history;
}

class ScopedHistoryRecording final
{
public:
  explicit ScopedHistoryRecording(CRhinoHistoryManager& manager)
    : m_manager(manager), m_enabled(manager.HistoryRecordingEnabled())
  {
    if (!m_enabled)
      m_manager.EnableHistoryRecording(true);
  }

  ~ScopedHistoryRecording()
  {
    if (!m_enabled)
      m_manager.EnableHistoryRecording(false);
  }

  ScopedHistoryRecording(const ScopedHistoryRecording&) = delete;
  ScopedHistoryRecording& operator=(const ScopedHistoryRecording&) = delete;

private:
  CRhinoHistoryManager& m_manager;
  const bool m_enabled;
};

inline bool HasExpectedOrientation(const CRhinoObject& object, const ON_Brep& expected)
{
  const auto* actual = ON_Brep::Cast(object.Geometry());
  if (!actual || actual->m_F.Count() != expected.m_F.Count())
    return false;
  for (int i = 0; i < actual->m_F.Count(); ++i)
    if (actual->m_F[i].m_bRev != expected.m_F[i].m_bRev)
      return false;
  return true;
}

inline bool CanReplay(CRhinoCommand& owner, const CRhinoHistoryRecord& record, const CRhinoObject& source)
{
  ReplayOutput output(source);
  const auto* geometry = ReplayBrep(owner, record, source, output);
  return geometry && !geometry->IsSolid() && geometry->IsValid();
}

inline const CRhinoObject* ReplaceKeepingHistory(CRhinoDoc& doc, const CRhinoObject& source, const ON_Brep& geometry)
{
  const auto copyHistory = source.CopyHistoryOnReplace();
  const auto serial = source.RuntimeSerialNumber();
  source.SetCopyHistoryOnReplace(true);
  const auto* replacement = doc.ReplaceObject(CRhinoObjRef(&source), geometry);
  if (const auto* previous = CRhinoObject::FromRuntimeSerialNumber(doc.RuntimeSerialNumber(), serial))
    previous->SetCopyHistoryOnReplace(copyHistory);
  if (replacement)
    replacement->SetCopyHistoryOnReplace(copyHistory);
  return replacement;
}
}
