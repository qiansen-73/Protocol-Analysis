using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace P900;

internal sealed class AllParametersWindow : Window
{
    private readonly RadioSnapshot snapshot;
    private readonly ParameterRow[] rows;
    private readonly ObservableCollection<ParameterRow> visible = [];
    private readonly TextBox search = new() { MinWidth = 190, Height = 34, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0) };
    private readonly ComboBox group = new() { MinWidth = 130, Height = 34 };
    private readonly CheckBox showAll = new() { Content = "同时显示只读及未返回项", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock summary = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock error = new() { Foreground = new SolidColorBrush(Color.FromRgb(136, 49, 38)), TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid grid = new() { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
        SelectionUnit = DataGridSelectionUnit.Cell, HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 34, ColumnHeaderHeight = 34 };

    public Dictionary<int, string>? Result { get; private set; }

    public AllParametersWindow(Window owner, RadioSnapshot snapshot, IReadOnlyDictionary<int, string> draft)
    {
        this.snapshot = snapshot;
        if (owner.IsLoaded)
            Owner = owner;
        Title = "P900 全部参数";
        Width = Math.Max(750, Math.Min(1030, SystemParameters.WorkArea.Width - 22));
        Height = Math.Max(460, Math.Min(690, SystemParameters.WorkArea.Height - 24));
        MinWidth = 750;
        MinHeight = 460;
        FontFamily = owner.FontFamily;
        Foreground = owner.Foreground;
        Background = new SolidColorBrush(Color.FromRgb(244, 246, 243));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        rows = Parameters.List(snapshot).Select(parameter => new ParameterRow(parameter, snapshot,
            draft.GetValueOrDefault(parameter.Id, snapshot.Value(parameter.Id)))).ToArray();

        var root = new DockPanel { Background = Background };
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        heading.Children.Add(new TextBlock { Text = "全部参数", FontWeight = FontWeights.SemiBold, FontSize = 23 });
        heading.Children.Add(new TextBlock { Text = "双击草稿列修改编码。应用后可在主界面预览变更。", Margin = new Thickness(0, 5, 0, 0) });
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);

        group.ItemsSource = new[] { "全部分类" }.Concat(rows.Select(row => row.Group).Distinct()).ToArray();
        group.SelectedIndex = 0;
        AutomationProperties.SetName(search, "按编号或名称搜索");
        search.ToolTip = "例如 S102、波特率、&K";
        AutomationProperties.SetName(group, "参数分类");
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var searchLabel = new TextBlock { Text = "搜索", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        filters.Children.Add(searchLabel);
        filters.Children.Add(search);
        group.Margin = new Thickness(12, 0, 14, 0);
        search.Style = (Style)owner.FindResource(typeof(TextBox));
        group.Style = (Style)owner.FindResource(typeof(ComboBox));
        filters.Children.Add(group);
        filters.Children.Add(showAll);
        DockPanel.SetDock(filters, Dock.Top);
        root.Children.Add(filters);

        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var footerRow = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var apply = new Button { Content = "应用到草稿", Style = (Style)owner.FindResource("Primary") };
        cancel.Style = (Style)owner.FindResource(typeof(Button));
        apply.Click += Apply_Click;
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        DockPanel.SetDock(buttons, Dock.Right);
        footerRow.Children.Add(buttons);
        footerRow.Children.Add(summary);
        footer.Children.Add(footerRow);
        footer.Children.Add(error);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        grid.ItemsSource = visible;
        grid.Background = Brushes.White;
        grid.BorderBrush = (Brush)owner.FindResource("Rule");
        grid.HorizontalGridLinesBrush = (Brush)owner.FindResource("Rule");
        grid.AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(249, 251, 248));
        grid.Columns.Add(Column("编号", nameof(ParameterRow.Code), 68));
        grid.Columns.Add(Column("参数", nameof(ParameterRow.Label), 155));
        grid.Columns.Add(Column("电台快照", nameof(ParameterRow.Current), 108));
        grid.Columns.Add(Column("草稿", nameof(ParameterRow.Draft), 134, editable: true));
        grid.Columns.Add(Column("取值和说明", nameof(ParameterRow.Hint), 1, star: true));
        grid.BeginningEdit += (_, args) => { if (args.Row.Item is ParameterRow { Editable: false }) args.Cancel = true; };
        root.Children.Add(grid);

        Content = new Border { Background = Background, Padding = new Thickness(22), Child = root };
        search.TextChanged += (_, _) => Filter();
        group.SelectionChanged += (_, _) => Filter();
        showAll.Checked += (_, _) => Filter();
        showAll.Unchecked += (_, _) => Filter();
        Filter();
    }

    private static DataGridTextColumn Column(string header, string property, double width, bool editable = false, bool star = false)
    {
        var binding = new Binding(property) { Mode = editable ? BindingMode.TwoWay : BindingMode.OneWay };
        var text = new Style(typeof(TextBlock));
        text.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        text.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(7, 0, 5, 0)));
        text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        text.Setters.Add(new Setter(ToolTipProperty, new Binding(property)));
        return new()
        {
            Header = header, Binding = binding, IsReadOnly = !editable, ElementStyle = text,
            Width = new DataGridLength(width, star ? DataGridLengthUnitType.Star : DataGridLengthUnitType.Pixel),
            MinWidth = star ? 210 : 20
        };
    }

    private void Filter()
    {
        _ = grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _ = grid.CommitEdit(DataGridEditingUnit.Row, true);
        string term = search.Text.Trim();
        visible.Clear();
        foreach (var row in rows)
        {
            if (!row.Editable && showAll.IsChecked != true && term.Length == 0)
                continue;
            if (group.SelectedIndex > 0 && !Equals(group.SelectedItem, row.Group))
                continue;
            if (term.Length > 0 && !($"{row.Code} {row.Label} {row.Hint}").Contains(term, StringComparison.OrdinalIgnoreCase))
                continue;
            visible.Add(row);
        }
        summary.Text = $"{visible.Count} 项显示  ·  当前电台有 {rows.Count(row => row.Editable)} 项可编辑";
        error.Text = "";
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        _ = grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _ = grid.CommitEdit(DataGridEditingUnit.Row, true);
        var draft = rows.Where(row => row.Editable).ToDictionary(row => row.Id, row => row.Draft);
        try
        {
            _ = RadioSettings.Changes(snapshot, draft);
            Result = draft;
            DialogResult = true;
        }
        catch (InvalidDataException problem)
        {
            error.Text = problem.Message;
        }
    }

    private sealed class ParameterRow(Parameter definition, RadioSnapshot snapshot, string draft)
    {
        public int Id => definition.Id;
        public string Code => definition.Code;
        public string Label => definition.Name;
        public string Group => definition.Group;
        public string Current => Parameters.Describe(Id, snapshot.Value(Id));
        public bool Editable => Parameters.IsEditable(snapshot, Id);
        public string Draft { get; set; } = draft;
        public string Hint => !snapshot.Values.ContainsKey(Id) ? "当前固件或模式未返回此项" :
            definition.Cfg ? $"{definition.Values} · 写入用 CFG" : definition.Values;
    }
}

// AllParametersWindow 创建分组查询和参数表，承接主窗口草稿。
// Column 绑定表格文本并支持查看完整说明。Filter 提交当前单元格后更新筛选结果。
// Apply_Click 验证整个草稿，并交回主界面等待预览和写入。
// ParameterRow 把寄存器编号、当前值、草稿与可写状态组织为一行。
