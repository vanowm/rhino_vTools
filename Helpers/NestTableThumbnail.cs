using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using Color = System.Drawing.Color;
using Size = Eto.Drawing.Size;

namespace vTools;

internal static class NestTableThumbnail
{
  // Thumbnail defaults (keep the original settings keys for saved profiles).
  [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.PlotTablePreviewWidth","Width of table picker previews in logical pixels (48 to 384). Applies when a picker next opens.",ApplyOnNextUse=true)]
  private const int DefaultWidth=360; // Default width in logical pixels.
  [CommandDefault("vExportPatternSmith","vTools.Commands.vExportPatternSmith.PlotTablePreviewHeight","Height of table picker previews in logical pixels (24 to 160). Applies when a picker next opens.",ApplyOnNextUse=true)]
  private const int DefaultHeight=100; // Default height in logical pixels.
  private const int MinWidth=48,MaxWidth=384,MinHeight=24,MaxHeight=160; // Inclusive logical-pixel limits.
  internal const int RowGap=3; // Logical pixels between adjacent thumbnails, outside the image.
  private const double Stroke=1.1,PixelError=0.5; // Stroke width and curve approximation error in logical pixels.
  private const double CurveAngle=0.2; // Positive tessellation angle tolerance in radians.
  private static readonly Color Background=Color.FromArgb(167,171,175); // Opaque neutral background behind original part colors.

  internal static Size PickerSize()=>new(
    Math.Clamp(CommandDefaults.Get("vExportPatternSmith","vTools.Commands.vExportPatternSmith.PlotTablePreviewWidth",DefaultWidth),MinWidth,MaxWidth),
    Math.Clamp(CommandDefaults.Get("vExportPatternSmith","vTools.Commands.vExportPatternSmith.PlotTablePreviewHeight",DefaultHeight),MinHeight,MaxHeight));

  internal readonly record struct Layout(BoundingBox Content,Size Size,double ScaleX,double ScaleY)
  {
    internal System.Windows.Point Pixel(double x,double y)=>new((x-Content.Min.X)*ScaleX,(Content.Max.Y-y)*ScaleY);
    internal Rect Frame=>new(0,0,Size.Width,Size.Height);
  }

  internal static Layout Fit(BoundingBox content,Size size)
  {
    double width=content.Max.X-content.Min.X,height=content.Max.Y-content.Min.Y;
    double horizontal=width>0?size.Width/width:double.PositiveInfinity;
    double vertical=height>0?size.Height/height:horizontal;
    return new(content,size,Math.Min(vertical,horizontal),vertical);
  }

  internal static ImageSource? Render(RhinoDoc doc,IEnumerable<RhinoObject> members,Plane plane,Size size)=>
    Render(members.OfType<CurveObject>().Where(obj=>!obj.IsDeleted&&obj.Visible&&
      !NestTableMetadata.HasDecorationRole(obj.Attributes)&&!NestTableMetadata.IsTableBorder(doc,obj))
      .Select(obj=>(obj.CurveGeometry,obj.Attributes.DrawColor(doc))),plane,doc.ModelAbsoluteTolerance,size);

  internal static ImageSource? Render(IEnumerable<(Curve Curve,Color Color)> geometry,Plane plane,double modelTolerance,Size size)
  {
    try
    {
      var curves=geometry.ToArray();
      var bounds=BoundingBox.Empty;
      foreach(var (curve,_) in curves)bounds.Union(curve.GetBoundingBox(plane));
      if(!bounds.IsValid)return null;
      var fit=Fit(bounds,size);
      if(!double.IsFinite(fit.ScaleY)||fit.ScaleY<=0||!double.IsFinite(fit.ScaleX)||fit.ScaleX<=0)return null;
      System.Windows.Point Pixel(Point3d world)
      {
        plane.ClosestParameter(world,out double x,out double y);
        return fit.Pixel(x,y);
      }
      static SolidColorBrush Brush(Color color)=>new(System.Windows.Media.Color.FromRgb(color.R,color.G,color.B));
      var drawing=new DrawingGroup();
      double tolerance=Math.Max(modelTolerance,PixelError/fit.ScaleY);
      var pens=new Dictionary<Color,Pen>();
      using(var canvas=drawing.Open())
      {
        canvas.DrawRectangle(Brush(Background),null,fit.Frame);
        foreach(var (curve,color) in curves)
        {
          if(!curve.TryGetPolyline(out var points))
          {
            using var sample=curve.ToPolyline(tolerance,CurveAngle,0,0);
            if(sample==null||!sample.TryGetPolyline(out points))continue;
          }
          if(points.Count<2)continue;
          var path=new StreamGeometry();
          using(var line=path.Open())
          {
            line.BeginFigure(Pixel(points[0]),false,false);
            line.PolyLineTo(points.Skip(1).Select(Pixel).ToArray(),true,false);
          }
          path.Freeze();
          if(!pens.TryGetValue(color,out var pen))pens[color]=pen=new(Brush(color),Stroke);
          canvas.DrawGeometry(null,pen,path);
        }
      }
      drawing.ClipGeometry=new RectangleGeometry(fit.Frame);
      var image=new DrawingImage(drawing);image.Freeze();return image;
    }
    catch(Exception ex)
    {
      Log.Write(nameof(NestTableThumbnail),"could not draw a table preview: {0}",ex.Message);
      return null;
    }
  }

  internal static Eto.Forms.GridColumn AddGridPreview(Eto.Forms.GridView grid,int valueIndex,Size size,int? columnIndex=null)
  {
    grid.RowHeight=size.Height+RowGap;
    var column=new Eto.Forms.GridColumn
    {
      HeaderText="Preview",Width=size.Width,Resizable=false,
      DataCell=new Eto.Forms.TextBoxCell {Binding=Eto.Forms.Binding.Delegate<Eto.Forms.GridItem,string>(_=>string.Empty)}
    };
    if(columnIndex is int index)grid.Columns.Insert(index,column);else grid.Columns.Add(column);
    BindGridPreview(column,valueIndex,size);
    return column;
  }

  private static void BindGridPreview(Eto.Forms.GridColumn column,int valueIndex,Size size)
  {
    if(column.ControlObject is not DataGridColumn native)return;
    var image=new FrameworkElementFactory(typeof(Image));
    image.SetValue(FrameworkElement.WidthProperty,(double)size.Width);
    image.SetValue(FrameworkElement.HeightProperty,(double)size.Height);
    image.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
    image.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
    image.SetBinding(Image.SourceProperty,new Binding {Converter=new GridPreviewConverter(valueIndex)});
    var style=new Style(typeof(DataGridCell),native.CellStyle);
    style.Setters.Add(new Setter(Control.TemplateProperty,new ControlTemplate(typeof(DataGridCell)){VisualTree=image}));
    native.CellStyle=style;
  }

  private sealed class GridPreviewConverter(int valueIndex):IValueConverter
  {
    public object? Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
      value is Eto.Forms.GridItem row&&row.Values[valueIndex] is Lazy<ImageSource?> image?image.Value:null;
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
  }
}

internal static class NestTablePickerHover
{
  internal static void WatchDropDown(Eto.Forms.DropDown picker,Action<int> onHover,bool flush=false)
  {
    if(picker.ControlObject is not ComboBox native)return;
    var style=new Style(typeof(ComboBoxItem),native.ItemContainerStyle??native.TryFindResource(typeof(ComboBoxItem)) as Style);
    if(flush)
    {
      style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(0)));
      native.Padding=new Thickness(0);
    }
    int hovered=-1;
    ComboBoxItem? hoveredItem=null;
    void Report(ComboBoxItem? item)
    {
      hoveredItem=item;
      int index=item==null?-1:native.ItemContainerGenerator.IndexFromContainer(item);
      if(hovered==index)return;
      hovered=index;onHover(index);
    }
    void Hover(object sender,MouseEventArgs e)
    {
      if(native.IsDropDownOpen&&sender is ComboBoxItem item)Report(item);
    }
    void Leave(object sender,MouseEventArgs e)
    {
      if(sender is not ComboBoxItem item||!ReferenceEquals(item,hoveredItem))return;
      // A move across adjacent rows should go straight to the new row.
      native.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
      {
        if(ReferenceEquals(item,hoveredItem)&&!item.IsMouseOver)Report(null);
      }));
    }
    style.Setters.Add(new EventSetter(UIElement.MouseEnterEvent,new MouseEventHandler(Hover)){HandledEventsToo=true});
    style.Setters.Add(new EventSetter(UIElement.MouseMoveEvent,new MouseEventHandler(Hover)){HandledEventsToo=true});
    style.Setters.Add(new EventSetter(UIElement.MouseLeaveEvent,new MouseEventHandler(Leave)){HandledEventsToo=true});
    native.ItemContainerStyle=style;
    native.DropDownClosed+=(_,_)=>Report(null);
    native.Unloaded+=(_,_)=>Report(null);
  }

  internal static void WatchGrid(Eto.Forms.GridView grid,Action<object?> onHover)
  {
    if(grid.ControlObject is not DataGrid native)return;
    object? hovered=null;
    void Report(object? row)
    {
      if(ReferenceEquals(hovered,row))return;
      hovered=row;onHover(row);
    }
    native.AddHandler(UIElement.MouseMoveEvent,new MouseEventHandler((_,e)=>
    {
      var row=e.OriginalSource is DependencyObject source?ItemsControl.ContainerFromElement(native,source) as DataGridRow:null;
      Report(row?.Item);
    }),true);
    native.MouseLeave+=(_,_)=>Report(null);
    native.Unloaded+=(_,_)=>Report(null);
  }
}
