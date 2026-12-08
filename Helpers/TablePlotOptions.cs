using Eto.Drawing;
using Eto.Forms;
using Rhino.DocObjects;
using System.Xml.Linq;
using PlotContract = vTools.Commands.PatternSmithProjectPlotContract;

namespace vTools;

internal readonly record struct TablePlotOptions(int Enabled, int Disabled)
{
  // Metadata and editor defaults
  private const string AttributeKey = "vNest.plotOptions"; // One character per option: - inherits, 1 enables, 0 disables.
  private const string Inherit = "Use project"; // Inherit the exported project's setting, then PatternSmith's global setting.
  private const string KeepMixed = "Keep each value"; // Batch choice that leaves different stored values unchanged.
  private const int Spacing = 6; // Logical pixels between option rows and buttons.
  private const int Padding = 10; // Logical-pixel modal editor inset.
  private const int ChoiceWidth = 120; // Logical pixels for an option state, including the mixed choice.

  internal static readonly (string Label, string Tip)[] Descriptions =
  [
    ("Enable reordering", "Allow PatternSmith to reorder elements for cutting."),
    ("Remove common lines", "Cut shared lines between adjacent parts once."),
    ("Don't cut lines on material edge", "Skip cut lines that coincide with a material edge."),
    ("Cut perimeters last", "Cut perimeters after internal elements."),
    ("Cut internal notches with internals", "Cut internal notches with the internal elements rather than inline with perimeters."),
    ("Allow element reversal", "Allow PatternSmith to reverse element direction when sorting.")
  ]; // Same positional order as the fixer's XML keys.

  internal bool HasOverrides => (Enabled | Disabled) != 0;
  internal int Count => System.Numerics.BitOperations.PopCount((uint)(Enabled | Disabled));
  internal bool? Get(int index) => (Enabled & (1 << index)) != 0 ? true : (Disabled & (1 << index)) != 0 ? false : null;
  internal TablePlotOptions Set(int index, bool? value)
  {
    int bit = 1 << index;
    return new((Enabled & ~bit) | (value == true ? bit : 0), (Disabled & ~bit) | (value == false ? bit : 0));
  }
  internal static TablePlotOptions Read(ObjectAttributes attributes)
  {
    var value = attributes.GetUserString(AttributeKey);
    TablePlotOptions options = default;
    if (value?.Length != PlotContract.Keys.Length || value.Any(state => state is not ('-' or '1' or '0'))) return options;
    for (int i = 0; i < value.Length; i++) options = options.Set(i, value[i] == '-' ? null : value[i] == '1');
    return options;
  }
  internal void Write(ObjectAttributes attributes)
  {
    if (!HasOverrides) { attributes.SetUserString(AttributeKey, null); return; }
    Span<char> states = stackalloc char[PlotContract.Keys.Length];
    for (int i = 0; i < states.Length; i++) states[i] = Get(i) switch { true => '1', false => '0', _ => '-' };
    attributes.SetUserString(AttributeKey, new string(states));
  }

  internal static TablePlotOptions ReadRequest(XElement table)
  {
    TablePlotOptions options = default;
    for (int i = 0; i < PlotContract.Keys.Length; i++) options = options.Set(i, (bool?)table.Attribute(PlotContract.Keys[i]));
    return options;
  }
  internal void WriteRequest(XElement table)
  {
    for (int i = 0; i < PlotContract.Keys.Length; i++) table.SetAttributeValue(PlotContract.Keys[i], Get(i));
  }

  internal static TablePlotOptions[]? Edit(Window owner, IReadOnlyList<TablePlotOptions> tables)
  {
    using var dialog = new Dialog<bool> { Title = "Table Plot Options", Padding = Padding, Resizable = false };
    var editor = new Editor();
    editor.Bind(tables);
    var apply = new Button { Text = "Apply" };
    var cancel = new Button { Text = "Cancel" };
    apply.Click += (_, _) => dialog.Close(true);
    cancel.Click += (_, _) => dialog.Close(false);
    dialog.DefaultButton = apply;
    dialog.AbortButton = cancel;
    dialog.Content = new StackLayout { Spacing = Spacing, HorizontalContentAlignment = HorizontalAlignment.Stretch, Items =
      { editor, new StackLayout { Orientation = Orientation.Horizontal, Spacing = Spacing, Items = { new StackLayoutItem(null, true), apply, cancel } } } };
    return dialog.ShowModal(owner) ? tables.Select(editor.ApplyTo).ToArray() : null;
  }

  internal sealed class Editor : Panel
  {
    private readonly DropDown[] _choices = new DropDown[Descriptions.Length];
    private bool _binding;
    internal event Action? Changed;

    internal Editor(Action<DropDown>? styleChoice = null)
    {
      var layout = new TableLayout { Spacing = new Size(Spacing, Spacing) };
      for (int i = 0; i < _choices.Length; i++)
      {
        var (label, tip) = Descriptions[i];
        var choice = _choices[i] = new DropDown { Width = ChoiceWidth,
          ToolTip = "On: " + tip + "\nOff: disable this option.\nUse project: inherit the project setting." };
        styleChoice?.Invoke(choice);
        choice.SelectedIndexChanged += (_, _) => { if (!_binding) Changed?.Invoke(); };
        layout.Rows.Add(new TableRow(new TableCell(new Label { Text = label, VerticalAlignment = VerticalAlignment.Center }, true), choice));
      }
      Content = layout;
    }

    internal void Bind(IReadOnlyList<TablePlotOptions> tables)
    {
      _binding = true;
      try
      {
        Enabled = tables.Count > 0;
        for (int i = 0; i < _choices.Length; i++)
        {
          bool? first = tables.Count == 0 ? null : tables[0].Get(i);
          bool mixed = tables.Any(table => table.Get(i) != first);
          _choices[i].DataStore = mixed ? new[] { Inherit, "On", "Off", KeepMixed } : new[] { Inherit, "On", "Off" };
          _choices[i].SelectedIndex = mixed ? 3 : first == true ? 1 : first == false ? 2 : 0;
        }
      }
      finally { _binding = false; }
    }

    internal TablePlotOptions ApplyTo(TablePlotOptions table)
    {
      for (int i = 0; i < _choices.Length; i++)
        if (_choices[i].SelectedIndex is >= 0 and < 3)
          table = table.Set(i, _choices[i].SelectedIndex == 0 ? null : _choices[i].SelectedIndex == 1);
      return table;
    }
  }
}
