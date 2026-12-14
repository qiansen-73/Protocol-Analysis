using System.Globalization;
using System.Text.RegularExpressions;

namespace P900;

internal sealed record Parameter(int Id, string Name, string Group, uint Min, uint Max,
    string? Options = null, bool Cfg = false, bool ReadOnly = false)
{
    public string Code => Id switch
    {
        10001 => "&C", 10002 => "&D", 10003 => "&K", 10004 => "&S", _ => $"S{Id}"
    };

    public string Values => ReadOnly ? "状态或出厂字段" : Options ?? (Id switch
    {
        105 => "PP/PMP 用十进制。Mesh 用十六进制 1～FFFE。",
        140 => "PP/PMP 用 1～65535。Mesh 用 MAC 地址。",
        _ => $"{Min}～{Max}"
    });
}

internal static class Parameters
{
    public static readonly string[] Formats = ["8N1", "8N2", "8E1", "8O1", "7N1", "7N2", "7E1", "7O1", "7E2", "7O2"];
    public static readonly int[] RadioRates = [172800, 230400, 276480, 57600, 115200];
    private const string Serial = "串口";
    private const string Network = "组网";
    private const string Air = "空中链路";
    private const string Packet = "数据与缓冲";
    private const string Mesh = "Mesh";
    private const string Sync = "同步与休眠";
    private const string Status = "状态与诊断";

    private static readonly Parameter[] Catalog =
    [
        new(0, "上电模式", Serial, 0, 1, "0 命令模式 | 1 数据模式", Cfg: true),
        new(2, "转义字符", Serial, 0, 255, "0 禁用 | 1～255 ASCII 编码 | 43 为 +", Cfg: true),
        new(20, "驻波比", Status, 0, 0, ReadOnly: true),
        new(41, "IO1 状态", Status, 0, 0, ReadOnly: true),
        new(42, "IO2 状态", Status, 0, 0, ReadOnly: true),
        new(43, "IO3 状态", Status, 0, 0, ReadOnly: true),
        new(44, "IO4 状态", Status, 0, 0, ReadOnly: true),
        new(80, "发射配置编号", Mesh, 0, 3),
        new(81, "载波侦听阈值", Mesh, 0, 255, "0 禁用 | 1～255 表示负 dBm"),
        new(83, "设备记录存活时间", Status, 10, 65535, "10～65535 秒"),
        new(85, "到主机的距离", Network, 0, 255, "0～255 km"),
        new(86, "最远从机距离", Network, 0, 255, "0～255 km"),
        new(87, "以 S105 代替 MAC 寻址", Mesh, 0, 1),
        new(101, "工作角色", Network, 0, 6, "0 主机 | 1 中继 | 2 从机 | 4 协调器 | 5 二级协调器 | 6 备用协调器"),
        new(102, "串口波特率", Serial, 0, 14,
            string.Join(" | ", RadioSettings.BaudRates.Select((baud, i) => $"{i} {baud}")), Cfg: true),
        new(103, "空中速率", Air, 0, 4, string.Join(" | ", RadioRates.Select((rate, i) => $"{i} {rate}"))),
        new(104, "网络地址", Network, 0, uint.MaxValue),
        new(105, "本机地址", Network, 1, 65534),
        new(106, "主跳频图案", Air, 0, 49),
        new(108, "发射功率", Air, 20, 30, "20～30 dBm"),
        new(109, "跳频间隔编码", Air, 0, 63),
        new(110, "串口数据格式", Serial, 1, 10,
            string.Join(" | ", Formats.Select((format, i) => $"{i + 1} {format}")), Cfg: true),
        new(111, "最小包长", Packet, 1, 255, "1～255 字节", Cfg: true),
        new(112, "最大包长", Packet, 1, 256, "1～256 字节"),
        new(113, "重传次数", Packet, 0, 254),
        new(115, "重发间隔", Packet, 0, 255),
        new(116, "字符超时", Packet, 10, 254, "10～254，单位为 1/4 字符时间"),
        new(118, "关联上级地址", Network, 1, 65535, "1～65534 指定上级 | 65535 漫游"),
        new(123, "上行 RSSI", Status, 0, 0, ReadOnly: true),
        new(124, "下行 RSSI", Status, 0, 0, ReadOnly: true),
        new(126, "重路由前的尝试次数", Mesh, 1, 255),
        new(130, "未同步时接收串口数据", Sync, 0, 1),
        new(133, "组网模式", Network, 0, 3, "0 点对多点 | 1 点对点 | 2 Mesh | 3 Mesh 漫游"),
        new(140, "目标地址", Network, 1, 65535),
        new(141, "存在中继", Network, 0, 1),
        new(142, "电气接口", Serial, 0, 2, "0 RS232 | 1 RS485 半双工 | 2 RS485 全双工", Cfg: true),
        new(143, "休眠模式", Sync, 0, 1, "0 常开 | 1 启用"),
        new(144, "休眠时长", Sync, 2, 65535, "2～65535 秒"),
        new(145, "唤醒时长", Sync, 1, 65535, "1～65535 秒"),
        new(146, "串口输出包间隔", Packet, 0, 255, "0～255，单位为 1/4 字符时间"),
        new(151, "快速同步包数量", Mesh, 5, 65534),
        new(153, "接收包地址标签", Serial, 0, 1),
        new(158, "前向纠错", Air, 0, 7, "0 无 | 1 Hamming 7,4 | 2 Hamming 15,11 | 3 Hamming 31,24 | 5 BCH | 6 Golay | 7 RS 15,11"),
        new(163, "诊断口 CRC 检查", Status, 0, 1),
        new(180, "主跳频区域", Air, 0, 10),
        new(181, "次跳频区域", Air, 0, 10),
        new(183, "DCD 脉冲周期", Sync, 1, 255, "1～当前跳频信道数减 1，由固件校验"),
        new(184, "数据存活时间", Mesh, 1, 65535, "1～65535，单位 10 ms"),
        new(206, "次跳频图案", Air, 0, 49),
        new(214, "Aloha 时隙数", Mesh, 1, 255),
        new(215, "同步时隙数", Mesh, 1, 10),
        new(216, "同步占空周期", Mesh, 1, 100),
        new(217, "串口输出协议", Serial, 0, 1, "0 透明传输 | 1 Modbus RTU"),
        new(218, "串口输入帧格式", Serial, 0, 1, "0 透明传输 | 1 前置目标 MAC"),
        new(219, "路由请求超时", Mesh, 1, 10000, "1～10000，单位 10 ms"),
        new(220, "协调器等级", Mesh, 0, 255, "0～3 | 255"),
        new(221, "TDMA 发射起始时隙", Mesh, 1, 255),
        new(222, "Mesh 漫游", Mesh, 0, 1),
        new(223, "Mesh 路由", Mesh, 0, 1),
        new(224, "备用协调器切换阈值", Mesh, 0, 255),
        new(225, "压缩模式", Packet, 0, 1),
        new(232, "输入缓存数上限", Packet, 1, 255),
        new(234, "主机信道请求超时", Network, 1, 254),
        new(235, "点对点路由存活时间", Network, 1, 65535),
        new(236, "输出缓存数上限", Packet, 1, 65535),
        new(244, "信道接入方式", Mesh, 0, 2, "0 Aloha | 1 RTS/CTS | 2 TDMA"),
        new(245, "路由跳转开销", Mesh, 0, 255),
        new(247, "出厂区域代码", Status, 0, 0, ReadOnly: true),
        new(248, "同步超时", Sync, 4, 65534, "4～65534 帧或跳"),
        new(249, "每跳发包上限", Packet, 1, 255),
        new(250, "主机带宽", Network, 0, 100, "0～100 %"),
        new(251, "主机信道释放超时", Network, 1, 255),
        new(252, "从机信道分配包数", Network, 1, 255),
        new(10001, "载波检测 DCD", Serial, 0, 5, "0 常开 | 1 同步时 | 3 同步脉冲 | 4 有载波 | 5 无载波"),
        new(10002, "终端就绪 DTR", Serial, 0, 2, "0 忽略 | 2 控制命令模式", Cfg: true),
        new(10003, "硬件流控", Serial, 0, 3, "0 无 | 1 RS485 CTS 控制 | 3 RTS/CTS", Cfg: true),
        new(10004, "设备就绪 DSR", Serial, 0, 2, "0 常开 | 1 数据模式 | 2 唤醒时"),
    ];

    private static readonly IReadOnlyDictionary<int, Parameter> ById = Catalog.ToDictionary(item => item.Id);
    public static Parameter? Find(int id) => ById.GetValueOrDefault(id);

    public static IEnumerable<Parameter> List(RadioSnapshot snapshot) =>
        Catalog.Concat(snapshot.Values.Keys.Where(id => !ById.ContainsKey(id)).Select(Unknown));

    public static int HandshakeId(char code) => code switch { 'C' => 10001, 'D' => 10002, 'K' => 10003, 'S' => 10004, _ => 0 };

    public static string Describe(int id, string data) => id switch
    {
        101 => RadioSettings.Role(data),
        102 => RadioSettings.Rate(data),
        103 => RadioSettings.Rate(data, wireless: true),
        108 => RadioSettings.Power(data),
        110 when int.TryParse(data, out int format) && format is >= 1 and <= 10 => Formats[format - 1],
        133 => RadioSettings.Network(data),
        _ => data
    };

    public static bool IsEditable(RadioSnapshot snapshot, int id) =>
        Find(id) is { ReadOnly: false } && snapshot.Values.ContainsKey(id) && snapshot.Value(id) != "N/A";

    public static string Normalize(Parameter option, string text, bool mesh)
    {
        text = text.Trim();
        if (mesh && option.Id == 140)
        {
            if (!Regex.IsMatch(text, @"\A(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}\z"))
                throw new FormatException("Mesh 目标地址须为六组由冒号分隔的十六进制字节。");
            return text.ToUpperInvariant();
        }

        bool hex = mesh && option.Id == 105;
        var format = hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
        if (!uint.TryParse(text, format, CultureInfo.InvariantCulture, out uint number) ||
            number < option.Min || number > option.Max || !Defined(option.Id, number))
            throw new FormatException($"{option.Name}的可用值为 {option.Values}。");
        return number.ToString(hex ? "X" : "G", CultureInfo.InvariantCulture);
    }

    public static string Assignment(Edit edit) =>
        edit.Register < 10000 ? $"ATS{edit.Register}={edit.After}" : $"AT{Find(edit.Register)!.Code}{edit.After}";

    private static bool Defined(int id, uint value) => id switch
    {
        101 => value != 3,
        158 => value != 4,
        220 => value <= 3 || value == 255,
        10001 => value != 2,
        10002 => value != 1,
        10003 => value != 2,
        _ => true
    };

    private static Parameter Unknown(int id) =>
        new(id, id switch { 31 => "IO1 模式", 32 => "IO2 模式", 33 => "IO3 模式", 34 => "IO4 模式",
            90 => "PMP 自适应速率", 91 => "协议 ID", 154 => "共址网络", _ => "固件扩展字段" },
            "固件扩展", 0, 0, "手册未给出写入规则", ReadOnly: true);
}

// Code 显示 S 寄存器或串口控制命令编号。Values 为输入提示提供取值区间或编码含义。
// Find 查表，List 加上固件实际返回的未知项。HandshakeId 为 &C、&D、&K、&S 提供独立键值。
// Describe 将主要编码换算为界面显示值。IsEditable 根据手册权限和回包确认可写项。
// Normalize 验证十进制、十六进制地址和离散值。Assignment 从校验后的变更构造设置命令。
// Defined 检查不连续的取值集合。Unknown 为固件扩展项保留原始值和来源提示。
