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
                var p = new MainWindow(preview: true);
                MainWindow = p;
                p.Show();
                _ = p.RenderPreviewAsync(e.Args[1], liveMedia: e.Args.Contains("--live-media"));
                return;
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

