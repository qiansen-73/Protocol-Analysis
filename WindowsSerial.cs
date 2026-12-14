using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace P900;

internal sealed class WindowsSerial : ISerialLink
{
    private readonly SafeFileHandle handle;
    private readonly Dcb previous;
    private readonly Timeouts previousTimeouts;

    public WindowsSerial(string port, int baud)
    {
        if (!Regex.IsMatch(port, @"\ACOM[1-9][0-9]*\z", RegexOptions.IgnoreCase) || !RadioSettings.BaudRates.Contains(baud))
            throw new ArgumentException("串口或波特率无效。");
        handle = CreateFile($@"\\.\{port}", 0xC0000000, 0, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            handle.Dispose();
            throw new IOException($"无法打开 {port}。{(error.NativeErrorCode is 5 or 32 ? "串口可能正被其他程序使用。" : error.Message)}", error);
        }

        previous.Length = (uint)Marshal.SizeOf<Dcb>();
        bool restoreNeeded = false;
        try
        {
            Check(GetCommState(handle, ref previous), "查询串口状态");
            Check(GetCommTimeouts(handle, out previousTimeouts), "查询串口超时");
            restoreNeeded = true;
            var active = previous;
            active.Baud = (uint)baud;
            active.ByteSize = 8;
            active.StopBits = active.Parity = 0;
            // 保留打开时的 DTR/RTS 控制状态。仅设置主机串口为 8N1、无数据流控。
            active.Flags = (previous.Flags & 0x3030) | 1;
            Check(SetCommState(handle, ref active), "设置主机串口");
            var timeout = new Timeouts { ReadInterval = uint.MaxValue, WriteConstant = 750 };
            Check(SetCommTimeouts(handle, ref timeout), "设置主机串口超时");
        }
        catch
        {
            if (restoreNeeded)
                Restore();
            handle.Dispose();
            throw;
        }
    }

    public static string[] Ports()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        return key?.GetValueNames().Select(name => key.GetValue(name) as string)
            .OfType<string>().Where(value => Regex.IsMatch(value, @"^COM[1-9][0-9]*$"))
            .Distinct().OrderBy(value => int.Parse(value[3..])).ToArray() ?? [];
    }

    public int Read(byte[] buffer)
    {
        Check(ReadFile(handle, buffer, (uint)buffer.Length, out uint read, IntPtr.Zero), "接收串口数据");
        return (int)read;
    }

    public void Send(byte[] data)
    {
        Check(WriteFile(handle, data, (uint)data.Length, out uint sent, IntPtr.Zero), "发送串口数据");
        if (sent != data.Length)
            throw new IOException("串口未发送完整指令。");
    }

    private static void Check(bool success, string action)
    {
        if (!success)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            throw new IOException($"{action}失败。{error.Message}", error);
        }
    }

    private void Restore()
    {
        var dcb = previous;
        var timeout = previousTimeouts;
        _ = SetCommState(handle, ref dcb);
        _ = SetCommTimeouts(handle, ref timeout);
    }

    public void Dispose()
    {
        if (!handle.IsClosed)
        {
            Restore();
            handle.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Length, Baud, Flags;
        public ushort Reserved, XonLimit, XoffLimit;
        public byte ByteSize, Parity, StopBits, Xon, Xoff, Error, Eof, Event;
        public ushort Reserved2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timeouts
    {
        public uint ReadInterval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommState(SafeFileHandle file, ref Dcb dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle file, ref Dcb dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommTimeouts(SafeFileHandle file, out Timeouts timeouts);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle file, ref Timeouts timeouts);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle file, [Out] byte[] buffer, uint count, out uint transferred, IntPtr operation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle file, byte[] buffer, uint count, out uint transferred, IntPtr operation);
}

// WindowsSerial 独占打开指定串口，保存电脑原有的 DCB 和超时设置，并配置本次通信速率。
// Ports 通过 Windows 的串口设备映射枚举 COM 口，枚举过程无需打开串口。
// Read 读取驱动缓冲区已有的字节。Send 发送单条命令并校验写入长度。
// Check 将 Windows 错误码转成可定位操作的消息。Restore 恢复电脑串口的原有设置。
// Dispose 恢复并关闭串口句柄。Dcb 和 Timeouts 保持 Win32 数据结构的内存布局。
// CreateFile 打开设备句柄。GetCommState / SetCommState 读取或设置串口参数。
// GetCommTimeouts / SetCommTimeouts 读取或设置主机读写超时。ReadFile / WriteFile 负责底层字节传输。
