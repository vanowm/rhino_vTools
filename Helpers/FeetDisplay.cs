using System;
using System.Globalization;

namespace vTools
{
  internal static class FeetDisplay
  {
    // Display and settings defaults; input lengths for the formatter are physical inches.
    internal const int InchesPerFoot=12; // Fixed unit conversion, not a display setting.
    private const int MaximumInchDecimals=3; // Display 0 through 3 decimal places, dropping trailing zeroes.
    private static readonly string[] InchFormats={"0","0.#","0.##","0.###"}; // Decimal-inch formats for the supported precision range.
    internal const bool FeetAndInches=false; // true shows whole feet and decimal inches; false retains decimal feet.

#if !PATTERNSMITH_BUILDER
    internal const string SettingsSection="vSettings";
    internal const string SettingsKey="vTools.FeetDisplay.ShowFeetAndInches";
    [CommandDefault(SettingsSection,SettingsKey,
      "On: show feet as whole feet and decimal inches (for example, 123' 4.567).\nOff: retain decimal feet. Does not change the drawing units or existing text.",ApplyOnNextUse=true)]
    private const bool ShowFeetAndInches=FeetAndInches; // true shows feet and inches; false keeps decimal feet.
    private static readonly CommandDefaults.Reloadable<bool> EnabledSetting=new(()=>CommandDefaults.Get(SettingsSection,SettingsKey,ShowFeetAndInches));
    internal static bool Enabled=>EnabledSetting.Value;

    internal static string? ModelFeet(double length,Rhino.UnitSystem units,CultureInfo culture,bool roundUp=false)=>
      units==Rhino.UnitSystem.Feet&&Enabled?FormatInches(length*InchesPerFoot,culture,roundUp:roundUp):null;

    internal static string DocumentLength(Rhino.RhinoDoc doc,double length)=>
      ModelFeet(length,doc.ModelUnitSystem,CultureInfo.CurrentCulture)??doc.FormatNumber(length);
#endif

    internal static string FormatInches(double inches,CultureInfo culture,int decimals=MaximumInchDecimals,bool roundUp=false)
    {
      decimals=Math.Max(0,Math.Min(MaximumInchDecimals,decimals));
      double scale=Math.Pow(10,decimals),scaled=Math.Abs(inches)*scale;
      if(double.IsNaN(scaled)||double.IsInfinity(scaled))return inches.ToString(culture);
      if(roundUp)
      {
        double boundary=Math.Floor(scaled);
        // Don't add an increment to an already exact measurement because of scaling noise.
        if(boundary>0&&scaled<=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(boundary)+2))scaled=boundary;
        scaled=Math.Ceiling(scaled);
      }
      else scaled=Math.Round(scaled,MidpointRounding.AwayFromZero);
      double unitsPerFoot=InchesPerFoot*scale;
      double feet=Math.Floor(scaled/unitsPerFoot),remainder=scaled%unitsPerFoot/scale;
      return (inches<0&&scaled>0?"-":"")+feet.ToString("0",culture)+"' "+remainder.ToString(InchFormats[decimals],culture);
    }

    internal static bool IsMixedDimension(string value)
    {
      int apostrophe=value.IndexOf('\'');
      if(apostrophe<1)return false;
      double feet,inches;
      return double.TryParse(value.Substring(0,apostrophe).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out feet)
        &&!double.IsInfinity(feet)&&double.TryParse(value.Substring(apostrophe+1).Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out inches)
        &&inches>=0&&inches<InchesPerFoot;
    }
  }
}
