#define RHINO_V6_READY
#include "RhinoSdkStdafxPreamble.h"
#include <ole2.h>
#include <commdlg.h>
#pragma warning(push)
#pragma warning(disable : 4251) // Rhino SDK headers export classes with private template members.
#include "RhinoSdk.h"
#pragma warning(pop)
#include "rhinoSdkPlugInLinkingPragmas.h"

extern "C" __declspec(dllexport) int __cdecl VToolsUnroll_ProjectMateSamples(
  const ON_Curve* target, const double* points, int count, double* projected) noexcept
{
  if (!target || !points || !projected || count <= 0)
    return 0;

  try
  {
    for (int i = 0; i < count; ++i, points += 3, projected += 3)
    {
      const ON_3dPoint point(points[0], points[1], points[2]);
      double parameter = 0.0;
      if (!point.IsValid() || !target->GetClosestPoint(point, &parameter))
        return 0;
      const auto closest = target->PointAt(parameter);
      if (!closest.IsValid())
        return 0;
      projected[0] = closest.x;
      projected[1] = closest.y;
      projected[2] = closest.z;
    }
    return 1;
  }
  catch (...)
  {
    return 0;
  }
}
