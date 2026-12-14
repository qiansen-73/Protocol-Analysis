using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace P900;

internal sealed record RadioSnapshot(string Mac, string Firmware, string Port, int Baud,
    bool Cfg, DateTimeOffset ReadAt, SortedDictionary<int, string> Values, string Raw)
{
    public string Value(int register) => Values.GetValueOrDefault(register, "—");

    public static RadioSnapshot Parse(string raw, string port, int baud, bool cfg)
    {
        string[] lines = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? version = lines.FirstOrDefault(line => Regex.IsMatch(line, @"^v\d+\.\d+\b", RegexOptions.IgnoreCase));
        var mac = Regex.Match(raw, @"(?im)^\s*MAC:[ \t]*((?:[0-9a-f]{2}:){5}[0-9a-f]{2})\b");
        if (!lines.Any(line => line.Equals("p900", StringComparison.OrdinalIgnoreCase)) ||
            version is null || !mac.Success || lines.LastOrDefault() != "OK")
            throw new IOException("电台回包不完整，或型号无法确认为 P900。");

        var values = new SortedDictionary<int, string>();
        foreach (Match field in Regex.Matches(raw, @"(?i)\bS(\d{1,4})[ \t]*=[ \t]*([+\-\w:./]+)"))
        {
            int register = int.Parse(field.Groups[1].Value, CultureInfo.InvariantCulture);
            string value = field.Groups[2].Value;
            if (values.TryGetValue(register, out string? previous) && previous != value)
                throw new IOException($"回包中的 S{register} 出现冲突。");
            values[register] = value;
        }
        foreach (Match option in Regex.Matches(raw, @"(?m)(?:^|[ \t])&([CDKS])([0-9]+)(?=[\s]|$)"))
        {
            int id = Parameters.HandshakeId(option.Groups[1].Value[0]);
            string value = option.Groups[2].Value;
            if (values.TryGetValue(id, out string? previous) && previous != value)
                throw new IOException($"回包中的串口控制项 &{option.Groups[1].Value} 出现冲突。");
            values[id] = value;
        }

        if (!new[] { 101, 102, 103, 104, 108, 133, 140 }.All(values.ContainsKey))
            throw new IOException("电台回包缺少主要寄存器。");
        return new(mac.Groups[1].Value.ToUpperInvariant(), version, port, baud, cfg, DateTimeOffset.Now, values, raw);
    }

    public static RadioSnapshot Sample()
    {
        using var stream = typeof(RadioSnapshot).Assembly.GetManifestResourceStream("P900.Sample.txt")
            ?? throw new IOException("样例文件缺失。");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd(), "样例", 230400, false);
    }
}

// Value 返回寄存器原始值，缺失时显示占位符。
// Parse 要求完整型号、固件、MAC、结束行和主要寄存器，扫描同一行内的多个字段并拒绝冲突。
// Sample 读取内嵌的离线样例，供界面预览和模拟测试使用。

internal sealed record Field(int Register, string Name, uint Min, uint Max);
internal sealed record Edit(int Register, string Name, string Before, string After);
internal sealed record SettingsFile(int Version, RadioSnapshot Snapshot, SortedDictionary<int, string> Draft);
internal sealed record WriteReceipt(RadioSnapshot Snapshot, string Backup);

internal static class RadioSettings
{
    public static readonly Field[] Fields =
    [
        new(104, "网络地址", 0, uint.MaxValue),
        new(105, "本机地址", 1, 65534),
        new(140, "目标地址", 1, 65535),
        new(108, "发射功率", 20, 30),
        new(113, "重传次数", 0, 254),
    ];

    public static readonly int[] BaudRates = [230400, 115200, 57600, 38400, 28800, 19200, 14400, 9600, 7200, 4800, 3600, 2400, 1200, 600, 300];
    private static readonly int[] AirRates = [172800, 230400, 276480, 57600, 115200];
    private static readonly int[] PowerMw = [100, 125, 160, 200, 250, 320, 400, 500, 630, 800, 1000];

    public static string Rate(string value, bool wireless = false)
    {
        int[] rates = wireless ? AirRates : BaudRates;
        return int.TryParse(value, out int index) && index >= 0 && index < rates.Length ? $"{rates[index]} bps" : value;
    }

    public static string Power(string value) => int.TryParse(value, out int dbm) && dbm >= 20 && dbm <= 30
        ? $"{dbm} dBm  ·  {(dbm == 30 ? "1 W" : $"{PowerMw[dbm - 20]} mW")}" : $"{value} dBm";

    public static string Role(string value) => value switch { "0" => "主机", "1" => "中继", "2" => "从机", "4" => "协调器", "5" => "二级协调器", "6" => "备用协调器", _ => value };
    public static string Network(string value) => value switch { "0" => "点对多点", "1" => "点对点", "2" => "Mesh", "3" => "Mesh 漫游", _ => value };
    public static bool CanEdit(RadioSnapshot snapshot, int register) => Parameters.IsEditable(snapshot, register);

    public static List<Edit> Changes(RadioSnapshot snapshot, IReadOnlyDictionary<int, string> draft)
    {
        var changes = new List<Edit>();
        string network = draft.GetValueOrDefault(133, snapshot.Value(133)).Trim();
        string role = draft.GetValueOrDefault(101, snapshot.Value(101)).Trim();
        if (uint.TryParse(network, out uint modeCode))
            network = modeCode.ToString(CultureInfo.InvariantCulture);
        if (uint.TryParse(role, out uint roleCode))
            role = roleCode.ToString(CultureInfo.InvariantCulture);
        bool mesh = network is "2" or "3";
        foreach (var (register, input) in draft)
        {
            string before = snapshot.Value(register);
            if (input == before)
                continue;
            var field = Parameters.Find(register);
            if (field is null || !CanEdit(snapshot, register))
                throw new InvalidDataException($"电台尚未返回可写的 S{register}。");
            string after;
            try { after = Parameters.Normalize(field, input, mesh); }
            catch (FormatException error) { throw new InvalidDataException(error.Message, error); }
            if (!string.Equals(before, after, StringComparison.OrdinalIgnoreCase))
                changes.Add(new(register, field.Name, before, after));
        }
        if (changes.Any(edit => edit.Register is 101 or 133))
        {
            bool validRole = mesh ? role is "2" or "4" or "5" or "6" : role is "0" or "1" or "2";
            if (!validRole)
                throw new InvalidDataException("请把工作角色与目标组网模式一起选为兼容组合。");
        }
        if (changes.Any(edit => edit.Register == 105) && !mesh &&
            (role == "0" ? changes.First(edit => edit.Register == 105).After != "1" :
                changes.First(edit => edit.Register == 105).After == "1"))
            throw new InvalidDataException("点对点和点对多点的主机地址固定为 1。");
        if (changes.Any(edit => edit.Register is 111 or 112) &&
            uint.TryParse(draft.GetValueOrDefault(111, snapshot.Value(111)), out uint min) &&
            uint.TryParse(draft.GetValueOrDefault(112, snapshot.Value(112)), out uint max) && min > max)
            throw new InvalidDataException("最小包长不能大于最大包长。");
        return changes.OrderBy(edit => edit.Register switch { 133 => 0, 101 => 1, 112 when uint.TryParse(edit.Before, out var old) &&
            uint.TryParse(edit.After, out var next) && next > old => 2, _ => edit.Register + 10 }).ToList();
    }

    public static bool SameConfiguration(RadioSnapshot expected, RadioSnapshot actual, IReadOnlyList<Edit> changes)
    {
        if (expected.Mac != actual.Mac || expected.Firmware != actual.Firmware)
            return false;
        var target = Comparable(expected);
        var received = Comparable(actual);
        foreach (var edit in changes)
            target[edit.Register] = edit.After;
        if (!changes.Any(edit => edit.Register is 101 or 133))
            return target.Count == received.Count && target.All(item => EqualField(item.Value, received.GetValueOrDefault(item.Key)));
        return changes.All(edit => EqualField(edit.After, received.GetValueOrDefault(edit.Register))) &&
            target.Where(item => received.ContainsKey(item.Key)).All(item => EqualField(item.Value, received[item.Key]));
    }

    private static bool EqualField(string expected, string? actual) =>
        string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);

    private static SortedDictionary<int, string> Comparable(RadioSnapshot device) =>
        new(device.Values.Where(item => item.Key is not (20 or 123 or 124 or 125 or 41 or 42 or 43 or 44))
            .ToDictionary(item => item.Key, item => item.Value));
}

// Rate、Power、Role 和 Network 将手册中的编码转换为界面显示值。不能识别的编码保留原值。
// CanEdit 按产品手册与设备回包决定可编辑项。
// Changes 只收集实际变化，并验证类型、范围和点对点地址规则。
// SameConfiguration 核对回读。切换模式时允许可见字段增减，仍核对所有改动及共同字段。Comparable 排除瞬时状态量。
// EqualField 支持设备以不同大小写回显十六进制地址。

internal static class SettingsStorage
{
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };

    public static void Export(string path, RadioSnapshot snapshot, IReadOnlyList<Edit> edits)
    {
        var draft = new SortedDictionary<int, string>();
        foreach (var edit in edits)
            draft.Add(edit.Register, edit.After);
        string json = JsonSerializer.Serialize(new SettingsFile(1, snapshot, draft), Format);
        string pending = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(pending, json, new UTF8Encoding(false));
            _ = Import(pending);
            File.Move(pending, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(pending))
                File.Delete(pending);
        }
    }

    public static SettingsFile Import(string path)
    {
        if (new FileInfo(path).Length > 512 * 1024)
            throw new InvalidDataException("配置文件超过 512 KB。");
        var file = JsonSerializer.Deserialize<SettingsFile>(File.ReadAllText(path), Format);
        if (file is null || file.Version != 1 || file.Snapshot?.Raw is null || file.Draft is null)
            throw new InvalidDataException("无法识别此配置文件。");
        var parsed = RadioSnapshot.Parse(file.Snapshot.Raw, file.Snapshot.Port, file.Snapshot.Baud, file.Snapshot.Cfg);
        var snapshot = parsed with { ReadAt = file.Snapshot.ReadAt };
        _ = RadioSettings.Changes(snapshot, file.Draft);
        return file with { Snapshot = snapshot };
    }

    public static string Backup(RadioSnapshot snapshot, IReadOnlyList<Edit> edits)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "P900", "Backups");
        Directory.CreateDirectory(folder);
        string filename = $"{DateTime.Now:yyyyMMdd_HHmmss}_{snapshot.Mac.Replace(":", "")}_{Guid.NewGuid():N}.json";
        string path = Path.Combine(folder, filename);
        Export(path, snapshot, edits);
        return path;
    }
}

// Export 临时写入并重新打开验证，再替换目标文件，避免残缺文件覆盖现有备份。
// Import 从原始回包重新构造快照并校验草稿。导入文件不会触发串口操作。
// Backup 按设备地址和时间生成独立文件，在发送设置命令前保存原值和待写项。

internal interface ISerialLink : IDisposable
{
    int Read(byte[] buffer);
    void Send(byte[] data);
}

internal sealed class P900Radio(Func<string, int, ISerialLink> connect,
    Func<RadioSnapshot, IReadOnlyList<Edit>, string>? backupSettings = null)
{
    private static readonly byte[] Escape = Encoding.ASCII.GetBytes("+++");
    private static readonly byte[] ExitCommand = Encoding.ASCII.GetBytes("ATA\r");
    private const int Limit = 65536;

    public RadioSnapshot Read(string port, int baud, bool cfg) =>
        Session(port, baud, cfg, link => ReadConfig(link, port, baud, cfg));

    public WriteReceipt Write(RadioSnapshot baseline, IReadOnlyList<Edit> edits)
    {
        var submitted = edits.ToDictionary(edit => edit.Register, edit => edit.After);
        var changes = RadioSettings.Changes(baseline, submitted);
        if (changes.Count == 0)
            throw new InvalidOperationException("没有待保存的变更。");
        if (!baseline.Cfg && changes.Any(edit => Parameters.Find(edit.Register)?.Cfg == true))
            throw new InvalidOperationException("这次变更会影响本机配置入口。请按 CFG 重新读取，再写入相应参数。");

        string? backup = null;
        var sent = new List<int>();
        bool saveSent = false;
        bool saveAcknowledged = false;
        try
        {
            var stagedSnapshot = Session(baseline.Port, baseline.Baud, baseline.Cfg, link =>
            {
                var fresh = ReadConfig(link, baseline.Port, baseline.Baud, baseline.Cfg);
                if (!RadioSettings.SameConfiguration(baseline, fresh, []))
                    throw new IOException("设备身份或当前配置已变化。请重新读取后再编辑。");

                backup = (backupSettings ?? SettingsStorage.Backup)(fresh, changes);
                foreach (var edit in changes)
                {
                    sent.Add(edit.Register);
                    _ = Command(link, Parameters.Assignment(edit), 3);
                }

                var staged = ReadConfig(link, baseline.Port, baseline.Baud, baseline.Cfg);
                if (!RadioSettings.SameConfiguration(fresh, staged, changes))
                    throw new IOException("活动参数复核不一致。");

                saveSent = true;
                _ = Command(link, "AT&W", 5);
                saveAcknowledged = true;
                return staged;
            });

            var verified = Read(baseline.Port, baseline.Baud, baseline.Cfg);
            if (!RadioSettings.SameConfiguration(stagedSnapshot, verified, []))
                throw new IOException("保存后的配置与预期不一致。");
            return new(verified, backup!);
        }
        catch (Exception error) when (sent.Count != 0)
        {
            string stage = saveAcknowledged ? "收到保存回执，复核未完成。" :
                saveSent ? "保存结果未知。" : "未发送保存指令，活动值可能已变化。";
            throw new IOException($"{stage}\n已尝试写入 {string.Join("、", sent.Select(value => Parameters.Find(value)?.Code ?? $"S{value}"))}。\n{error.Message}\n备份 {backup}", error);
        }
    }

    private T Session<T>(string port, int baud, bool cfg, Func<ISerialLink, T> work)
    {
        using var link = connect(port, baud);
        string previous = Receive(link, 1.15);
        bool entered = false;
        if (cfg)
        {
            if (previous.Length != 0 && !CommandBanner(previous))
                throw new IOException("检测到串口数据，无法确认已按 CFG 进入命令模式。");
            _ = Command(link, "AT", 2);
        }
        else
        {
            if (previous.Length != 0)
                throw new IOException("检测到串口数据。请在链路空闲时读取，或选择已进入 CFG 模式。");
            link.Send(Escape);
            string response = Receive(link, 2.4, raw => HasResult(raw, "OK") || HasResult(raw, "ERROR"), 1.08);
            if (!CommandBanner(response))
                throw new IOException("未收到 P900 命令模式回执。请核对串口、供电和波特率。");
            entered = true;
        }

        Exception? failure = null;
        try
        {
            return work(link);
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            if (entered)
            {
                try
                {
                    // 等待迟到的查询回包结束，避免将它的 OK 识别为 ATA 的回执。
                    if (failure is not null)
                        _ = Receive(link, 0.8);
                    link.Send(ExitCommand);
                    string reply = Receive(link, 3, raw => ResultAfterEcho(raw, "ATA") ||
                        (failure is null && BareResult(raw)));
                    if (!ResultAfterEcho(reply, "ATA", "OK") && (failure is not null || !BareResult(reply, "OK")))
                        throw new IOException("未确认退出命令模式。");
                }
                catch (Exception exitError)
                {
                    throw new IOException($"{failure?.Message}{(failure is null ? "" : "\n")}返回透传未确认。{exitError.Message}", exitError);
                }
            }
        }
    }

    private static RadioSnapshot ReadConfig(ISerialLink link, string port, int baud, bool cfg)
    {
        string extended = Command(link, "AT&V1", 12, acceptError: true);
        if (HasResult(extended, "ERROR"))
            return RadioSnapshot.Parse(Command(link, "AT&V", 5), port, baud, cfg);
        try { return RadioSnapshot.Parse(extended, port, baud, cfg); }
        catch (IOException)
        {
            string standard = Command(link, "AT&V", 5);
            return RadioSnapshot.Parse(extended + "\n" + standard, port, baud, cfg);
        }
    }

    private static string Command(ISerialLink link, string cmd, double seconds, bool acceptError = false)
    {
        link.Send(Encoding.ASCII.GetBytes(cmd + "\r"));
        string reply = Receive(link, seconds, raw => HasResult(raw, "OK") || HasResult(raw, "ERROR"));
        if (acceptError && HasResult(reply, "ERROR"))
            return reply;
        if (!HasResult(reply, "OK") || HasResult(reply, "ERROR"))
            throw new IOException(HasResult(reply, "ERROR") ? $"电台拒绝 {cmd}。" : $"等待 {cmd} 完整回执超时。");
        return reply;
    }

    private static bool CommandBanner(string raw) => Regex.IsMatch(raw, @"\A[ \r\n+]*NO CARRIER[ \r\n]+OK[ \r\n]+\z");
    private static bool HasResult(string raw, string code) =>
        Regex.IsMatch(raw, $@"(?:\A|[\r\n])[ \t]*{code}[ \t]*(?=[\r\n])");

    private static bool BareResult(string raw, string result = "(?:OK|ERROR)") =>
        Regex.IsMatch(raw, $@"\A[ \r\n]*{result}[ \t]*[\r\n]+\z");

    private static bool ResultAfterEcho(string raw, string echo, string result = "(?:OK|ERROR)") =>
        Regex.IsMatch(raw, $@"(?:\A|[\r\n])[ \t]*{echo}[ \t]*[\r\n]+[ \t]*{result}[ \t]*(?=[\r\n])");

    private static string Receive(ISerialLink link, double seconds, Func<string, bool>? done = null, double min = 0)
    {
        var clock = Stopwatch.StartNew();
        var output = new StringBuilder();
        var bytes = new byte[4096];
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            int received = link.Read(bytes);
            if (received > 0)
            {
                output.Append(Encoding.ASCII.GetString(bytes, 0, received));
                if (output.Length > Limit)
                    throw new IOException("串口回包超过 64 KB。");
            }
            if (clock.Elapsed.TotalSeconds >= min && done?.Invoke(output.ToString()) == true)
                break;
            if (received == 0)
                Thread.Sleep(12);
        }
        return output.ToString();
    }
}

// Read 开立一次独占会话，读取快照并按进入方式恢复透传或保留 CFG。
// Write 重读并核对设备、备份、逐项应用、保存前复核、保存，再开启独立会话复核。
// Session 管理前置静默、命令模式确认和退出，任何阶段失败均释放本机串口。
// ReadConfig 优先读 AT&V1。固件拒绝扩展查询时回退到 AT&V，返回仅有扩展值时补读身份和常用字段。
// Command 每次只发送一条命令并等待独立结果行。
// CommandBanner 和 HasResult 检查完整响应。ResultAfterEcho 验证 ATA 回显和返回值。
// BareResult 用于无回显的正常退出，前序指令失败时要求 ATA 回显以排除迟到结果。
// Receive 将多段串口数据拼成完整文本，并限制等待时间和缓冲区大小。
