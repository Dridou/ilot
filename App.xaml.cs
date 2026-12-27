using System.Linq;
using System.Threading;
using System.Windows;

namespace Ilot
{
    public partial class App : Application
    {
        private Mutex? _single;

        protected override void OnStartup(StartupEventArgs e)
        {
            if (e.Args.Length >= 2 && e.Args[0] is "--preview" or "--apercu")
            {
                base.OnStartup(e);
                var p = new MainWindow(preview: true, taskbar: e.Args.Contains("--taskbar"));
                MainWindow = p;
                p.Show();
                _ = p.RenderPreviewAsync(e.Args[1], liveMedia: e.Args.Contains("--live-media"), volume: e.Args.Contains("--volume"),
                    mic: e.Args.Contains("--mic-muted") ? "muted" : e.Args.Contains("--mic-link") ? "link" : e.Args.Contains("--mic") ? "on" : null);
                return;
            }
            // "--pulse": asks the running island to pulse, then leaves. Opens nothing.
            if (e.Args.Contains("--pulse")) { Native.SendPulse(); Shutdown(); return; }
            // "--alarm <text>": the running island shows the text and keeps pulsing until the mouse goes over it.
            // Exit code 1 when no island took it. "--alarm-stop" ends it from the command line.
            if (e.Args.Contains("--alarm-stop")) { Native.SendAlarmStop(); Shutdown(); return; }
            int alarm = System.Array.IndexOf(e.Args, "--alarm");
            if (alarm >= 0) { Shutdown(Native.SendAlarm(string.Join(" ", e.Args.Skip(alarm + 1))) > 0 ? 0 : 1); return; }
            // "--discord-refresh": renews the stored Discord authorization now. Exit code 0 when Discord accepted.
            if (e.Args.Contains("--discord-refresh"))
            {
                bool ok = System.Threading.Tasks.Task.Run(() => DiscordMic.RefreshStoredAsync(Settings.Load().DiscordAppId)).Result;
                Shutdown(ok ? 0 : 1); return;
            }
            // Only one copy of Ilot at a time.
            _single = new Mutex(true, "Ilot.SingleInstance", out bool first);
            if (!first) { Shutdown(); return; }
            base.OnStartup(e);
            var w = new MainWindow();
            MainWindow = w;
            w.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _single?.Dispose();
            base.OnExit(e);
        }
    }
}

