using System;
using System.Globalization;
using System.Text;

namespace vTools
{
  internal static class NestTableMeasurements
  {
    // Table display increments, not geometry tolerances.
    internal const double DefaultDisplayWidthInches=60; // Physical inches across the display frame used in Rhino and export previews.
    internal const double DefaultDisplayLengthInches=315; // Physical inches along the display frame used in Rhino and export previews.
    internal const double DefaultSectionStartInches=39.875; // Physical inches from ruler zero to the first section divider.
    internal const double DefaultSectionSpacingInches=48.1875; // Physical inches between subsequent section dividers.
    private const int InchDenominator=16; // Fractions round up to sixteenths and display in lowest terms.
    internal const int YardDecimals=1; // Default yard display rounds up to a tenth.
    internal const int InchesPerYard=36; // Physical inches in one yard.
    private static readonly char[] SizeSeparators={'x','X','\u00d7'}; // Accept current and legacy dimension separators.
    private const string UpperFractionDigits="\u2070\u00b9\u00b2\u00b3\u2074\u2075\u2076\u2077\u2078\u2079"; // Compact numerator glyphs for 0 through 9.
    private const string LowerFractionDigits="\u2080\u2081\u2082\u2083\u2084\u2085\u2086\u2087\u2088\u2089"; // Compact denominator glyphs for 0 through 9.
    private const char CompactFractionSlash='\u2044'; // Unicode fraction slash used only in the Rhino display.

    internal static double CeilingUnits(double scaled)
    {
      if(double.IsNaN(scaled)||double.IsInfinity(scaled))return scaled;
      double whole=Math.Floor(scaled);
      // Avoid adding an increment to an exact measurement after unit conversion.
      if(whole>0&&scaled<=BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(whole)+2))return whole;
      return Math.Ceiling(scaled);
    }

    internal static int LastOccupiedSection(double length,double start,double spacing)
    {
      if(!(length>start)||!(spacing>0)||!(start>=0))return 0;
      // Ending on a divider does not use the section beyond it.
      return (int)Math.Min(int.MaxValue,CeilingUnits((length-start)/spacing));
    }

    internal static string Inches(double inches)
    {
      var culture=CultureInfo.InvariantCulture;
      double ticks=CeilingUnits(inches*InchDenominator);
      if(double.IsNaN(ticks)||double.IsInfinity(ticks)||ticks<0)return inches.ToString(culture);
      double whole=Math.Floor(ticks/InchDenominator);
      int numerator=(int)(ticks%InchDenominator),denominator=InchDenominator;
      if(numerator==0)return whole.ToString("0",culture);
      while((numerator&1)==0){numerator/=2;denominator/=2;}
      string fraction=numerator.ToString(culture)+"/"+denominator.ToString(culture);
      return whole==0?fraction:whole.ToString("0",culture)+" "+fraction;
    }

    internal static string Feet(double inches)
    {
      return FeetDisplay.FormatInches(inches,CultureInfo.InvariantCulture,decimals:0,roundUp:true);
    }

    internal static string CompactInches(double inches)
    {
      return CompactFraction(Inches(inches));
    }

    internal static string CompactFraction(string value)
    {
      int slash=value.IndexOf('/');
      if(slash<0)return value;
      int start=value.LastIndexOf(' ',slash)+1;
      var result=new StringBuilder();
      if(start>0)result.Append(value,0,start-1);
      for(int i=start;i<slash;i++)result.Append(UpperFractionDigits[value[i]-'0']);
      result.Append(CompactFractionSlash);
      for(int i=slash+1;i<value.Length;i++)result.Append(LowerFractionDigits[value[i]-'0']);
      return result.ToString();
    }

    internal static string PlainFractions(string text)
    {
      if(text.IndexOf(CompactFractionSlash)<0)return text;
      var result=new StringBuilder(text.Length);
      bool numerator=false;
      foreach(char value in text)
      {
        int digit=UpperFractionDigits.IndexOf(value);
        if(digit>=0)
        {
          if(!numerator&&result.Length>0&&result[result.Length-1]>='0'&&result[result.Length-1]<='9')result.Append(' ');
          result.Append((char)('0'+digit));
          numerator=true;
        }
        else
        {
          digit=LowerFractionDigits.IndexOf(value);
          result.Append(digit>=0?(char)('0'+digit):value==CompactFractionSlash?'/':value);
          numerator=false;
        }
      }
      return result.ToString();
    }

    internal static string InchWidthSample(double inches)
    {
      return Inches(Math.Floor(inches)+1-1.0/InchDenominator);
    }

    internal static bool TryDimension(string text,out double inches)
    {
      var culture=CultureInfo.InvariantCulture;
      text=PlainFractions(text.Trim());
      if(FeetDisplay.IsMixedDimension(text))
      {
        int split=text.IndexOf('\'');
        inches=double.Parse(text.Substring(0,split),culture)*FeetDisplay.InchesPerFoot+
          double.Parse(text.Substring(split+1),culture);
        return !double.IsInfinity(inches);
      }
      if(double.TryParse(text.Replace(',','.'),NumberStyles.AllowDecimalPoint,culture,out inches))
        return inches>=0&&!double.IsInfinity(inches);
      inches=0;
      int slash=text.IndexOf('/');
      uint denominator,numerator;
      if(slash<1||!uint.TryParse(text.Substring(slash+1),NumberStyles.None,culture,out denominator)||denominator==0)return false;
      var leading=text.Substring(0,slash);
      int space=leading.LastIndexOf(' ');
      if(!uint.TryParse(leading.Substring(space+1),NumberStyles.None,culture,out numerator)||numerator>=denominator)return false;
      uint whole=0;
      if(space>=0&&!uint.TryParse(leading.Substring(0,space).TrimEnd(),NumberStyles.None,culture,out whole))return false;
      inches=whole+(double)numerator/denominator;
      return true;
    }

    internal static bool TrySize(string text,out double length,out double width)
    {
      length=width=0;
      var fields=text.Split(SizeSeparators);
      return fields.Length==2&&TryDimension(fields[0],out length)&&TryDimension(fields[1],out width);
    }
  }
}
