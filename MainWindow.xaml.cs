using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace P900;

public partial class MainWindow : Window
{
    private readonly P900Radio radio = new((port, baud) => new WindowsSerial(port, baud));
    private readonly Dictionary<int, Control> inputs = new();
    private readonly Dictionary<int, TextBlock> originalValues = new();
    private readonly Dictionary<int, string> advancedDraft = new();
    private RadioSnapshot? snapshot;
    private bool fromDevice;
    private bool busy;
    private bool updating;
    private string source = "";
    private sealed record PowerOption(string Raw)
    {
        public override string ToString() => RadioSettings.Power(Raw);
    }

    public MainWindow()
    {
        InitializeComponent();
        Height = Math.Min(Height, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 16));
        BaudChoice.ItemsSource = RadioSettings.BaudRates;
        BaudChoice.SelectedItem = 230400;
        ModeChoice.SelectedIndex = 0;
        BuildEditors();
        RefreshPorts();
        RefreshActions();
    }

    private void BuildEditors()
    {
        foreach (var field in RadioSettings.Fields)
        {
            var label = new TextBlock { Text = field.Name, FontWeight = FontWeights.Medium };
            var help = new TextBlock { FontSize = 11, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 4, 0, 0) };
            Control input;
            if (field.Register == 108)
            {
                var options = Enumerable.Range((int)field.Min, (int)(field.Max - field.Min + 1))
                    .Select(value => new PowerOption(value.ToString())).ToArray();
                var selection = new ComboBox { ItemsSource = options, SelectedValuePath = "Raw" };
                selection.SelectionChanged += (_, _) => DraftChanged();
                input = selection;
            }
            else
            {
                var textBox = new TextBox { MaxLength = 10 };
                textBox.TextChanged += (_, _) => DraftChanged();
                input = textBox;
            }

            AutomationProperties.SetName(input, field.Name);
            input.Margin = new Thickness(0, 6, 0, 0);
            input.ToolTip = $"S{field.Register}";
            var cell = new StackPanel { Margin = new Thickness(0, 0, 14, 10) };
            cell.Children.Add(label);
            cell.Children.Add(input);
            cell.Children.Add(help);
            Editors.Children.Add(cell);
            inputs[field.Register] = input;
            originalValues[field.Register] = help;
        }
    }

    private void RefreshPorts()
    {
        string? before = (PortChoice.SelectedItem as PortInfo)?.Port;
        var ports = SerialDevices.Present();
        if (!PortChoice.Items.Cast<PortInfo>().SequenceEqual(ports))
        {
            PortChoice.ItemsSource = ports;
            PortChoice.SelectedItem = ports.FirstOrDefault(port => port.Port == before) ??
                (ports.Length == 1 ? ports[0] : null);
        }
        ShowPortInfo();
    }

    private void OpenSnapshot(RadioSnapshot config, string kind, bool live, IReadOnlyDictionary<int, string>? draft = null)
    {
        snapshot = config;
        fromDevice = live;
        source = kind;
        Empty.Visibility = Visibility.Collapsed;
        ParameterCard.Visibility = Visibility.Visible;
        SourceLabel.Text = kind;
        Headline.Text = $"P900 / {RadioSettings.Role(config.Value(101))}";
        string version = config.Firmware.Split(' ')[0];
        Identity.Text = $"{RadioSettings.Network(config.Value(133))}   ·   {version}   ·   {config.Mac}";

        Summary.Children.Clear();
        AddSummary("串口波特率", RadioSettings.Rate(config.Value(102)));
        AddSummary("空中链路速率", RadioSettings.Rate(config.Value(103), wireless: true));
        AddSummary("串口格式", config.Value(110) == "1" ? (config.Raw.Contains("Handshaking &K0") ? "8N1 · 无流控" : "8N1") : $"S110 = {config.Value(110)}");
        RestoreInputs(draft);
        RefreshActions();
    }

    private void AddSummary(string label, string value)
    {
        var section = new StackPanel();
        section.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Label") });
        section.Children.Add(new TextBlock { Text = value, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
        Summary.Children.Add(section);
    }

    private void RestoreInputs(IReadOnlyDictionary<int, string>? draft = null)
    {
        if (snapshot is null)
            return;
        updating = true;
        try
        {
            advancedDraft.Clear();
            if (draft is not null)
            {
                foreach (var (id, value) in draft)
                    if (!inputs.ContainsKey(id))
                        advancedDraft.Add(id, value);
            }
            foreach (var (register, input) in inputs)
            {
                string value = draft?.GetValueOrDefault(register) ?? snapshot.Value(register);
                if (input is TextBox textBox)
                    textBox.Text = value;
                else if (input is ComboBox selection)
                    selection.SelectedValue = value;
            }
        }
        finally
        {
            updating = false;
        }
    }

    private string InputValue(int register) => inputs[register] switch
    {
        TextBox textBox => textBox.Text.Trim(),
        ComboBox selection => selection.SelectedValue as string ?? snapshot?.Value(register) ?? "",
        _ => ""
    };

    private Dictionary<int, string> Draft()
    {
        var values = new Dictionary<int, string>(advancedDraft);
        foreach (int register in inputs.Keys)
            values[register] = InputValue(register);
        return values;
    }

    private bool Dirty() => snapshot is not null && Draft().Any(item => item.Value != snapshot.Value(item.Key));

    private bool ConnectionMatches(RadioSnapshot saved) =>
        (PortChoice.SelectedItem as PortInfo)?.Port == saved.Port && Equals(BaudChoice.SelectedItem, saved.Baud) &&
        (ModeChoice.SelectedIndex == 1) == saved.Cfg;

    private void RefreshActions()
    {
        if (PreviewButton is null || inputs.Count == 0)
            return;
        Connection.IsEnabled = !busy;
        FileActions.IsEnabled = !busy;
        ReadButton.IsEnabled = !busy && PortChoice.SelectedItem is not null;
        ExportButton.IsEnabled = snapshot is not null && !busy;
        ResetButton.IsEnabled = Dirty() && !busy;
        PreviewButton.IsEnabled = Dirty() && !busy;
        AllParametersButton.IsEnabled = !busy && snapshot is not null;
        DetailButton.IsEnabled = !busy && snapshot is not null;
        foreach (var (register, input) in inputs)
        {
            string old = snapshot?.Value(register) ?? "—";
            bool allowed = snapshot is not null && RadioSettings.CanEdit(snapshot, register);
            bool changed = allowed && InputValue(register) != old;
            input.IsEnabled = allowed && !busy;
            input.BorderBrush = changed ? (Brush)FindResource("Accent") :
                new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CBD8CE"));
            string actual = register == 108 && old != "—" ? RadioSettings.Power(old) : old;
            originalValues[register].Text = changed ? $"原值 {actual}" :
                allowed ? "" : register == 108 && actual != "—" ? actual : "只读";
        }
    }

    private void SetStatus(string status, string note)
    {
        Status.Text = status;
        StatusNote.Text = note;
        StatusNote.ToolTip = note;
    }

    private bool ResolveDraft() => !Dirty() || Dialog("放弃当前修改？",
        "当前草稿还有改动。继续会打开另一份配置。", "放弃并继续");

    private void DraftChanged()
    {
        if (updating || busy || snapshot is null)
            return;
        RefreshActions();
        if (Dirty())
            SetStatus("本地草稿", "查看变更明细后再决定是否保存。");
        else
            SetStatus(source, "当前值与快照一致。");
    }

    private void Connection_Changed(object sender, SelectionChangedEventArgs e)
    {
        ShowPortInfo();
        RefreshActions();
    }

    private void ShowPortInfo()
    {
        if (PortInfoText is null || PortChoice is null)
            return;
        string info;
        if (PortChoice.SelectedItem is PortInfo port)
            info = port.Details.Length != 0 ? $"{port.Name}  ·  {port.Details}" : port.ToString();
        else
            info = PortChoice.Items.Count == 0 ? "Windows 暂未检测到串口" : $"已检测到 {PortChoice.Items.Count} 个串口";
        PortInfoText.Text = info;
        PortInfoText.ToolTip = info;
    }

    private void Mode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && ModeChoice.SelectedIndex == 1)
            BaudChoice.SelectedItem = 9600;
        RefreshActions();
    }

    private void Port_DropDownOpened(object sender, EventArgs e) => RefreshPorts();
    private void RefreshPorts_Click(object sender, RoutedEventArgs e) => RefreshPorts();

    private async void Read_Click(object sender, RoutedEventArgs e)
    {
        if (busy || PortChoice.SelectedItem is not PortInfo selected || BaudChoice.SelectedItem is not int baud)
            return;
        string port = selected.Port;
        RadioSnapshot? previous = snapshot;
        var pending = Dirty() ? Draft() : null;
        bool cfg = ModeChoice.SelectedIndex == 1;
        if (!cfg && !Dialog("读取电台", $"{port} · {baud} bps\n\n读取期间透传会短暂停止。链路空闲时可继续。", "开始读取"))
            return;

        await RunRadio("正在读取电台", async () =>
        {
            var result = await Task.Run(() => radio.Read(port, baud, cfg));
            // 普通入口转 CFG 时，只有同一台电台而且原值一致才携带本地改动。
            bool carry = previous is not null && pending is not null && RadioSettings.SameConfiguration(previous, result, []);
            if (pending is not null && !carry &&
                !Dialog("保留当前草稿？", "这次读到的设备或配置和原草稿不同。继续将打开新读到的配置。", "打开新配置"))
                return;
            OpenSnapshot(result, "实机快照", true, carry ? pending : null);
            SetStatus(carry ? "读取完成，已保留草稿" : "读取完成",
                cfg ? $"{port} 已释放，电台保持 CFG 模式。" : $"{port} 已释放，电台已应答退出命令模式。");
        });
    }

    private void Sample_Click(object sender, RoutedEventArgs e)
    {
        OpenSnapshot(RadioSnapshot.Sample(), "离线样例", false);
        SetStatus("离线样例", "可编辑草稿和预览变更。");
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        RestoreInputs();
        DraftChanged();
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (!ResolveDraft())
            return;
        var dialog = new OpenFileDialog { Filter = "P900 配置 (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            var file = SettingsStorage.Import(dialog.FileName);
            OpenSnapshot(file.Snapshot, "已打开的配置", false, file.Draft);
            SetStatus("已打开配置", "可查看当时的快照和草稿。");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            ShowError("打开配置失败", error.Message);
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (snapshot is null)
            return;
        try
        {
            var edits = RadioSettings.Changes(snapshot, Draft());
            var dialog = new SaveFileDialog
            {
                Filter = "P900 配置 (*.json)|*.json", FileName = $"P900_{snapshot.Mac.Replace(":", "")}.json",
                AddExtension = true, DefaultExt = ".json"
            };
            if (dialog.ShowDialog(this) != true)
                return;
            SettingsStorage.Export(dialog.FileName, snapshot, edits);
            SetStatus("配置已导出", Path.GetFileName(dialog.FileName));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError("无法导出", error.Message);
        }
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        if (snapshot is null)
            return;
        string caption = $"{snapshot.Mac}   ·   {snapshot.Firmware}\n快照时间 {snapshot.ReadAt:yyyy-MM-dd HH:mm:ss zzz}";
        _ = Dialog("配置详情", caption, "关闭", readout: snapshot.Raw, showCancel: false);
    }

    private void AllParameters_Click(object sender, RoutedEventArgs e)
    {
        if (snapshot is null || busy)
            return;
        var dialog = new AllParametersWindow(this, snapshot, Draft());
        if (dialog.ShowDialog() == true && dialog.Result is not null)
        {
            RestoreInputs(dialog.Result);
            DraftChanged();
        }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (snapshot is not RadioSnapshot target)
            return;
        try
        {
            var edits = RadioSettings.Changes(target, Draft());
            if (edits.Count == 0)
            {
                RestoreInputs();
                DraftChanged();
                return;
            }

            bool cfgNeeded = !target.Cfg && edits.Any(edit => Parameters.Find(edit.Register)?.Cfg == true);
            bool writable = fromDevice && ConnectionMatches(target) && !cfgNeeded;
            string preview = string.Join("\n", edits.Select(edit =>
                $"{edit.Name}   {Parameters.Find(edit.Register)?.Code}\n{DisplayEdit(edit, edit.Before)}  →  {DisplayEdit(edit, edit.After)}"));
            string context = writable
                ? $"{target.Port}   ·   {target.Mac}\n软件将暂停透传，重新核对设备并备份原值。"
                : cfgNeeded ? $"设备 {target.Mac}\n这次涉及配置入口。按 CFG 上电并重新读取后可写入。"
                : $"设备 {target.Mac}\n从当前串口读取实机快照后可写入。";
            if (!Dialog($"预览 {edits.Count} 项变更", context, writable ? "写入并保存" : "返回", preview, showCancel: writable) || !writable)
                return;

            await RunRadio("正在写入并复核", async () =>
            {
                var receipt = await Task.Run(() => radio.Write(target, edits));
                OpenSnapshot(receipt.Snapshot, "已保存的快照", true);
                SetStatus("保存成功，复核一致", $"备份已保存至 {Path.GetDirectoryName(receipt.Backup)}。");
            }, invalidateOnFailure: true);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
        {
            ShowError("请检查草稿", error.Message);
        }
    }

    private static string DisplayEdit(Edit edit, string value) => Parameters.Describe(edit.Register, value);

    private async Task RunRadio(string title, Func<Task> operation, bool invalidateOnFailure = false)
    {
        busy = true;
        RefreshActions();
        SetStatus(title, "操作完成后释放串口。");
        try
        {
            await operation();
        }
        catch (Exception error)
        {
            if (invalidateOnFailure)
            {
                fromDevice = false;
                SourceLabel.Text = "待重新读取";
            }
            ShowError("操作未完成", error.Message);
        }
        finally
        {
            busy = false;
            RefreshActions();
        }
    }

    private void ShowError(string title, string message)
    {
        SetStatus(title, message);
        _ = Dialog(title, message, "关闭", showCancel: false);
    }

    private bool Dialog(string title, string message, string action, string? readout = null, bool showCancel = true)
    {
        var dialog = new Window
        {
            Owner = this, Title = title, Width = readout is null ? 470 : 560, SizeToContent = SizeToContent.Height,
            MaxHeight = Math.Max(420, Math.Min(SystemParameters.WorkArea.Height - 35, 700)),
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = (Brush)new BrushConverter().ConvertFromString("#FAFBF8")!,
            Foreground = Foreground, FontFamily = FontFamily, FontSize = FontSize, ShowInTaskbar = false
        };
        var root = new DockPanel { Margin = new Thickness(22), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 15, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        if (showCancel)
            actions.Children.Add(new Button { Content = "取消", IsCancel = true, Style = (Style)FindResource(typeof(Button)), Margin = new Thickness(0, 0, 8, 0) });
        var confirm = new Button { Content = action, Style = (Style)FindResource("Primary"), IsDefault = !showCancel };
        confirm.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(confirm);

        var contents = new StackPanel();
        contents.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold });
        contents.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 11, 0, 0) });
        if (readout is not null)
        {
            contents.Children.Add(new TextBox
            {
                Text = readout, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 330,
                MinHeight = 76, Padding = new Thickness(10), Margin = new Thickness(0, 13, 0, 0),
                FontFamily = new FontFamily("Cascadia Mono, Microsoft YaHei UI")
            });
        }
        root.Children.Add(new ScrollViewer { Content = contents, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = root;
        return dialog.ShowDialog() == true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (busy)
            e.Cancel = true;
        base.OnClosing(e);
    }
}

// MainWindow 初始化窗口尺寸、串口选择和参数编辑控件。
// PowerOption 保存功率编码，ToString 提供带单位的下拉选项文字。
// BuildEditors 根据字典添加输入框及原值提示。RefreshPorts 保留可用端口选择。
// OpenSnapshot 加载设备或文件快照。AddSummary 添加速率和串口状态。RestoreInputs 填入快照或导入的草稿。
// InputValue 读出单个输入值，Draft 汇总全部输入，Dirty 判断草稿是否有变化。
// ConnectionMatches 确认写入复核使用与实读相同的端口、速率和进入方式。
// RefreshActions 按忙闲、快照状态和参数适用性同步控件。SetStatus 更新底部操作反馈。
// ResolveDraft 在切换配置时询问是否丢弃未保存的修改。DraftChanged 更新草稿提醒和原值显示。
// Connection_Changed 更新读写可用状态和端口明细。Mode_Changed 给 CFG 入口提供手册默认波特率。
// ShowPortInfo 显示已检测数量或选中的完整元数据。Port_DropDownOpened、RefreshPorts_Click 刷新串口。
// Read_Click 确认透传可短暂停止后执行实时查询。Sample_Click 加载离线样例。
// Reset_Click 恢复快照里的参数。Import_Click 和 Export_Click 负责本地 JSON 文件。
// Details_Click 展示完整原始回包。AllParameters_Click 打开参数表并接收草稿。
// Preview_Click 验证草稿、对比改动，并在确认后向设备保存。
// DisplayEdit 将主要编码转换成带单位的数值或显示名。RunRadio 在后台运行串口会话并处理异常状态。
// ShowError 展示可定位的失败原因。Dialog 创建统一的详细信息和确认窗口。
// OnClosing 防止正在执行的串口操作或写入被关闭窗口中断。
