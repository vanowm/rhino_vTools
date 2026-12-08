using System.Globalization;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Eto.Forms;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Reference = vTools.MaterialLibrary.PatternSmithReference;
using Preset = vTools.MaterialLibrary.MaterialPreset;

namespace vTools;

/// <summary>Consistent catalog identity feedback for material lists and selectors.</summary>
internal static class MaterialAppearance
{
  // Appearance defaults
  [CommandDefault("vMaterialManager", "vTools.MaterialAppearance.PatternSmithColor", "Text color for PatternSmith-linked materials across material lists and selectors, including inactive selections. Active selection and hover colors retain native contrast.", "#FF0066CC")]
  private static readonly System.Drawing.Color DefaultPatternSmithColor = System.Drawing.Color.FromArgb(0, 102, 204); // Opaque RGB catalog-link color; names and saved material data are unchanged.
  [CommandDefault("vMaterialManager", "vTools.MaterialAppearance.ManagerButtonSize", "Side length in logical pixels of the button beside material selectors. Positive value.")]
  private const int DefaultManagerButtonSize = 24; // Positive logical pixels; fits inline grid editors.
  [CommandDefault("vMaterialManager", "vTools.MaterialAppearance.ManagerButtonGap", "Horizontal gap in logical pixels between a material selector and its manager button. Zero or greater.")]
  private const int DefaultManagerButtonGap = 3; // Nonnegative logical pixels.
  private const int ManagerIconSize = 16; // Square icon size in logical pixels.
  private const double ManagerIconStroke = 1.25; // Line thickness in logical pixels for the material-library icon.
  private const string ManagerTip = "Open Material Manager"; // Tooltip and accessible name.
  private const string ManagerIcon = "M2 2 L14 2 L14 14 L2 14 Z M2 6 L14 6 M6 6 L6 14 M9 9 L12 9 M9 12 L12 12"; // Material library table, in a 16 x 16 icon.
  private const int CatalogIconSize = 16; // Square PatternSmith application icon in logical pixels.
  private const string CatalogBadge = "PS"; // Fallback label when PatternSmith is not installed on this machine.
  private const string InUseBadge = "\u2022"; // Dot for an active-session material, independent of catalog identity.
  private const int PickerBadgeGap = 4; // Logical pixels between each badge and the following text.
  private const double SwatchSize=12; // Square material swatch size in logical pixels, including its border.
  private const double SwatchBorder=1; // Logical-pixel border keeps white and pale stock colors visible.
  private static readonly int ManagerButtonSize=Math.Max(1,CommandDefaults.Get("vMaterialManager","vTools.MaterialAppearance.ManagerButtonSize",DefaultManagerButtonSize)); // Logical pixels.
  private static readonly int ManagerButtonGap=Math.Max(0,CommandDefaults.Get("vMaterialManager","vTools.MaterialAppearance.ManagerButtonGap",DefaultManagerButtonGap)); // Logical pixels.
  internal static System.Drawing.Color PatternSmithColor => CommandDefaults.Get("vMaterialManager", "vTools.MaterialAppearance.PatternSmithColor", DefaultPatternSmithColor);
  private static readonly DependencyProperty LinkedMaterialProperty=DependencyProperty.RegisterAttached(
    "LinkedMaterial",typeof(bool),typeof(MaterialAppearance),new PropertyMetadata(false));
  private static readonly DependencyProperty EmphasizedMaterialProperty=DependencyProperty.RegisterAttached(
    "EmphasizedMaterial",typeof(bool),typeof(MaterialAppearance),new PropertyMetadata(false));
  private static readonly ConditionalWeakTable<System.Windows.Controls.ComboBox,PickerAppearance> Pickers=new();
  private static readonly Lazy<ImageSource?> CatalogIcon=new(LoadCatalogIcon); // Extract the installed application icon at most once.
  private static readonly PaletteRevision Palette=new();
  private static readonly Lazy<IReadOnlyDictionary<string,int>> SavedCustomColors=new(()=>Commands.ToolsOptionStore.Read("vExportPatternSmith",section=>ReadCustomColors(section?["custom_colors"] as JsonObject)));
  private static IReadOnlyDictionary<string,Preset>? _pickerPresets;
  private static IReadOnlyDictionary<string,int>? _customColors;
  private sealed record CatalogPalette(string Identity,IReadOnlyDictionary<(string Id,string Name),int?> Colors);
  private static CatalogPalette? _colorCatalog;
  private static readonly Lazy<Task> LoadCatalogColors=new(()=>Task.Run(()=>
  {
    try { PatternSmithCatalog.Load(CancellationToken.None); }
    catch(Exception ex) { Log.Write("Materials","Catalog swatches unavailable: {0}",ex.Message); }
  }));

  static MaterialAppearance()=>MaterialLibrary.Changed+=()=>
  {
    _pickerPresets=null;
    Eto.Forms.Application.Instance?.AsyncInvoke(Palette.Refresh);
  };

  internal static int? ColorFromHex(string? value)=>value is {Length:9}&&value[0]=='#'&&
    uint.TryParse(value.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint argb)?unchecked((int)argb):null;

  internal static int? ColorFromHsl(double hue,double saturation,double lightness,double alpha=1)
  {
    if(!(hue is >=0 and <=1&&saturation is >=0 and <=1&&lightness is >=0 and <=1&&alpha is >=0 and <=1))return null;
    return new Eto.Drawing.ColorHSL((float)(hue*360),(float)saturation,(float)lightness,(float)alpha).ToColor().ToArgb();
  }

  internal static int? CatalogSwatch(XElement settings)
  {
    double Read(string name,double fallback=double.NaN)=>double.TryParse((string?)settings.Attribute(name),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)?value:fallback;
    return ColorFromHsl(Read("materialHue"),Read("materialSaturation"),Read("materialLightness"),Read("materialAlpha",1));
  }

  private static IReadOnlyDictionary<string,int> ReadCustomColors(JsonObject? colors)
  {
    var result=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
    if(colors!=null)foreach(var item in colors)
      if(item.Value is JsonValue value&&value.TryGetValue<string>(out var text)&&ColorFromHex(text) is {} color)result[item.Key]=color;
    return result;
  }

  internal static void RefreshCustomColors()
  {
    _customColors=Commands.ToolsOptionStore.Read("vExportPatternSmith",section=>ReadCustomColors(section?["custom_colors"] as JsonObject));
    Palette.Refresh();
  }

  internal static void RememberCatalog(PatternSmithCatalog.CatalogResult catalog)
  {
    if(!catalog.Available)return;
    var colors=new Dictionary<(string,string),int?>();
    foreach(var row in catalog.Materials)colors.TryAdd((row.Id,row.Name.ToUpperInvariant()),CatalogSwatch(row.Settings));
    Volatile.Write(ref _colorCatalog,new CatalogPalette(catalog.Identity,colors));
    Eto.Forms.Application.Instance?.AsyncInvoke(Palette.Refresh);
  }

  internal static int? PresetSwatch(Preset? material,string? customName=null)=>
    MaterialSwatch(material?.Name??customName,material?.PatternSmith,material?.ColorArgb);

  internal static int? MaterialSwatch(string? name,Reference? link,int? stored=null)
  {
    if(link!=null)
    {
      var catalog=Volatile.Read(ref _colorCatalog);
      if(catalog==null)_=LoadCatalogColors.Value;
      if(catalog!=null&&PatternSmithCatalog.SameIdentity(link.Catalog,catalog.Identity)&&
        catalog.Colors.TryGetValue((link.Id,link.Name.ToUpperInvariant()),out int? color))return color??stored;
      return stored;
    }
    return stored??(name!=null&&(_customColors??SavedCustomColors.Value).TryGetValue(name,out int saved)?saved:null);
  }

  internal static async Task<Dictionary<string,int>> PartSwatchesAsync()
  {
    var presets=MaterialLibrary.LoadMaterialPresets();
    if(Volatile.Read(ref _colorCatalog)==null&&presets.Any(preset=>preset.PatternSmith!=null))
      await LoadCatalogColors.Value.ConfigureAwait(false);
    var colors=new Dictionary<string,int>(_customColors??SavedCustomColors.Value,StringComparer.OrdinalIgnoreCase);
    foreach(var preset in presets)
      if(PresetSwatch(preset) is {} color)colors[preset.Name]=color;
      else colors.Remove(preset.Name);
    return colors;
  }

  private class PaletteRevision : INotifyPropertyChanged
  {
    public event PropertyChangedEventHandler? PropertyChanged;
    public int Revision {get;private set;}
    internal void Refresh(){Revision++;PropertyChanged?.Invoke(this,new(nameof(Revision)));}
  }
  private static Brush LinkedBrush()
  {
    var color=PatternSmithColor;
    return new SolidColorBrush(Color.FromArgb(color.A,color.R,color.G,color.B));
  }
  private static ImageSource? LoadCatalogIcon()
  {
    var roots=new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}
      .Select(Environment.GetFolderPath).Where(path=>path.Length>0).Distinct(StringComparer.OrdinalIgnoreCase);
    foreach(var root in roots)
    {
      string vendor=Path.Combine(root,"Autometrix");
      if(!Directory.Exists(vendor))continue;
      try
      {
        foreach(var folder in Directory.EnumerateDirectories(vendor,"PatternSmith*").OrderByDescending(path=>path,StringComparer.OrdinalIgnoreCase))
        {
          string app=Path.Combine(folder,"PatternSmith.exe");
          if(!File.Exists(app))continue;
          using var icon=System.Drawing.Icon.ExtractAssociatedIcon(app);
          if(icon==null)continue;
          var image=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,
            System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(CatalogIconSize,CatalogIconSize));
          image.Freeze();return image;
        }
      }
      catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException)
      {Log.Write("Materials","PatternSmith icon unavailable: {0}",ex.Message);}
    }
    return null;
  }
  internal static string Description(Reference? material)=>material==null?"Custom material":
    $"PatternSmith: {material.Name}\n{material.Group}\nID: {material.Id}";

  // Also used by Properties+ when vTools is loaded.
  internal static Eto.Forms.Button ManagerButton(Action open)
  {
    var button=new Eto.Forms.Button {Width=ManagerButtonSize,Height=ManagerButtonSize,Text="...",ToolTip=ManagerTip};
    void InstallIcon()
    {
      if(button.ControlObject is not System.Windows.Controls.Button native)return;
      System.Windows.Automation.AutomationProperties.SetName(native,ManagerTip);
      var icon=new System.Windows.Shapes.Path
      {
        Data=Geometry.Parse(ManagerIcon),StrokeThickness=ManagerIconStroke,Width=ManagerIconSize,Height=ManagerIconSize,
        Stretch=Stretch.Uniform,IsHitTestVisible=false
      };
      icon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding(nameof(native.Foreground)){Source=native});
      native.Content=icon;
      native.Padding=new Thickness(0);
    }
    button.Load+=(_,_)=>InstallIcon();
    InstallIcon();
    button.Click+=(_,_)=>open();
    return button;
  }

  internal static Eto.Forms.Button ManagerButton(Rhino.RhinoDoc doc,Eto.Forms.Window? modalOwner=null,Action? afterClose=null)=>
    ManagerButton(()=>
    {
      if(doc.IsAvailable&&Commands.vMaterialManager.Open(doc,modalOwner)==Rhino.Commands.Result.Success)
        afterClose?.Invoke();
    });

  internal static Eto.Forms.TableLayout WithManager(Eto.Forms.ListControl picker,Eto.Forms.Button button)=>
    new(){Spacing=new Eto.Drawing.Size(ManagerButtonGap,0),Rows={new TableRow(new TableCell(picker,true),button)}};

  internal static Eto.Forms.TableLayout WithManager(Eto.Forms.ListControl picker,Rhino.RhinoDoc doc,
    Eto.Forms.Window? modalOwner=null,Action? afterClose=null)=>WithManager(picker,ManagerButton(doc,modalOwner,afterClose));

  internal static void Grid(Eto.Forms.Control control,int column,Func<object?,Reference?> material,Func<object?,int?>? swatch=null)
  {
    DataGridColumn? installed=null;
    void Install()
    {
      if(control.ControlObject is not DataGrid grid||column<0||column>=grid.Columns.Count)return;
      var target=grid.Columns[column];if(ReferenceEquals(target,installed))return;
      installed=target;
      Cell(grid,target,new System.Windows.Data.Binding {Converter=new CatalogConverter(material)},
        new System.Windows.Data.Binding {Converter=new CatalogConverter(material,description:true)},swatch);
    }
    control.Load+=(_,_)=>Install();
    Install();
  }
  internal static void Cell(DataGrid grid,DataGridColumn column,BindingBase isLinked,BindingBase description,Func<object?,int?>? swatch=null)
  {
    var style=new Style(typeof(DataGridCell),column.CellStyle??grid.CellStyle??grid.TryFindResource(typeof(DataGridCell)) as Style);
    var identity=new DataTrigger {Binding=isLinked,Value=true};
    identity.Setters.Add(new Setter(System.Windows.Controls.Control.FontWeightProperty,FontWeights.SemiBold));style.Triggers.Add(identity);
    foreach(bool selected in new[]{false,true})
    {
      var color=new MultiDataTrigger();color.Conditions.Add(new Condition(isLinked,true));
      color.Conditions.Add(new Condition(new System.Windows.Data.Binding("IsSelected"){RelativeSource=RelativeSource.Self},selected));
      if(selected)color.Conditions.Add(new Condition(new System.Windows.Data.Binding {Path=new PropertyPath(System.Windows.Controls.Primitives.Selector.IsSelectionActiveProperty),RelativeSource=RelativeSource.Self},false));
      color.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty,LinkedBrush()));style.Triggers.Add(color);
    }
    if(swatch!=null)
    {
      var content=new FrameworkElementFactory(typeof(ContentPresenter));
      content.SetValue(ContentPresenter.ContentSourceProperty,"Content");
      content.SetValue(FrameworkElement.VerticalAlignmentProperty,System.Windows.VerticalAlignment.Center);
      content.SetBinding(FrameworkElement.MarginProperty,FromTemplatedCell("Padding"));
      var row=new FrameworkElementFactory(typeof(DockPanel));row.AppendChild(CreateSwatch(swatch));row.AppendChild(content);
      var border=new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
      border.SetBinding(System.Windows.Controls.Border.BackgroundProperty,FromTemplatedCell("Background"));
      border.SetBinding(System.Windows.Controls.Border.BorderBrushProperty,FromTemplatedCell("BorderBrush"));
      border.SetBinding(System.Windows.Controls.Border.BorderThicknessProperty,FromTemplatedCell("BorderThickness"));
      border.AppendChild(row);
      // Retain the native edit template, including its hit testing and validation styling.
      var display=new Trigger {Property=DataGridCell.IsEditingProperty,Value=false};
      display.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty,new ControlTemplate(typeof(DataGridCell)){VisualTree=border}));
      style.Triggers.Add(display);
    }
    style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,description));column.CellStyle=style;
  }
  private static System.Windows.Data.Binding FromTemplatedCell(string path)=>new(path){RelativeSource=RelativeSource.TemplatedParent};
  private static FrameworkElementFactory CreateSwatch(Func<object?,int?> read,PaletteRevision? revision=null)
  {
    var box=new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
    box.SetValue(FrameworkElement.WidthProperty,SwatchSize);box.SetValue(FrameworkElement.HeightProperty,SwatchSize);
    box.SetValue(FrameworkElement.MarginProperty,new Thickness(PickerBadgeGap,0,PickerBadgeGap,0));
    box.SetValue(FrameworkElement.VerticalAlignmentProperty,System.Windows.VerticalAlignment.Center);
    box.SetValue(UIElement.IsHitTestVisibleProperty,false);
    box.SetValue(System.Windows.Controls.Border.BorderThicknessProperty,new Thickness(SwatchBorder));
    box.SetValue(System.Windows.Controls.Border.BorderBrushProperty,Brushes.Gray);
    MultiBinding Bind(bool visibility)
    {
      var binding=new MultiBinding {Converter=new SwatchConverter(read,visibility),Bindings={new System.Windows.Data.Binding(),
        new System.Windows.Data.Binding(nameof(PaletteRevision.Revision)){Source=Palette}}};
      if(revision!=null)binding.Bindings.Add(new System.Windows.Data.Binding(nameof(PaletteRevision.Revision)){Source=revision});
      return binding;
    }
    box.SetBinding(UIElement.VisibilityProperty,Bind(true));
    box.SetBinding(System.Windows.Controls.Border.BackgroundProperty,Bind(false));
    return box;
  }
  private sealed class SwatchConverter(Func<object?,int?> read,bool visibility) : IMultiValueConverter
  {
    public object? Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
    {
      int? argb=values[0]==DependencyProperty.UnsetValue?null:read(values[0]);
      if(visibility)return argb.HasValue?Visibility.Visible:Visibility.Collapsed;
      if(argb is not {} color)return null;
      var value=System.Drawing.Color.FromArgb(color);
      var brush=new SolidColorBrush(Color.FromArgb(value.A,value.R,value.G,value.B));brush.Freeze();return brush;
    }
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)=>throw new NotSupportedException();
  }
  private sealed class CatalogConverter(Func<object?,Reference?> read,bool description=false) : System.Windows.Data.IValueConverter
  {
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>description?Description(read(value)):read(value)!=null;
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>System.Windows.Data.Binding.DoNothing;
  }

  internal static Action Picker(Eto.Forms.ListControl control,Func<int,Reference?> material,Func<int,string?>? emphasis=null,Func<int,int?>? swatch=null)
  {
    string? Linked(int index)=>material(index) is {} reference?Description(reference):null;
    return AttachPickerAppearance(control,Linked,()=>Linked(control.SelectedIndex),emphasis,swatch);
  }

  // Shared with Properties+ without exposing material-library types across plug-ins.
  internal static Action AttachPicker(Eto.Forms.ListControl control,Func<int,string?> linked,Func<string?> selected)
  {
    return AttachPickerAppearance(control,linked,selected,null,index=>
    {
      if(index<0||index>=control.Items.Count)return null;
      var materials=_pickerPresets??=MaterialLibrary.LoadMaterialPresets().ToDictionary(material=>material.Name,StringComparer.OrdinalIgnoreCase);
      string name=control.Items[index].Text;return PresetSwatch(materials.GetValueOrDefault(name),name);
    });
  }

  private static Action AttachPickerAppearance(Eto.Forms.ListControl control,Func<int,string?> linked,Func<string?> selected,Func<int,string?>? emphasis,Func<int,int?>? swatch)
  {
    void Refresh()
    {
      if(!control.IsDisposed&&control.ControlObject is System.Windows.Controls.ComboBox combo)
        StylePicker(combo,linked,selected,emphasis,swatch);
    }
    control.Load+=(_,_)=>Refresh();control.SelectedIndexChanged+=(_,_)=>Refresh();
    Refresh();return Refresh;
  }

  internal static void GridPicker(Eto.Forms.Control control,int column,Func<int,Reference?> material,Func<int,string?>? emphasis=null,Func<int,int?>? swatch=null)
  {
    DataGrid? installed=null;
    void Install()
    {
      if(control.ControlObject is not DataGrid grid||ReferenceEquals(installed,grid))return;
      installed=grid;
      grid.PreparingCellForEdit+=(_,e)=>
      {
        if(column<0||column>=grid.Columns.Count||grid.Columns[column]!=e.Column)return;
        bool Apply()
        {
          if(FindPicker(e.EditingElement) is not {} combo)return false;
          string? Linked(int index)=>material(index) is {} reference?Description(reference):null;
          StylePicker(combo,Linked,()=>Linked(combo.SelectedIndex),emphasis,swatch);
          return true;
        }
        if(!Apply()&&!e.EditingElement.IsLoaded)
        {
          void Loaded(object sender,RoutedEventArgs args)
          {
            e.EditingElement.Loaded-=Loaded;
            Apply();
          }
          e.EditingElement.Loaded+=Loaded;
        }
      };
    }
    control.Load+=(_,_)=>Install();Install();
  }

  private static System.Windows.Controls.ComboBox? FindPicker(DependencyObject element)
  {
    if(element is System.Windows.Controls.ComboBox combo)return combo;
    for(int index=0;index<VisualTreeHelper.GetChildrenCount(element);index++)
      if(FindPicker(VisualTreeHelper.GetChild(element,index)) is {} child)return child;
    return null;
  }

  private static void StylePicker(System.Windows.Controls.ComboBox combo,Func<int,string?> linked,Func<string?> selected,Func<int,string?>? emphasis,Func<int,int?>? swatch)
  {
    var appearance=Pickers.GetValue(combo,element=>new PickerAppearance(element));
    appearance.Linked=linked;
    appearance.Selected=selected;
    appearance.Emphasis=emphasis;
    appearance.Swatch=swatch;
    appearance.Refresh();
  }

  private sealed class PickerAppearance : PaletteRevision
  {
    private readonly System.Windows.Controls.ComboBox _combo;
    private readonly Brush? _ordinaryBrush;
    private readonly FontWeight _ordinaryWeight;
    private readonly Brush _linkedBrush=LinkedBrush();
    internal Func<int,string?> Linked {get;set;}=_=>null;
    internal Func<string?> Selected {get;set;}=()=>null;
    internal Func<int,string?>? Emphasis {get;set;}
    internal Func<int,int?>? Swatch {get;set;}
    internal PickerAppearance(System.Windows.Controls.ComboBox combo)
    {
      _combo=combo;_ordinaryBrush=combo.Foreground;_ordinaryWeight=combo.FontWeight;
      var basis=combo.ItemContainerStyle??combo.TryFindResource(typeof(ComboBoxItem)) as Style;
      var style=new Style(typeof(ComboBoxItem),basis);
      // A linked selection tints the closed field, not the ordinary entries in its popup.
      if(_ordinaryBrush!=null)style.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty,_ordinaryBrush));
      style.Setters.Add(new Setter(System.Windows.Controls.Control.FontWeightProperty,_ordinaryWeight));
      var linked=new Trigger {Property=LinkedMaterialProperty,Value=true};
      linked.Setters.Add(new Setter(System.Windows.Controls.Control.FontWeightProperty,FontWeights.SemiBold));
      style.Triggers.Add(linked);
      var emphasized=new Trigger {Property=EmphasizedMaterialProperty,Value=true};
      emphasized.Setters.Add(new Setter(System.Windows.Controls.Control.FontWeightProperty,FontWeights.Bold));
      style.Triggers.Add(emphasized);
      foreach(bool selected in new[]{false,true})
      {
        var tint=new MultiTrigger();
        tint.Conditions.Add(new Condition(LinkedMaterialProperty,true));
        tint.Conditions.Add(new Condition(ComboBoxItem.IsHighlightedProperty,false));
        tint.Conditions.Add(new Condition(ComboBoxItem.IsSelectedProperty,selected));
        if(selected)tint.Conditions.Add(new Condition(System.Windows.Controls.Primitives.Selector.IsSelectionActiveProperty,false));
        tint.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty,_linkedBrush));
        style.Triggers.Add(tint);
      }
      combo.ItemContainerStyle=style;
      string memberPath=combo.DisplayMemberPath;
      if(memberPath.Length>0||combo.ItemTemplateSelector==null)
      {
        if(memberPath.Length>0)
        {
          combo.SetCurrentValue(System.Windows.Controls.ComboBox.DisplayMemberPathProperty,string.Empty);
          if(string.IsNullOrEmpty(TextSearch.GetTextPath(combo)))TextSearch.SetTextPath(combo,memberPath);
        }
        combo.ItemTemplate=WithBadges(combo.ItemTemplate,memberPath);
      }
      combo.ItemContainerGenerator.StatusChanged+=(_,_)=>Refresh();
      combo.DropDownOpened+=(_,_)=>Refresh();
      combo.SelectionChanged+=(_,_)=>Refresh();
      combo.Loaded+=(_,_)=>SyncClosedTemplate();
    }

    internal new void Refresh()
    {
      base.Refresh();
      SyncClosedTemplate();
      var status=_combo.ItemContainerGenerator.Status;
      if(status==System.Windows.Controls.Primitives.GeneratorStatus.GeneratingContainers)return;
      if(status==System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
        for(int index=0;index<_combo.Items.Count;index++)
          if(_combo.ItemContainerGenerator.ContainerFromIndex(index) is ComboBoxItem item)
          {
            var description=Linked(index);
            var emphasis=Emphasis?.Invoke(index);
            item.SetValue(LinkedMaterialProperty,description!=null);
            item.SetValue(EmphasizedMaterialProperty,emphasis!=null);
            item.ToolTip=emphasis==null?description??Description(null):emphasis+"\n"+(description??Description(null));
          }
      bool selected=Selected()!=null;
      _combo.SetCurrentValue(System.Windows.Controls.Control.ForegroundProperty,selected?_linkedBrush:_ordinaryBrush);
      bool used=Emphasis?.Invoke(_combo.SelectedIndex)!=null;
      _combo.SetCurrentValue(System.Windows.Controls.Control.FontWeightProperty,used?FontWeights.Bold:selected?FontWeights.SemiBold:_ordinaryWeight);
    }

    private void SyncClosedTemplate()
    {
      if(!_combo.IsLoaded||_combo.IsEditable||_combo.SelectedIndex<0||_combo.ItemTemplate==null||
        ReferenceEquals(_combo.SelectionBoxItemTemplate,_combo.ItemTemplate))return;
      // WPF may cache the old selection template when a picker is styled after it already has a value.
      ContentPresenter? SelectionPresenter(DependencyObject parent)
      {
        if(parent is ContentPresenter presenter&&ReferenceEquals(presenter.TemplatedParent,_combo)&&Equals(presenter.Content,_combo.SelectionBoxItem))return presenter;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
          if(SelectionPresenter(VisualTreeHelper.GetChild(parent,i)) is {} found)return found;
        return null;
      }
      SelectionPresenter(_combo)?.SetCurrentValue(ContentPresenter.ContentTemplateProperty,_combo.ItemTemplate);
    }

    private DataTemplate WithBadges(DataTemplate? original,string memberPath)
    {
      var panel=new FrameworkElementFactory(typeof(DockPanel));
      void AddBadge(string text,string tooltip,Func<int,string?> read,ImageSource? image=null)
      {
        var badge=new FrameworkElementFactory(image==null?typeof(TextBlock):typeof(System.Windows.Controls.Image));
        if(image==null)
        {
          badge.SetValue(TextBlock.TextProperty,text);
          badge.SetValue(TextBlock.FontWeightProperty,FontWeights.Bold);
        }
        else
        {
          badge.SetValue(System.Windows.Controls.Image.SourceProperty,image);
          badge.SetValue(FrameworkElement.WidthProperty,(double)CatalogIconSize);
          badge.SetValue(FrameworkElement.HeightProperty,(double)CatalogIconSize);
        }
        badge.SetValue(FrameworkElement.VerticalAlignmentProperty,System.Windows.VerticalAlignment.Center);
        badge.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,PickerBadgeGap,0));
        badge.SetValue(FrameworkElement.ToolTipProperty,tooltip);
        badge.SetBinding(UIElement.VisibilityProperty,new MultiBinding {Converter=new BadgeVisibility(_combo,read),
          Bindings={new System.Windows.Data.Binding(),new System.Windows.Data.Binding(nameof(Revision)){Source=this}}});
        panel.AppendChild(badge);
      }
      AddBadge(InUseBadge,"Used in this nest",index=>Emphasis?.Invoke(index));
      AddBadge(CatalogBadge,"PatternSmith-linked material",index=>Linked(index),CatalogIcon.Value);
      panel.AppendChild(CreateSwatch(value=>{int index=_combo.Items.IndexOf(value);return index>=0?Swatch?.Invoke(index):null;},this));
      var content=new FrameworkElementFactory(typeof(ContentPresenter));
      content.SetBinding(ContentPresenter.ContentProperty,memberPath.Length==0?new System.Windows.Data.Binding():new System.Windows.Data.Binding(memberPath));
      if(original!=null)content.SetValue(ContentPresenter.ContentTemplateProperty,original);
      panel.AppendChild(content);
      return new DataTemplate {VisualTree=panel};
    }

    private sealed class BadgeVisibility(System.Windows.Controls.ComboBox combo,Func<int,string?> read) : IMultiValueConverter
    {
      public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
      {
        int index=values[0]==DependencyProperty.UnsetValue?-1:combo.Items.IndexOf(values[0]);
        return index>=0&&read(index)!=null?Visibility.Visible:Visibility.Collapsed;
      }
      public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)=>throw new NotSupportedException();
    }
  }
}
