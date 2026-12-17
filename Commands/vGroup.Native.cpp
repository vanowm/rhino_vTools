#define RHINO_V6_READY
#include "RhinoSdkStdafxPreamble.h"
#include <ole2.h>
#include <commdlg.h>
#pragma warning(push)
#pragma warning(disable : 4251) // Rhino SDK headers export classes with private template members.
#include "RhinoSdk.h"
#pragma warning(pop)
#include "rhinoSdkPlugInLinkingPragmas.h"
#include <cmath>

namespace
{
constexpr double LengthFractionalTolerance = 1.0e-8; // Fractional precision used by RhinoCommon Curve.GetLength().
constexpr double UseManagedLength = -1.0; // Per-curve sentinel for an unavailable native measurement.
struct ChainCurveMeasurement
{
  double length;
  double start[3];
  double end[3];
};
static_assert(sizeof(ChainCurveMeasurement) == 7 * sizeof(double), "Unexpected chain measurement layout.");
}

extern "C" __declspec(dllexport) int __cdecl VToolsGroup_MeasureChainCurves(
  const ON_Curve* const* curves, int count, ChainCurveMeasurement* measurements) noexcept
{
  if (!curves || count <= 0 || !measurements)
    return 0;

  int measured = 0;
  for (int i = 0; i < count; ++i)
  {
    auto& result = measurements[i];
    result.length = UseManagedLength;
    const auto* curve = curves[i];
    if (!curve)
      continue;
    try
    {
      double length = 0;
      if (!curve->GetLength(&length, LengthFractionalTolerance) || !std::isfinite(length) || length < 0)
        continue;
      const auto start = curve->PointAtStart();
      const auto end = curve->PointAtEnd();
      if (!start.IsValid() || !end.IsValid())
        continue;
      result = { length, { start.x, start.y, start.z }, { end.x, end.y, end.z } };
      ++measured;
    }
    catch (...)
    {
      // Leave this curve to RhinoCommon without discarding other measured curves.
    }
  }
  return measured;
}
