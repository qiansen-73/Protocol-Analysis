using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using P900;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--render", string path])
        {
            RenderWindow(path);
            return;
        }

        var sample = RadioSnapshot.Sample();
        Check(sample.Value(102) == "0" && sample.Value(103) == "0" && sample.Value(123) == "N/A", "parse paired fields");
        Check(RadioSettings.Rate("0") == "230400 bps" && RadioSettings.Rate("0", true) == "172800 bps", "serial / RF decoding");
        Expect<IOException>(() => RadioSnapshot.Parse(sample.Raw.Replace("\nOK", "\nS104=1\nOK"), "COM29", 230400, false), "reject conflicting reply");
        Expect<InvalidDataException>(() => RadioSettings.Changes(sample, new Dictionary<int, string> { [108] = "30\rAT&W" }), "reject injected value");
        Check(RadioSettings.Changes(sample, new Dictionary<int, string> { [140] = "9" }).Count == 1, "PMP destination exposed");
        Check(RadioSettings.Changes(sample, new Dictionary<int, string> { [102] = "2", [103] = "2", [110] = "3" }).Count == 3,
            "documented serial and RF fields exposed");
        Check(RadioSettings.Changes(sample, new Dictionary<int, string> { [10003] = "3" }).Count == 1, "hardware flow setting parsed");
        Expect<InvalidDataException>(() => RadioSettings.Changes(sample, new Dictionary<int, string> { [123] = "9" }), "read-only RSSI");
        Expect<InvalidDataException>(() => RadioSettings.Changes(sample, new Dictionary<int, string> { [158] = "4" }), "invalid FEC option");
        Check(Parameters.Normalize(Parameters.Find(140)!, "ff:ff:ff:ff:ff:ff", true) == "FF:FF:FF:FF:FF:FF", "normalize Mesh destination");
        Expect<InvalidDataException>(() => RadioSettings.Changes(sample, new Dictionary<int, string> { [105] = "1" }), "master address reserved");
        var edits = RadioSettings.Changes(sample, new Dictionary<int, string> { [108] = "23" });

        string pathForFile = Path.Combine(Path.GetTempPath(), $"p900_{Guid.NewGuid():N}.json");
        try
        {
            SettingsStorage.Export(pathForFile, sample, edits);
            var file = SettingsStorage.Import(pathForFile);
            Check(file.Draft[108] == "23" && file.Snapshot.Value(108) == "30", "export/import keeps original plus draft");
        }
        finally
        {
            File.Delete(pathForFile);
        }

        var simulator = new Emulator(sample.Raw);
        var radio = new P900Radio(simulator.Connect, (_, _) => { simulator.Events.Add("BACKUP"); return "test.json"; });
        var read = radio.Read("COM29", 230400, false);
        Check(read.Mac == sample.Mac && read.Value(108) == "30", "read fragmented AT&V");
        Check(simulator.Events.SequenceEqual(new[] { "+++", "AT&V1", "ATA" }), "extended read-only command trace");

        simulator.Events.Clear();
        var written = radio.Write(read, edits);
        Check(written.Snapshot.Value(108) == "23", "write and independently reread");
        Check(simulator.Events.SequenceEqual(new[] { "+++", "AT&V1", "BACKUP", "ATS108=23", "AT&V1", "AT&W", "ATA", "+++", "AT&V1", "ATA" }), "ordered save trace");

        simulator.Events.Clear();
        Expect<IOException>(() => radio.Write(read, edits), "stale baseline");
        Check(!simulator.Events.Any(command => command.StartsWith("ATS") || command == "AT&W"), "stale baseline prevents writes");

        simulator.Events.Clear();
        simulator.Reject = true;
        var next = RadioSettings.Changes(written.Snapshot, new Dictionary<int, string> { [108] = "21", [113] = "2" });
        Expect<IOException>(() => radio.Write(written.Snapshot, next), "failed set stops batch");
        Check(simulator.Events.Contains("ATS108=21") && !simulator.Events.Contains("ATS113=2") &&
            !simulator.Events.Contains("AT&W") && simulator.Events.Last() == "ATA", "failure leaves save unsent and tries exit");

        simulator.Events.Clear();
        var cfg = radio.Read("COM29", 9600, true);
        Check(cfg.Cfg && simulator.Events.SequenceEqual(new[] { "AT", "AT&V1" }), "CFG preserves command mode");
        simulator.Events.Clear();
        simulator.OldFirmware = true;
        _ = radio.Read("COM29", 230400, false);
        Check(simulator.Events.SequenceEqual(new[] { "+++", "AT&V1", "AT&V", "ATA" }), "legacy AT&V fallback");
        simulator.OldFirmware = false;
        simulator.ExtraOnly = true;
        Check(radio.Read("COM29", 230400, false).Value(225) == "1", "extended registers merge with base identity");
        simulator.Events.Clear();
        Expect<InvalidOperationException>(() => radio.Write(read,
            RadioSettings.Changes(read, new Dictionary<int, string> { [102] = "2" })), "normal mode guards serial changes");
        Check(simulator.Events.Count == 0, "serial settings guard avoids opening the port");
        foreach (var port in SerialDevices.Present())
            Console.WriteLine($"PORT {port}  {port.Details}");
    }

    private static void RenderWindow(string path)
    {
        _ = new Application();
        var window = new MainWindow();
        var root = (FrameworkElement)window.Content;
        window.ApplyTemplate();
        var ports = (ComboBox)window.FindName("PortChoice");
        ports.SelectedItem = ports.Items.Cast<object>().FirstOrDefault(item => item.ToString()?.StartsWith("COM29  ") == true);
        var sample = typeof(MainWindow).GetMethod("Sample_Click", BindingFlags.NonPublic | BindingFlags.Instance)!;
        sample.Invoke(window, [window, new RoutedEventArgs()]);
        var editors = (System.Windows.Controls.Primitives.UniformGrid)window.FindName("Editors");
        var edit = (ComboBox)((StackPanel)editors.Children[3]).Children[1];
        edit.SelectedValue = "23";
        Check(((Button)window.FindName("PreviewButton")).IsEnabled, "draft enables preview");
        Check(((TextBlock)window.FindName("SourceLabel")).Text == "离线样例", "sample clearly identified");
        var reset = typeof(MainWindow).GetMethod("Reset_Click", BindingFlags.NonPublic | BindingFlags.Instance)!;
        reset.Invoke(window, [window, new RoutedEventArgs()]);
        Check((string)edit.SelectedValue == "30" && !((Button)window.FindName("PreviewButton")).IsEnabled,
            "reset restores prior value");

        edit.SelectedValue = "23";
        WriteImage(root, path, 920, 650);

        var snapshot = typeof(MainWindow).GetField("snapshot", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        var advancedType = typeof(MainWindow).Assembly.GetType("P900.AllParametersWindow")!;
        var dialog = (Window)Activator.CreateInstance(advancedType, window, snapshot, new Dictionary<int, string> { [108] = "23" })!;
        var table = (DataGrid)advancedType.GetField("grid", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(dialog)!;
        Check(table.Items.Count >= 25, "advanced table lists returned writable settings");
        WriteImage((FrameworkElement)dialog.Content, Path.Combine(Path.GetDirectoryName(path)!, "P900_全部参数.png"), 940, 590);
        dialog.Close();
        window.Close();
    }

    private static void WriteImage(FrameworkElement root, string path, int width, int height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void Check(bool value, string description)
    {
        if (!value)
            throw new Exception(description);
        Console.WriteLine($"PASS {description}");
    }

    private static void Expect<T>(Action work, string description) where T : Exception
    {
        try { work(); }
        catch (T) { Check(true, description); return; }
        throw new Exception(description);
    }
}

// Main executes the protocol, file and transaction checks or starts the optional interface smoke test.
// RenderWindow exercises the sample, undo controls and advanced parameter bindings.
// WriteImage measures the WPF content and saves it as an image.
// Check fails a false assertion. Expect checks that an unsafe or invalid operation returns the expected error.

internal sealed class Emulator(string raw)
{
    public readonly List<string> Events = [];
    public bool Reject;
    public bool OldFirmware;
    public bool ExtraOnly;
    private string state = raw;

    public ISerialLink Connect(string port, int speed) => new Link(this);

    private sealed class Link(Emulator radio) : ISerialLink
    {
        private readonly Queue<(byte[] Data, DateTimeOffset Available)> queue = new();

        public int Read(byte[] buffer)
        {
            if (!queue.TryPeek(out var chunk) || DateTimeOffset.UtcNow < chunk.Available)
                return 0;
            queue.Dequeue();
            chunk.Data.CopyTo(buffer, 0);
            return chunk.Data.Length;
        }

        public void Send(byte[] data)
        {
            string cmd = Encoding.ASCII.GetString(data).Trim();
            radio.Events.Add(cmd);
            switch (cmd)
            {
                case "+++":
                    Add("\r\nNO CARRIER\r\nOK\r\n");
                    break;
                case "AT&V1" when radio.OldFirmware:
                    Add("AT&V1\r\nERROR\r\n");
                    break;
                case "AT&V1" when radio.ExtraOnly:
                    Add("AT&V1\r\nCompression S225=1\r\nOK\r\n");
                    break;
                case "AT&V":
                case "AT&V1":
                    Add("AT");
                    Add(cmd[2..] + "\r\n" + radio.state, 250);
                    break;
                case "AT":
                case "ATA":
                case "AT&W":
                    Add($"{cmd}\r\nOK\r\n");
                    break;
                case "ATS108=23" when !radio.Reject:
                    radio.state = radio.state.Replace("S108=30", "S108=23");
                    Add($"{cmd}\r\nOK\r\n");
                    break;
                default:
                    Add($"{cmd}\r\nERROR\r\n");
                    break;
            }
        }

        private void Add(string data, int delayMs = 0) =>
            queue.Enqueue((Encoding.ASCII.GetBytes(data), DateTimeOffset.UtcNow.AddMilliseconds(delayMs)));

        public void Dispose() => queue.Clear();
    }
}

// Connect returns an isolated in-memory serial session. Read delivers queued bytes once their delay expires.
// Send records the exact command and emulates the modem's success, rejection and delayed response.
// Add queues a response fragment. Dispose removes pending data when the simulated port closes.
