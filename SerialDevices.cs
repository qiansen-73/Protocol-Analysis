using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace P900;

internal sealed record PortInfo(string Port, string Name, string Maker = "", string Hardware = "", string Location = "")
{
    public override string ToString() => Name == Port ? Port : $"{Port}  ·  {Name}";
    public string Details => string.Join("  ·  ", new[] { Maker, Hardware, Location }.Where(value => value.Length != 0));
}

internal static class SerialDevices
{
    public static PortInfo[] Present()
    {
        string[] ports = WindowsSerial.Ports();
        var metadata = new Dictionary<string, PortInfo>(StringComparer.OrdinalIgnoreCase);
        Guid portClass = new("4d36e978-e325-11ce-bfc1-08002be10318");
        IntPtr set = SetupDiGetClassDevs(ref portClass, null, IntPtr.Zero, 2);
        if (set != new IntPtr(-1))
        {
            try
            {
                for (uint index = 0; ; index++)
                {
                    var device = new DeviceInfo { Size = Marshal.SizeOf<DeviceInfo>() };
                    if (!SetupDiEnumDeviceInfo(set, index, ref device))
                        break;
                    string? port = ReadPort(set, ref device);
                    if (port is null || !ports.Contains(port, StringComparer.OrdinalIgnoreCase))
                        continue;
                    string friendly = Property(set, ref device, 12);
                    if (friendly.Length == 0)
                        friendly = Property(set, ref device, 0);
                    friendly = Regex.Replace(friendly, @"\s+\(COM\d+\)$", "", RegexOptions.IgnoreCase);
                    metadata[port] = new(port, friendly.Length == 0 ? port : friendly,
                        Property(set, ref device, 11), Property(set, ref device, 1), Property(set, ref device, 13));
                }
            }
            finally { _ = SetupDiDestroyDeviceInfoList(set); }
        }
        return ports.Select(port => metadata.GetValueOrDefault(port) ?? new PortInfo(port, port)).ToArray();
    }

    private static string? ReadPort(IntPtr set, ref DeviceInfo device)
    {
        IntPtr native = SetupDiOpenDevRegKey(set, ref device, 1, 0, 1, 0x20019);
        if (native == new IntPtr(-1))
            return null;
        using var handle = new SafeRegistryHandle(native, true);
        using var key = RegistryKey.FromHandle(handle);
        return key.GetValue("PortName") as string;
    }

    private static string Property(IntPtr set, ref DeviceInfo device, uint property)
    {
        var bytes = new byte[4096];
        if (!SetupDiGetDeviceRegistryProperty(set, ref device, property, out _, bytes, (uint)bytes.Length, out uint used))
            return "";
        return System.Text.Encoding.Unicode.GetString(bytes, 0, (int)used).Split('\0')[0].Trim();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        public int Size;
        public Guid ClassGuid;
        public uint Instance;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, IntPtr window, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DeviceInfo device);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiOpenDevRegKey(IntPtr set, ref DeviceInfo device, uint scope, uint profile, uint type, uint access);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceRegistryPropertyW", SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr set, ref DeviceInfo device, uint property,
        out uint type, [Out] byte[] buffer, uint length, out uint used);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}

// ToString 生成下拉列表项。Details 将可用的厂商、硬件编号和位置信息组合显示。
// Present 以 Windows 在线串口映射为准，用 SetupAPI 补齐说明，保留没有设备详情的端口。
// ReadPort 读取设备注册表中的逻辑串口名。Property 提取 Windows 返回的具体设备属性。
// SetupDiGetClassDevs、SetupDiEnumDeviceInfo 和 SetupDiDestroyDeviceInfoList 管理在线设备列表。
// SetupDiOpenDevRegKey 打开设备键，SetupDiGetDeviceRegistryProperty 读取设备元数据。
