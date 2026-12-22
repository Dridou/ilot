using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Hosting;

namespace IlotFans;

public sealed class FanService : BackgroundService
{
    // Safety settings: fixed here, not exposed to the channel.
    private const int FloorPercent = 25;
    private const float HotC = 85, CoolC = 78;
    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(20);
    private const string PipeName = "IlotFans";

    private readonly object _lock = new();
    private Computer? _pc;
    private int? _target;            // null = BIOS (automatic)
    private bool _hot;
    private DateTime _lastClient = DateTime.MinValue;
    private Snapshot _snap = new();

    public sealed class FanInfo { public string Name { get; set; } = ""; public int Rpm { get; set; } public bool Gpu { get; set; } }
    public sealed class Snapshot
    {
        public List<FanInfo> Fans { get; set; } = new();
        public float? Cpu { get; set; }
        public float? Gpu { get; set; }
        public int? Target { get; set; }
        public int? Applied { get; set; }
        public int Floor { get; set; } = FloorPercent;
        public bool Hot { get; set; }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        _pc = new Computer { IsMotherboardEnabled = true, IsCpuEnabled = true, IsGpuEnabled = true };
        _pc.Open();

        var pipe = Task.Run(() => PipeLoop(stop), stop);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                lock (_lock) Step();
                await Task.Delay(1000, stop);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_lock) { ReleaseAll(); _pc.Close(); }
        }
        await pipe.ContinueWith(_ => { });
    }

    // ───── Measure and apply, once per second ─────

    private void Step()
    {
        var fans = new List<FanInfo>();
        var controls = new List<ISensor>();
        float? cpu = null, gpu = null;

        foreach (var hw in _pc!.Hardware)
        {
            Visit(hw, fans, controls, ref cpu, ref gpu);
        }

        // Ilot has gone silent: hand control back to the BIOS.
        if (_target != null && DateTime.UtcNow - _lastClient > ClientTimeout)
        {
            _target = null;
            ReleaseAll();
        }

        float maxT = Math.Max(cpu ?? 0, gpu ?? 0);
        if (!_hot && maxT >= HotC) _hot = true;
        else if (_hot && maxT < CoolC) _hot = false;

        int? applied = null;
        if (_hot) applied = 100;
        else if (_target != null) applied = Math.Clamp(_target.Value, FloorPercent, 100);

        foreach (var c in controls)
        {
            if (applied == null) c.Control.SetDefault();
            else c.Control.SetSoftware(applied.Value);
        }

        _snap = new Snapshot { Fans = fans, Cpu = cpu, Gpu = gpu, Target = _target, Applied = applied, Hot = _hot };
    }

    private static void Visit(IHardware hw, List<FanInfo> fans, List<ISensor> controls, ref float? cpu, ref float? gpu)
    {
        hw.Update();
        bool isGpu = hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
        foreach (var s in hw.Sensors)
        {
            switch (s.SensorType)
            {
                case SensorType.Fan when s.Value is > 0:
                    fans.Add(new FanInfo { Name = s.Name, Rpm = (int)s.Value.Value, Gpu = isGpu });
                    break;
                // Only the motherboard fans follow the slider; the graphics card fans stay automatic.
                case SensorType.Control when s.Control != null && hw.HardwareType == HardwareType.SuperIO:
                    controls.Add(s);
                    break;
                case SensorType.Temperature when hw.HardwareType == HardwareType.Cpu && s.Value is float tc:
                    if (s.Name.Contains("Tctl") || s.Name.Contains("Package")) cpu = Math.Max(cpu ?? 0, tc);
                    break;
                case SensorType.Temperature when isGpu && s.Value is float tg:
                    if (s.Name == "GPU Core") gpu = Math.Max(gpu ?? 0, tg);
                    break;
            }
        }
        foreach (var sub in hw.SubHardware) Visit(sub, fans, controls, ref cpu, ref gpu);
    }

    private void ReleaseAll()
    {
        if (_pc == null) return;
        foreach (var hw in _pc.Hardware)
            foreach (var sub in hw.SubHardware.Prepend(hw))
                foreach (var s in sub.Sensors)
                    if (s.SensorType == SensorType.Control) s.Control?.SetDefault();
    }

    // ───── Local channel, restricted to the account that installed the service ─────

    private static PipeSecurity Security()
    {
        var ps = new PipeSecurity();
        // user.txt (written by install.ps1, next to the exe in Program Files) holds the one account allowed to talk to us.
        var cfg = Path.Combine(AppContext.BaseDirectory, "user.txt");
        if (!File.Exists(cfg)) cfg = Path.Combine(AppContext.BaseDirectory, "utilisateur.txt"); // early installs
        var sid = new SecurityIdentifier(File.ReadAllText(cfg).Trim());
        ps.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return ps;
    }

    private async Task PipeLoop(CancellationToken stop)
    {
        var security = Security();
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var server = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 256, 4096, security);
                await server.WaitForConnectionAsync(stop);

                var buf = new byte[32];
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
                cts.CancelAfter(1000);
                int n = await server.ReadAsync(buf, cts.Token);
                string cmd = Encoding.ASCII.GetString(buf, 0, n).Trim();
                string reply = Handle(cmd);
                var bytes = Encoding.UTF8.GetBytes(reply + "\n");
                await server.WriteAsync(bytes, cts.Token);
                await server.FlushAsync(cts.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch { await Task.Delay(100, CancellationToken.None); }
        }
    }

    private string Handle(string cmd)
    {
        lock (_lock)
        {
            if (cmd == "GET")
            {
                _lastClient = DateTime.UtcNow;
                return JsonSerializer.Serialize(_snap);
            }
            if (cmd == "AUTO")
            {
                _lastClient = DateTime.UtcNow;
                _target = null;
                ReleaseAll();
                return "OK";
            }
            if (cmd.StartsWith("SET ") && cmd.Length <= 7 && int.TryParse(cmd.AsSpan(4), out int p) && p is >= 0 and <= 100)
            {
                _lastClient = DateTime.UtcNow;
                _target = p;
                return "OK";
            }
            return "ERR";
        }
    }
}
