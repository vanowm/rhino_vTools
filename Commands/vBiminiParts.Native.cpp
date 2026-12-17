#define RHINO_V6_READY
#include "RhinoSdkStdafxPreamble.h"
#include <ole2.h>
#include <commdlg.h>
#pragma warning(push)
#pragma warning(disable : 4251)
#include "RhinoSdk.h"
#pragma warning(pop)
#include "rhinoSdkPlugInLinkingPragmas.h"
#include <cmath>
#include <limits>

extern "C" __declspec(dllexport) int __cdecl VToolsBimini_PocketClearance(const ON_Geometry* geometry,
  const double* values,int count,const double* vector,double clearance,int steps,double travel,
  double* result,int* checks) noexcept
{
  try
  {
    auto* seam=ON_Curve::Cast(geometry);
    if(!seam||count<=0||!values||!vector||!result||!checks||steps<0||
       !std::isfinite(clearance)||clearance<0||!std::isfinite(travel)||travel<0)return 0;
    const ON_3dVector direction(vector[0],vector[1],vector[2]);
    if(!direction.IsValid())return 0;
    ON_BoundingBox box;
    bool reject=false;
    if(clearance>0)
    {
      // Outside the padded box, no point on the seam can violate the clearance.
      box=seam->BoundingBox();
      if(box.IsValid())
      {
        const double inf=std::numeric_limits<double>::infinity();
        for(int i=0;i<3;++i)
        {
          box.m_min[i]=std::nextafter(box.m_min[i]-clearance,-inf);
          box.m_max[i]=std::nextafter(box.m_max[i]+clearance,inf);
        }
        reject=box.IsValid();
      }
    }
    for(int i=0;i<count;i++)
      if(!ON_3dPoint(values[i*3],values[i*3+1],values[i*3+2]).IsValid())return 0;

    double lo=0,hi=travel;
    int queries=0;
    for(int pass=0;pass<steps;pass++)
    {
      double move=(lo+hi)*0.5;
      bool close=false;
      for(int i=0;i<count;i++)
      {
        const ON_3dPoint point(values[i*3],values[i*3+1],values[i*3+2]);
        const auto moved=point+move*direction;
        if(!moved.IsValid())return 0;
        if(reject&&(moved.x<box.m_min.x||moved.x>box.m_max.x||
                    moved.y<box.m_min.y||moved.y>box.m_max.y||
                    moved.z<box.m_min.z||moved.z>box.m_max.z))continue;
        double t=0;
        ++queries;
        if(!seam->GetClosestPoint(moved,&t))return 0;
        const auto nearest=seam->PointAt(t);
        if(!nearest.IsValid())return 0;
        if(moved.DistanceTo(nearest)<clearance){close=true;break;}
      }
      if(close)lo=move;else hi=move;
    }
    *result=(lo+hi)*0.5;
    *checks=queries;
    return 1;
  }
  catch(...){return 0;}
}
