#define RHINO_V6_READY
#include "RhinoSdkStdafxPreamble.h"
#include <ole2.h>
#include <commdlg.h>
#pragma warning(push)
#pragma warning(disable : 4251) // Rhino SDK headers export classes with private template members.
#include "RhinoSdk.h"
#pragma warning(pop)
#include "rhinoSdkPlugInLinkingPragmas.h"
#include <algorithm>
#include <cmath>
#include <limits>

namespace
{
constexpr double ArcLengthFractionalTolerance = 1.0e-8; // Fractional precision of RhinoCommon's normalized arc-length query.
constexpr double DistanceRoundoffFactor = 64.0; // Relative roundoff band in double epsilon units; defer boundary cases to RhinoCommon.
enum class CoverageResult : int { UseManaged, Covered, NotCovered }; // Must match the managed interop enum.
}

extern "C" __declspec(dllexport) int __cdecl VToolsOverlap_CheckCoverage(
  const ON_Curve* source, const ON_Curve* target, int samples, double tolerance) noexcept
{
  if (!source || !target || samples <= 0 || !std::isfinite(tolerance) || tolerance < 0)
    return static_cast<int>(CoverageResult::UseManaged);

  try
  {
    for (int i = 0; i <= samples; ++i)
    {
      double sourceParameter = 0.0;
      if (!source->GetNormalizedArcLengthPoint(static_cast<double>(i) / samples, &sourceParameter, ArcLengthFractionalTolerance))
        continue;
      const auto point = source->PointAt(sourceParameter);
      if (!point.IsValid())
        continue;

      double targetParameter = 0.0;
      if (!target->GetClosestPoint(point, &targetParameter))
        return static_cast<int>(CoverageResult::NotCovered);
      const auto projected = target->PointAt(targetParameter);
      if (!projected.IsValid())
        return static_cast<int>(CoverageResult::UseManaged);

      const auto distance = point.DistanceTo(projected);
      const auto band = DistanceRoundoffFactor * std::numeric_limits<double>::epsilon() * (std::max)(distance, tolerance);
      if (!std::isfinite(distance) || std::abs(distance - tolerance) <= band)
        return static_cast<int>(CoverageResult::UseManaged);
      if (distance > tolerance)
        return static_cast<int>(CoverageResult::NotCovered);
    }
    return static_cast<int>(CoverageResult::Covered);
  }
  catch (...)
  {
    return static_cast<int>(CoverageResult::UseManaged);
  }
}
