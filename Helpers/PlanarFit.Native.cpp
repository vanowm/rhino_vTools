#define RHINO_V6_READY
#include "RhinoSdkStdafxPreamble.h"
#include <ole2.h>
#include <commdlg.h>
#pragma warning(push)
#pragma warning(disable : 4251)
#include "RhinoSdk.h"
#pragma warning(pop)
#include "rhinoSdkPlugInLinkingPragmas.h"
#include <memory>

namespace
{
int ExactBounds(const ON_Geometry* geometry, const ON_Xform& transform, double* bounds) noexcept
{
  if (!geometry)
    return 0;

  try
  {
    // Keep the original operation order; passing the transform to GetTightBoundingBox can change a fit tie.
    std::unique_ptr<ON_Geometry> copy(geometry->Duplicate());
    ON_BoundingBox box;
    if (!copy || !copy->Transform(transform) || !copy->GetTightBoundingBox(box) || !box.IsValid())
      return 0;
    bounds[0] = box.m_min.x;
    bounds[1] = box.m_min.y;
    bounds[2] = box.m_min.z;
    bounds[3] = box.m_max.x;
    bounds[4] = box.m_max.y;
    bounds[5] = box.m_max.z;
    return 1;
  }
  catch (...)
  {
    return 0;
  }
}
}

extern "C" __declspec(dllexport) int __cdecl VToolsPlanarFit_CurveBounds(
  const ON_Geometry* geometry, const double* matrix, double* bounds) noexcept
{
  if (!matrix || !bounds)
    return 0;
  return ExactBounds(geometry, ON_Xform(matrix), bounds);
}

extern "C" __declspec(dllexport) int __cdecl VToolsFitBox_GeometryBounds(
  const ON_Geometry* const* objects, int count, const double* matrix, double* bounds, unsigned char* valid) noexcept
{
  if (!objects || count <= 0 || !matrix || !bounds || !valid)
    return 0;
  const ON_Xform transform(matrix);
  for (int i = 0; i < count; ++i)
    valid[i] = static_cast<unsigned char>(ExactBounds(objects[i], transform, bounds + 6 * i));
  return 1;
}
