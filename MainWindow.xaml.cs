using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.IO.Path;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using Windows.Media.Control;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Ilot
{
    public partial class MainWindow : Window
    {
        // Island sizes (in WPF pixels, before scaling)
        private const double CompactH = 32, HudW = 270;
        private const double ExpandedWMusic = 646, ExpandedWNoMusic = 464, ExpandedH = 144;
        private const double BigW = 1000, BigH = 306;
        private const double PulseW = 230, PulseH = 54;
        private const double RingSize = 66, RingThick = 5;

        private readonly Spring _w = new(190), _h = new(CompactH);
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;
        private bool _animating;

        private bool _expanded, _hud, _playing, _optionsOpen;
        private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
        private readonly DispatcherTimer _leaveTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
        private readonly DispatcherTimer _hudTimer = new() { Interval = TimeSpan.FromMilliseconds(1600) };
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _pulseTimer = new() { Interval = TimeSpan.FromSeconds(2.8) };
        private readonly DispatcherTimer _procKick = new() { Interval = TimeSpan.FromMilliseconds(700) };
        private readonly DispatcherTimer _frontTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

        // Page of the open island: 0 = time + gauges, 1 = programs
        private int _page;
        private bool _pulse;
        private int _lastHour = -1;
        private readonly ProcessSampler _procs = new();
        private readonly List<ProcRowUi> _rows = new();
        private TextBlock? _hdrCpu, _hdrRam, _hdrVram;

        private IntPtr _hwnd;
        private Forms.NotifyIcon? _tray;
        private Forms.ToolStripMenuItem? _trayToggle;
        private bool _userHidden;

        private readonly Settings _s;
        private bool _loadingOptions;

        // Music
        private GlobalSystemMediaTransportControlsSessionManager? _media;
        private GlobalSystemMediaTransportControlsSession? _session;
        private bool _hasCover;

        // Discord microphone
        private DiscordMic? _mic;
        private bool _micShown;
        private static readonly Brush MicMutedBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x5C));

        // Volume
        private MMDeviceEnumerator? _audioEnum;
        private MMDevice? _speaker;

        /// Dates and numbers follow the Windows language.
        private static CultureInfo Fr => CultureInfo.CurrentCulture;
        private readonly bool _preview;

        public MainWindow(bool preview = false, bool taskbar = false)
        {
            _preview = preview;
            _s = preview ? new Settings { Accent = "#A78BFA", Dock = taskbar ? "taskbar" : "top" } : Settings.Load();
            InitializeComponent();
            if (preview) IsHitTestVisible = false; // a passing mouse must not change the captures
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
            Top = 0;

            _hoverTimer.Tick += (_, _) => { _hoverTimer.Stop(); if (Island.IsMouseOver && !OverMiniMic && _s.Mode == "hover") SetExpanded(true); };
            _leaveTimer.Tick += (_, _) => { _leaveTimer.Stop(); if (!Island.IsMouseOver && !_optionsOpen && _s.Mode != "open") SetExpanded(false); };
            _hudTimer.Tick += (_, _) => { _hudTimer.Stop(); _hud = false; UpdateLayers(); };
            _tick.Tick += (_, _) => OnTick();
            _pulseTimer.Tick += (_, _) => { _pulseTimer.Stop(); _pulse = false; UpdateLayers(); };
            _procKick.Tick += (_, _) => { _procKick.Stop(); RefreshProcs(); };
            _frontTimer.Tick += (_, _) => { if (IsVisible) Native.KeepOnTop(_hwnd); };
            BuildProcRows();
            _fanSend.Tick += (_, _) => SendFanTarget();

            Loaded += async (_, _) =>
            {
                ApplySettings();
                OnTick();
                if (_preview) return;
                _tick.Start();
                CreateTray();
                InitVolume();
                InitMic();
                await InitMediaAsync();
            };
            Closed += (_, _) => Cleanup();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakePassive(_hwnd);
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        }

        // Clicking the island never steals focus from the window you're working in.
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == Native.WM_MOUSEACTIVATE) { handled = true; return new IntPtr(Native.MA_NOACTIVATE); }
            if (msg == Native.WM_PULSE && !_preview) { handled = true; HourPulse(DateTime.Now, force: true, text: "NEW"); }
            if (msg == Native.WM_ALARM_STOP && !_preview) { handled = true; StopAlarm(); }
            if (msg == Native.WM_COPYDATA && !_preview && Native.ReadAlarm(l) is string alarm)
            {
                handled = true;
                StartAlarm(alarm);
                return new IntPtr(1);
            }
            return IntPtr.Zero;
        }

        // ───────────── Settings ─────────────

        private void ApplySettings()
        {
            // Accent color
            var c = (Color)ColorConverter.ConvertFromString(_s.Accent);
            Resources["Accent"] = new SolidColorBrush(c);
            Glow.Color = c;
            Island.BorderBrush = new SolidColorBrush(Color.FromArgb(0x1A, c.R, c.G, c.B));

            // Size
            IslandScale.ScaleX = IslandScale.ScaleY = _s.Scale;

            // Content
            CompactStats.Visibility = _s.CompactStats ? Visibility.Visible : Visibility.Collapsed;
            MusicCol.Visibility = MusicSep.Visibility = _s.Music ? Visibility.Visible : Visibility.Collapsed;
            UpdateMusicCompact();

            ApplyDock();
            ApplyLayout();
            if (_s.Mode == "open") _expanded = !_alarm;
            else if (_expanded && !_preview && !Island.IsMouseOver && !_optionsOpen) _expanded = false;

            OnTick();
            RefreshStats();
            UpdateLayers();
            if (!_s.HideFullscreen && !_userHidden && !IsVisible) Show();
        }

        private void LoadOptionsIntoPanel()
        {
            _loadingOptions = true;
            ModeHover.IsChecked = _s.Mode == "hover";
            ModeClick.IsChecked = _s.Mode == "click";
            ModeOpen.IsChecked = _s.Mode == "open";
            DockTop.IsChecked = !Low;
            DockTaskbar.IsChecked = Low;
            OptStats.IsChecked = _s.CompactStats;
            PulseBig.IsChecked = _s.HourPulse == "big";
            PulseGlow.IsChecked = _s.HourPulse == "glow";
            PulseOff.IsChecked = _s.HourPulse == "off";
            SortRam.IsChecked = _s.ProcSort != "cpu" && _s.ProcSort != "vram";
            SortCpu.IsChecked = _s.ProcSort == "cpu";
            SortVram.IsChecked = _s.ProcSort == "vram";
            OptMusic.IsChecked = _s.Music;
            OptFullscreen.IsChecked = _s.HideFullscreen;
            OptStartup.IsChecked = IsStartupOn();
            SizeS.IsChecked = _s.Scale < 0.95;
            SizeM.IsChecked = _s.Scale >= 0.95 && _s.Scale <= 1.05;
            SizeL.IsChecked = _s.Scale > 1.05;
            foreach (var child in AccentDots.Children)
                if (child is RadioButton rb) rb.IsChecked = string.Equals((string)rb.Tag, _s.Accent, StringComparison.OrdinalIgnoreCase);
            _loadingOptions = false;
        }

        private void Commit()
        {
            if (_loadingOptions) return;
            _s.Save();
            ApplySettings();
        }

        private void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (_loadingOptions) return;
            _s.Mode = sender == ModeOpen ? "open" : sender == ModeClick ? "click" : "hover";
            Commit();
        }

        private void Dock_Checked(object sender, RoutedEventArgs e)
        {
            if (_loadingOptions) return;
            _s.Dock = sender == DockTaskbar ? "taskbar" : "top";
            OptionsPopup.IsOpen = false; // the panel would stay where the island was
            Commit();
        }

        /// In the taskbar: the island is a pill over the middle of the Windows taskbar and opens upward.
        private bool Low => _s.Dock == "taskbar";

        private void ApplyDock()
        {
            bool low = Low;
            Top = low ? SystemParameters.PrimaryScreenHeight - Height : 0;
            var side = low ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            Island.VerticalAlignment = side;
            // Centered in the height of the taskbar (a small gap when the taskbar is elsewhere or hidden).
            double bar = SystemParameters.PrimaryScreenHeight - SystemParameters.WorkArea.Bottom;
            Island.Margin = new Thickness(0, 0, 0, low ? Math.Max(4, (bar - CompactH * _s.Scale) / 2) : 0);
            Island.BorderThickness = low ? new Thickness(1) : new Thickness(1, 0, 1, 1);
            // The closed states stay against the fixed edge while the island grows.
            foreach (var layer in new FrameworkElement[] { CompactLayer, HudLayer, PulseLayer, AlarmLayer }) layer.VerticalAlignment = side;
            OptionsPopup.Placement = low ? PlacementMode.Top : PlacementMode.Bottom;
            OptionsPopup.VerticalOffset = low ? -8 : 8;
            // Windows puts its taskbar back in front when it is used: go back over it quickly.
            if (low && !_preview) _frontTimer.Start(); else _frontTimer.Stop();
        }

        private void Size_Checked(object sender, RoutedEventArgs e)
        {
            if (_loadingOptions) return;
            _s.Scale = sender == SizeS ? 0.88 : sender == SizeL ? 1.15 : 1.0;
            Commit();
        }

        private void Accent_Checked(object sender, RoutedEventArgs e)
        {
            if (_loadingOptions || sender is not RadioButton rb) return;
            _s.Accent = (string)rb.Tag;
            Commit();
        }

        private void Option_Click(object sender, RoutedEventArgs e)
        {
            if (sender == OptStartup) { SetStartup(OptStartup.IsChecked == true); OptStartup.IsChecked = IsStartupOn(); return; }
            _s.CompactStats = OptStats.IsChecked == true;
            _s.Music = OptMusic.IsChecked == true;
            _s.HideFullscreen = OptFullscreen.IsChecked == true;
            Commit();
        }

        private void Pulse_Checked(object sender, RoutedEventArgs e)
        {
            if (_loadingOptions) return;
            _s.HourPulse = sender == PulseBig ? "big" : sender == PulseGlow ? "glow" : "off";
            Commit();
            if (_s.HourPulse != "off") HourPulse(DateTime.Now, force: true); // short test to preview the chosen style
        }

        private void Sort_Checked(object sender, RoutedEventArgs e)
        {
            if (_loadingOptions) return;
            _s.ProcSort = sender == SortCpu ? "cpu" : sender == SortVram ? "vram" : "ram";
            Commit();
            RefreshProcs();
        }

        private void Island_RightClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            OpenOptions();
        }

        private void OpenOptions()
        {
            LoadOptionsIntoPanel();
            _optionsOpen = true;
            OptionsPopup.IsOpen = true;
        }

        private void Options_Closed(object? sender, EventArgs e)
        {
            _optionsOpen = false;
            if (!Island.IsMouseOver && _s.Mode != "open") _leaveTimer.Start();
        }

        private void HideBtn_Click(object sender, RoutedEventArgs e)
        {
            OptionsPopup.IsOpen = false;
            SetUserHidden(true);
        }

        private void QuitBtn_Click(object sender, RoutedEventArgs e) => Close();

        private void SetUserHidden(bool hidden)
        {
            _userHidden = hidden;
            if (hidden) Hide(); else Show();
            if (_trayToggle != null) _trayToggle.Text = hidden ? "Show Ilot" : "Hide Ilot";
        }

        // ───────────── Spring animation ─────────────

        private double CompactWidth()
        {
            CompactLayer.Measure(new Size(double.PositiveInfinity, CompactH));
            return Math.Max(150, CompactLayer.DesiredSize.Width + 10);
        }

        private void Retarget()
        {
            if (_expanded && _s.Big) { _w.Target = BigW; _h.Target = BigH; }
            else if (_expanded) { _w.Target = _s.Music ? ExpandedWMusic : ExpandedWNoMusic; _h.Target = ExpandedH; }
            else if (_alarm) { _w.Target = AlarmWidth(); _h.Target = PulseH; }
            else if (_pulse) { _w.Target = PulseW; _h.Target = PulseH; }
            else if (_hud) { _w.Target = HudW; _h.Target = CompactH; }
            else { _w.Target = CompactWidth(); _h.Target = CompactH; }

            if (!_animating)
            {
                _animating = true;
                _lastFrame = _clock.Elapsed.TotalSeconds;
                CompositionTarget.Rendering += OnFrame;
            }
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            double dt = now - _lastFrame;
            _lastFrame = now;

            double w = _w.Update(dt), h = _h.Update(dt);
            Island.Width = Math.Max(1, w);
            Island.Height = Math.Max(1, h);
            double r = Math.Min(26, Math.Max(14, h / 2.2));
            Island.CornerRadius = Low ? new CornerRadius(r) : new CornerRadius(0, 0, r, r);

            // Stop the loop at rest: zero CPU when nothing moves.
            if (_w.AtRest && _h.AtRest)
            {
                CompositionTarget.Rendering -= OnFrame;
                _animating = false;
            }
        }

        // ───────────── States: compact / HUD / expanded ─────────────

        private void Island_MouseEnter(object sender, MouseEventArgs e)
        {
            _leaveTimer.Stop();
            if (_alarm) { TryDismissAlarm(); return; }
            if (!_expanded && _s.Mode == "hover" && !OverMiniMic) _hoverTimer.Start();
        }

        /// The mouse rests on the small microphone: the island stays closed, so that a click can reach it.
        private bool OverMiniMic => _micShown && !_expanded && MiniMic.IsMouseOver;

        private void Island_MouseMove(object sender, MouseEventArgs e)
        {
            if (_alarm) { TryDismissAlarm(); return; }
            if (_expanded || _s.Mode != "hover") return;
            if (OverMiniMic) _hoverTimer.Stop();
            else if (!_hoverTimer.IsEnabled) _hoverTimer.Start();
        }

        private void Island_MouseLeave(object sender, MouseEventArgs e)
        {
            _hoverTimer.Stop();
            if (_expanded && _s.Mode != "open") _leaveTimer.Start();
        }

        private void Island_LeftClick(object sender, MouseButtonEventArgs e)
        {
            if (_alarm) { StopAlarm(); return; }
            if (_s.Mode == "click") SetExpanded(!_expanded);
            else if (_expanded && !_s.Big && _page != 2) SetPage((_page + 1) % 3); // fans page: the click is for the slider
        }

        private void Island_Wheel(object sender, MouseWheelEventArgs e)
        {
            if (!_expanded || _s.Big) return;
            SetPage(Math.Clamp(_page + (e.Delta < 0 ? 1 : -1), 0, 2));
            e.Handled = true;
        }

        private void Dot_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement fe) SetPage(int.Parse((string)fe.Tag));
        }

        private void SetPage(int page)
        {
            if (_page == page) return;
            _page = page;
            if (page == 1) { RefreshProcs(); _procKick.Start(); }
            if (page == 2) _ = RefreshFansAsync();
            ShowPage();
        }

        // ───────────── Large size: all 3 pages on one screen ─────────────

        private void SizeBtn_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _s.Big = !_s.Big;
            if (!_preview) _s.Save();
            ApplyLayout();
            Retarget();
        }

        private void ApplyLayout()
        {
            bool big = _s.Big;
            SizeIcon.Text = big ? "\uE73F" : "\uE740";
            SizeBtn.ToolTip = big ? "Collapse" : "Expand";
            BigDividerH.Visibility = BigDividerV.Visibility = big ? Visibility.Visible : Visibility.Collapsed;

            Page1.HorizontalAlignment = big ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            Grid.SetRow(Page2, big ? 2 : 0);
            Grid.SetColumnSpan(Page2, big ? 1 : 2);
            Page2.Margin = new Thickness(0, 0, big ? 18 : 0, 0);
            Grid.SetRow(Page3, big ? 2 : 0);
            Grid.SetColumn(Page3, big ? 1 : 0);
            Grid.SetColumnSpan(Page3, big ? 1 : 2);
            Page3.Margin = new Thickness(big ? 18 : 0, 0, 0, 0);
            Page3Left.Width = new GridLength(big ? 200 : 250);
            FanGrid.Columns = big ? 1 : 2;

            if (big)
            {
                foreach (var pg in new UIElement[] { Page1, Page2, Page3 })
                {
                    pg.Visibility = Visibility.Visible;
                    Fade(pg, 1, 60);
                }
                RefreshProcs();
                _procKick.Start();
                _ = RefreshFansAsync();
            }
            else ShowPage();
            UpdateLayers();
        }

        private void ShowPage()
        {
            var pages = new UIElement[] { Page1, Page2, Page3 };
            var dots = new[] { Dot1, Dot2, Dot3 };
            for (int i = 0; i < pages.Length; i++)
            {
                var pg = pages[i];
                int idx = i;
                if (i == _page)
                {
                    pg.Visibility = Visibility.Visible;
                    Fade(pg, 1, 60);
                }
                else if (pg.Visibility == Visibility.Visible)
                {
                    Fade(pg, 0, 0, () => { if (_page != idx && !_s.Big) pg.Visibility = Visibility.Collapsed; });
                }
                dots[i].SetResourceReference(Shape.FillProperty, i == _page ? "Accent" : "Faint");
            }
        }

        // ───────────── Fans page (via the IlotFans service) ─────────────

        private readonly DispatcherTimer _fanSend = new() { Interval = TimeSpan.FromMilliseconds(220) };
        private bool _fanLoading;
        private FanClient.Snapshot? _fanSnap;

        private void FanSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_fanLoading) return;
            _s.FanManual = true;
            _s.FanPercent = (int)Math.Round(FanSlider.Value);
            ShowFanState();
            _fanSend.Stop();
            _fanSend.Start(); // send once the gesture settles
        }

        private void FanSlider_Release(object sender, MouseButtonEventArgs e) => e.Handled = true;

        private async void SendFanTarget()
        {
            _fanSend.Stop();
            _s.Save();
            await FanClient.SetAsync(_s.FanPercent);
            await RefreshFansAsync();
        }

        private async void FanAuto_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            _fanSend.Stop();
            _s.FanManual = false;
            _s.Save();
            ShowFanState();
            await FanClient.AutoAsync();
            await RefreshFansAsync();
        }

        private async Task RefreshFansAsync()
        {
            var snap = _preview ? FakeFans() : await FanClient.GetAsync();
            _fanSnap = snap;
            bool ok = snap != null;
            FanMissing.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            FanGrid.Visibility = FanTemps.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            FanSlider.IsEnabled = ok;
            if (snap != null)
            {
                string t(float? v) => v is float f ? Math.Round(f) + " °C" : "—";
                FanTemps.Text = "CPU " + t(snap.Cpu) + "   ·   GPU " + t(snap.Gpu);
                FanGrid.Children.Clear();
                int mobo = 0, gpu = 0;
                foreach (var f in snap.Fans)
                {
                    string name = f.Gpu ? "GPU " + (++gpu) : FanLabel(f.Name, ++mobo);
                    var cell = new Grid { Margin = new Thickness(0, 0, 14, 4) };
                    cell.ColumnDefinitions.Add(new ColumnDefinition());
                    cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var n = new TextBlock { Text = name, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
                    n.SetResourceReference(TextBlock.ForegroundProperty, "Dim");
                    var v = new TextBlock { Text = f.Rpm.ToString("N0", Fr) + " rpm", FontSize = 11.5, FontWeight = FontWeights.SemiBold };
                    Grid.SetColumn(v, 1);
                    cell.Children.Add(n);
                    cell.Children.Add(v);
                    FanGrid.Children.Add(cell);
                }
            }
            ShowFanState();
        }

        private static string FanLabel(string n, int i) =>
            n.StartsWith("CPU Optional") ? "CPU 2" : n.StartsWith("CPU") ? "CPU"
            : n.StartsWith("Pump") ? "Pump" : n.StartsWith("System Fan") ? "Case" + n.Substring(10).Replace("#", "")
            : "Fan " + i;

        /// Sample data for --preview mode.
        private static FanClient.Snapshot FakeFans() => new()
        {
            Cpu = 54, Gpu = 41, Target = 60, Applied = 60, Floor = 25,
            Fans = new()
            {
                new() { Name = "Fan #1", Rpm = 1180 }, new() { Name = "Fan #2", Rpm = 940 },
                new() { Name = "Fan #3", Rpm = 960 }, new() { Name = "Fan #4", Rpm = 2650 },
                new() { Name = "GPU Fan 1", Rpm = 0, Gpu = true }, new() { Name = "GPU Fan 2", Rpm = 0, Gpu = true },
            }
        };

        private void ShowFanState()
        {
            _fanLoading = true;
            FanSlider.Value = _s.FanPercent;
            _fanLoading = false;
            FanPctText.Text = _s.FanManual ? _s.FanPercent + " %" : "Auto";
            FanAutoBtn.SetResourceReference(Border.BackgroundProperty, _s.FanManual ? "AutoOff" : "Accent");
            FanAutoText.SetResourceReference(TextBlock.ForegroundProperty, _s.FanManual ? "Dim" : "Ink");
            var snap = _fanSnap;
            if (snap == null) FanStateText.Text = "";
            else if (snap.Hot) FanStateText.Text = "Too hot: 100 % for safety";
            else if (!_s.FanManual) FanStateText.Text = "Controlled by the BIOS";
            else if (_s.FanPercent < snap.Floor) FanStateText.Text = "Applied: " + snap.Floor + " % (safety minimum)";
            else FanStateText.Text = "Motherboard fans";
        }

        private void SetExpanded(bool on)
        {
            if (_expanded == on) return;
            _expanded = on;
            if (on) { RefreshStats(); _ = RefreshMusicVolumeAsync(); }
            UpdateLayers();
        }

        private void UpdateLayers()
        {
            bool alarm = _alarm && !_expanded;
            bool pulse = _pulse && !_expanded && !alarm;
            bool compact = !_expanded && !_hud && !pulse && !alarm;
            Fade(CompactLayer, compact ? 1 : 0, compact ? 120 : 0);
            Fade(HudLayer, !_expanded && !pulse && !alarm && _hud ? 1 : 0, 0);
            Fade(PulseLayer, pulse ? 1 : 0, pulse ? 140 : 0);
            Fade(AlarmLayer, alarm ? 1 : 0, alarm ? 140 : 0);
            bool dots = _expanded && !_s.Big;
            if (dots) PageDots.Visibility = Visibility.Visible;
            Fade(PageDots, dots ? 1 : 0, dots ? 160 : 0, () =>
            {
                if (!(_expanded && !_s.Big)) PageDots.Visibility = Visibility.Collapsed;
            });
            if (_expanded) SizeBtn.Visibility = Visibility.Visible;
            Fade(SizeBtn, _expanded ? 1 : 0, _expanded ? 160 : 0, () =>
            {
                if (!_expanded) SizeBtn.Visibility = Visibility.Collapsed;
            });
            if (_expanded) ExpandedLayer.Visibility = Visibility.Visible;
            Fade(ExpandedLayer, _expanded ? 1 : 0, _expanded ? 110 : 0, () =>
            {
                if (!_expanded) ExpandedLayer.Visibility = Visibility.Collapsed;
            });
            ExpandedLayer.IsHitTestVisible = _expanded;
            Glow.Opacity = _expanded ? 0.35 : 0.18;
            Retarget();
        }

        private static void Fade(UIElement el, double to, int delayMs, Action? done = null)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(to > 0 ? 200 : 90))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            if (done != null) a.Completed += (_, _) => done();
            el.BeginAnimation(OpacityProperty, a);
        }

        // ───────────── Clock, system, fullscreen ─────────────

        private int _seconds;
        private void OnTick()
        {
            var now = DateTime.Now;
            string hm = now.ToString("HH:mm", Fr);
            CompactTime.Text = hm;                       // bar: time only
            BigTime.Text = hm;                           // open: with seconds
            BigSec.Text = now.ToString(":ss", Fr);
            DateText.Text = now.ToString("dddd d MMMM", Fr);

            if (++_seconds % 2 == 0)
            {
                if (_expanded || _s.CompactStats) RefreshStats();
                if (_expanded && (_page == 1 || _s.Big)) RefreshProcs();
                if (_expanded && (_page == 2 || _s.Big)) _ = RefreshFansAsync();
                if (_expanded && (_page == 0 || _s.Big)) _ = RefreshMusicVolumeAsync();
            }
            // The service hands control back to the BIOS if it hears nothing from Ilot: remind it of the setting.
            if (!_preview && _s.FanManual && _seconds % 5 == 0) _ = FanClient.SetAsync(_s.FanPercent);

            // Pulse on the hour.
            if (_lastHour >= 0 && now.Hour != _lastHour) HourPulse(now);
            _lastHour = now.Hour;

            if (_preview) return;
            // Hide the island during a fullscreen game / video (if the option is on).
            if (!_userHidden)
            {
                bool full = _s.HideFullscreen && Native.FullscreenAppRunning();
                if (full && IsVisible) Hide();
                else if (!full && !IsVisible) Show();
            }
            if (IsVisible) Native.KeepOnTop(_hwnd);
        }

        private void RefreshStats()
        {
            int cpu = Native.CpuPercent(), ram = Native.RamPercent();
            var (used, total) = Native.RamGb();

            CpuText.Text = cpu + "%";
            RamText.Text = ram + "%";
            RamLabel.Text = total > 0 ? used.ToString("0.0", Fr) + " / " + total.ToString("0", Fr) + " GB" : "";
            CpuArc.Data = Arc(cpu / 100.0);
            RamArc.Data = Arc(ram / 100.0);

            int vram = 0;
            if (_expanded || _s.CompactStats || _preview)
            {
                var (vUsed, vTotal) = Native.VramGb();
                vram = vTotal > 0 ? (int)Math.Round(100 * vUsed / vTotal) : 0;
                VramText.Text = vTotal > 0 ? vram + "%" : "—";
                VramLabel.Text = vTotal > 0 ? vUsed.ToString("0.0", Fr) + " / " + vTotal.ToString("0", Fr) + " GB" : "";
                VramArc.Data = Arc(vram / 100.0);
            }
            // Soft red when it gets hot.
            var hot = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
            CpuArc.Stroke = cpu >= 85 ? hot : (Brush)Resources["Accent"];
            RamArc.Stroke = ram >= 90 ? hot : (Brush)Resources["Accent"];
            VramArc.Stroke = vram >= 90 ? hot : (Brush)Resources["Accent"];

            string oldCompact = CompactCpu.Text + CompactRam.Text + CompactVram.Text;
            CompactCpu.Text = cpu + "%";
            CompactRam.Text = ram + "%";
            CompactVram.Text = VramText.Text;
            if (!_expanded && !_hud && oldCompact != CompactCpu.Text + CompactRam.Text + CompactVram.Text) Retarget();
        }

        // ───────────── Hourly pulse ─────────────

        private void HourPulse(DateTime t, bool force = false, string? text = null)
        {
            if (_alarm || _s.HourPulse == "off" || !IsVisible || (_expanded && !force)) return;

            // Light wave (both styles)
            var glow = new DoubleAnimation(0.18, 0.95, TimeSpan.FromMilliseconds(420))
            { AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.Stop,
              EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            var blur = new DoubleAnimation(16, 44, TimeSpan.FromMilliseconds(420))
            { AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.Stop };
            Glow.BeginAnimation(DropShadowEffect.OpacityProperty, glow);
            Glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, blur);

            if (_s.HourPulse == "big" && !_expanded)
            {
                PulseText.Text = text ?? t.ToString("HH:00", Fr);
                _pulse = true;
                _pulseTimer.Stop();
                _pulseTimer.Start();
                UpdateLayers();
            }
        }

        // ───────────── Alarm: stays and pulses until the mouse goes over the island ─────────────

        private const double AlarmBeat = 0.84;   // one glow beat, in seconds
        private const double AlarmGrace = 1.2;   // shown at least this long, even with the mouse already there
        private bool _alarm;
        private int _alarmBeat;
        private double _alarmStart;
        private Native.Point _alarmCursor;
        private readonly DispatcherTimer _alarmTimer = new() { Interval = TimeSpan.FromSeconds(AlarmBeat) };
        private readonly DispatcherTimer _alarmGraceTimer = new();

        private double AlarmWidth()
        {
            AlarmPanel.Measure(new Size(double.PositiveInfinity, PulseH));
            return Math.Clamp(AlarmPanel.DesiredSize.Width + 64, PulseW, BigW);
        }

        private void StartAlarm(string text)
        {
            if (!_alarm)
            {
                _alarmTimer.Tick += AlarmTick;
                _alarmGraceTimer.Tick += AlarmGraceTick;
            }
            AlarmText.Text = text;
            _alarm = true;
            _alarmBeat = 0;
            _alarmStart = _clock.Elapsed.TotalSeconds;
            _alarmCursor = Native.Cursor();
            if (_userHidden) SetUserHidden(false);
            _hoverTimer.Stop(); _leaveTimer.Stop(); _pulseTimer.Stop(); _alarmGraceTimer.Stop();
            _pulse = false;
            _expanded = false;
            Island.Cursor = Cursors.Hand;
            UpdateLayers();
            _alarmTimer.Stop();
            _alarmTimer.Start();
            AlarmTick(null, EventArgs.Empty);
        }

        /// Three beats (glow + a small jump of the island), two beats of rest, and again.
        private void AlarmTick(object? sender, EventArgs e)
        {
            int beat = _alarmBeat++ % 5;
            if (!IsVisible || beat >= 3) return;
            if (beat == 0)
            {
                var beatTime = TimeSpan.FromSeconds(AlarmBeat / 2);
                var glow = new DoubleAnimation(0.18, 0.95, beatTime)
                { AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.Stop,
                  EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
                var blur = new DoubleAnimation(16, 48, beatTime)
                { AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.Stop };
                Glow.BeginAnimation(DropShadowEffect.OpacityProperty, glow);
                Glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, blur);
                var dot = new DoubleAnimation(1, 0.2, beatTime)
                { AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.Stop };
                AlarmDot.BeginAnimation(OpacityProperty, dot);
            }
            _w.Kick(1300);
            _h.Kick(240);
            Retarget();
        }

        /// The mouse is on the island. A mouse that was already there and has not moved does not count:
        /// the island grows under it when the alarm starts.
        private void TryDismissAlarm()
        {
            var p = Native.Cursor();
            if (Math.Abs(p.X - _alarmCursor.X) < 4 && Math.Abs(p.Y - _alarmCursor.Y) < 4) return;
            double left = AlarmGrace - (_clock.Elapsed.TotalSeconds - _alarmStart);
            if (left <= 0) { StopAlarm(); return; }
            _alarmGraceTimer.Stop();
            _alarmGraceTimer.Interval = TimeSpan.FromSeconds(left);
            _alarmGraceTimer.Start();
        }

        private void AlarmGraceTick(object? sender, EventArgs e)
        {
            _alarmGraceTimer.Stop();
            if (_alarm && Island.IsMouseOver) StopAlarm();
        }

        private void StopAlarm()
        {
            if (!_alarm) return;
            _alarm = false;
            _alarmTimer.Stop();
            _alarmGraceTimer.Stop();
            _alarmTimer.Tick -= AlarmTick;
            _alarmGraceTimer.Tick -= AlarmGraceTick;
            Glow.BeginAnimation(DropShadowEffect.OpacityProperty, null);
            Glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, null);
            AlarmDot.BeginAnimation(OpacityProperty, null);
            Island.Cursor = null;
            if (_s.Mode == "open") _expanded = true;
            UpdateLayers();
            // Back to the usual behavior: the mouse that stopped the alarm also opens the island.
            if (Island.IsMouseOver && !_expanded && _s.Mode == "hover") _hoverTimer.Start();
        }

        // ───────────── Programs page ─────────────

        private sealed class ProcRowUi
        {
            public Grid Row = null!;
            public Image Icon = null!;
            public Ellipse NoIcon = null!;
            public TextBlock Name = null!, Count = null!, CpuText = null!, RamText = null!, VramText = null!;
            public ColumnDefinition CpuOn = null!, CpuOff = null!, RamOn = null!, RamOff = null!, VramOn = null!, VramOff = null!;
        }

        private static Grid RowGrid()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.7, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            return g;
        }

        private TextBlock Small(string text, int col)
        {
            var t = new TextBlock { Text = text, FontSize = 10, FontWeight = FontWeights.SemiBold };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
            Grid.SetColumn(t, col);
            return t;
        }

        /// A bar + its value; the bar is made of two "star" columns (filled / empty).
        private Grid Meter(int col, out ColumnDefinition on, out ColumnDefinition off, out TextBlock text)
        {
            var cell = new Grid();
            cell.ColumnDefinitions.Add(new ColumnDefinition());
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            var track = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            track.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x1F, 255, 255, 255)), CornerRadius = new CornerRadius(2) });
            var fillHost = new Grid();
            on = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
            off = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
            fillHost.ColumnDefinitions.Add(on);
            fillHost.ColumnDefinitions.Add(off);
            var fill = new Border { CornerRadius = new CornerRadius(2) };
            fill.SetResourceReference(Border.BackgroundProperty, "Accent");
            fillHost.Children.Add(fill);
            track.Children.Add(fillHost);
            cell.Children.Add(track);
            text = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 1);
            cell.Children.Add(text);
            Grid.SetColumn(cell, col);
            return cell;
        }

        private void BuildProcRows()
        {
            var hdr = RowGrid();
            hdr.Children.Add(Small("APPS", 1));
            _hdrCpu = Small("CPU", 2);
            _hdrRam = Small("RAM", 4);
            hdr.Children.Add(_hdrCpu);
            hdr.Children.Add(_hdrRam);
            _hdrVram = Small("VRAM", 6);
            hdr.Children.Add(_hdrVram);
            ProcHeader.Children.Add(hdr);

            for (int i = 0; i < 5; i++)
            {
                var ui = new ProcRowUi { Row = RowGrid() };
                ui.Row.Height = 17;
                ui.Row.Margin = new Thickness(0, 0, 0, 1.5);
                ui.Icon = new Image { Width = 15, Height = 15, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(ui.Icon, BitmapScalingMode.HighQuality);
                ui.NoIcon = new Ellipse { Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 0, 0, 0) };
                ui.NoIcon.SetResourceReference(Shape.FillProperty, "Accent");
                var name = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
                ui.Name = new TextBlock();
                ui.Count = new TextBlock();
                var nameRun = new Run();
                var countRun = new Run { FontSize = 10.5 };
                countRun.SetResourceReference(TextElement.ForegroundProperty, "Faint");
                name.Inlines.Add(nameRun);
                name.Inlines.Add(countRun);
                ui.Name = name;
                ui.Name.Tag = (nameRun, countRun);
                Grid.SetColumn(name, 1);
                ui.Row.Children.Add(ui.Icon);
                ui.Row.Children.Add(ui.NoIcon);
                ui.Row.Children.Add(name);
                ui.Row.Children.Add(Meter(2, out ui.CpuOn, out ui.CpuOff, out ui.CpuText));
                ui.Row.Children.Add(Meter(4, out ui.RamOn, out ui.RamOff, out ui.RamText));
                ui.Row.Children.Add(Meter(6, out ui.VramOn, out ui.VramOff, out ui.VramText));
                ProcRows.Children.Add(ui.Row);
                _rows.Add(ui);
            }
        }

        private void RefreshProcs()
        {
            string sort = _s.ProcSort is "cpu" or "vram" ? _s.ProcSort : "ram";
            if (_hdrCpu != null) _hdrCpu.Text = sort == "cpu" ? "CPU ▾" : "CPU";
            if (_hdrRam != null) _hdrRam.Text = sort == "ram" ? "RAM ▾" : "RAM";
            if (_hdrVram != null) _hdrVram.Text = sort == "vram" ? "VRAM ▾" : "VRAM";

            List<ProcRow> list;
            try { list = _preview ? FakeProcs(sort) : _procs.Sample(sort, _rows.Count); } catch { return; }
            double maxVram = Math.Max(0.1, list.Count > 0 ? list.Max(r => r.VramGb) : 0);
            double maxCpu = Math.Max(5, list.Count > 0 ? list.Max(r => r.Cpu) : 0);
            double maxRam = Math.Max(0.1, list.Count > 0 ? list.Max(r => r.RamGb) : 0);

            for (int i = 0; i < _rows.Count; i++)
            {
                var ui = _rows[i];
                if (i >= list.Count) { ui.Row.Visibility = Visibility.Hidden; continue; }
                var r = list[i];
                ui.Row.Visibility = Visibility.Visible;
                var (nameRun, countRun) = ((Run, Run))ui.Name.Tag;
                nameRun.Text = r.Name;
                countRun.Text = r.Count > 1 ? "  ×" + r.Count : "";
                ui.Icon.Source = r.Icon;
                ui.NoIcon.Visibility = r.Icon == null ? Visibility.Visible : Visibility.Collapsed;
                ui.CpuText.Text = (r.Cpu < 10 ? r.Cpu.ToString("0.0", Fr) : r.Cpu.ToString("0", Fr)) + " %";
                ui.RamText.Text = Size(r.RamGb);
                ui.VramText.Text = r.VramGb * 1024 >= 1 ? Size(r.VramGb) : "—";
                double fv = Math.Clamp(r.VramGb / maxVram, 0, 1);
                ui.VramOn.Width = new GridLength(fv, GridUnitType.Star);
                ui.VramOff.Width = new GridLength(1 - fv, GridUnitType.Star);
                double fc = Math.Clamp(r.Cpu / maxCpu, 0, 1), fr = Math.Clamp(r.RamGb / maxRam, 0, 1);
                ui.CpuOn.Width = new GridLength(fc, GridUnitType.Star);
                ui.CpuOff.Width = new GridLength(1 - fc, GridUnitType.Star);
                ui.RamOn.Width = new GridLength(fr, GridUnitType.Star);
                ui.RamOff.Width = new GridLength(1 - fr, GridUnitType.Star);
            }
        }

        /// Sample rows for --preview, so screenshots show no real process list.
        private static List<ProcRow> FakeProcs(string sort)
        {
            var l = new List<ProcRow>
            {
                new("Browser", 24, 3.1, 3.4, 0.42, null), new("Code editor", 9, 1.2, 2.1, 0.18, null),
                new("Game", 1, 12.5, 2.6, 3.9, null), new("Chat app", 6, 0.4, 0.9, 0.21, null),
                new("Music player", 3, 0.2, 0.4, 0.05, null),
            };
            return sort switch
            {
                "cpu" => l.OrderByDescending(r => r.Cpu).ToList(),
                "vram" => l.OrderByDescending(r => r.VramGb).ToList(),
                _ => l.OrderByDescending(r => r.RamGb).ToList(),
            };
        }

        private static string Size(double gb) =>
            gb >= 1 ? gb.ToString("0.0", Fr) + " GB" : (gb * 1024).ToString("0", Fr) + " MB";

        /// Arc starting at the top, clockwise, for a round gauge.
        private static Geometry Arc(double pct)
        {
            pct = Math.Clamp(pct, 0.001, 0.9999);
            double r = (RingSize - RingThick) / 2, c = RingSize / 2;
            double a = pct * 2 * Math.PI;
            var start = new Point(c, c - r);
            var end = new Point(c + r * Math.Sin(a), c - r * Math.Cos(a));
            var fig = new PathFigure { StartPoint = start, IsClosed = false };
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true));
            var g = new PathGeometry(new[] { fig });
            g.Freeze();
            return g;
        }

        // ───────────── Music (Windows media API) ─────────────

        private async Task InitMediaAsync()
        {
            try
            {
                _media = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _media.CurrentSessionChanged += (_, _) => Dispatcher.InvokeAsync(BindSession);
                BindSession();
            }
            catch { /* no media API: the island still works */ }
        }

        private void BindSession()
        {
            if (_session != null)
            {
                _session.MediaPropertiesChanged -= OnMediaChanged;
                _session.PlaybackInfoChanged -= OnPlaybackChanged;
            }
            _session = _media?.GetCurrentSession();
            if (_session != null)
            {
                _session.MediaPropertiesChanged += OnMediaChanged;
                _session.PlaybackInfoChanged += OnPlaybackChanged;
            }
            _ = RefreshMediaAsync();
        }

        private void OnMediaChanged(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) =>
            Dispatcher.InvokeAsync(() => _ = RefreshMediaAsync());

        private void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) =>
            Dispatcher.InvokeAsync(() => _ = RefreshMediaAsync());

        private async Task RefreshMediaAsync()
        {
            var s = _session;
            if (s == null) { ShowMedia(null, null, false, null); return; }
            try
            {
                var props = await s.TryGetMediaPropertiesAsync();
                bool playing = s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                ImageSource? cover = null;
                if (props?.Thumbnail != null)
                {
                    using var ras = await props.Thumbnail.OpenReadAsync();
                    using var src = ras.AsStreamForRead();
                    var ms = new MemoryStream();
                    await src.CopyToAsync(ms);
                    ms.Position = 0;
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 120;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    cover = bmp;
                }
                if (s != _session) return; // the session changed in the meantime
                ShowMedia(props?.Title, props?.Artist, playing, cover);
            }
            catch { }
        }

        private void ShowMedia(string? title, string? artist, bool playing, ImageSource? cover)
        {
            bool hasTrack = !string.IsNullOrWhiteSpace(title);
            TitleText.Text = hasTrack ? title : "Nothing playing";
            ArtistText.Text = hasTrack ? (string.IsNullOrWhiteSpace(artist) ? " " : artist) : "—";
            CoverBrush.ImageSource = cover;
            MiniCoverBrush.ImageSource = cover;
            CoverPlaceholder.Visibility = cover == null ? Visibility.Visible : Visibility.Collapsed;
            PlayBtn.Content = playing ? "\uE769" : "\uE768";

            bool wasPlaying = _playing;
            _playing = playing && hasTrack;
            _hasCover = cover != null;
            UpdateMusicCompact();
            if (_playing != wasPlaying) Retarget();
        }

        /// Small cover art in the bar, only if music is enabled.
        private void UpdateMusicCompact()
        {
            bool show = _s.Music && _playing && !_micShown; // the microphone takes this place
            MiniCover.Visibility = show && _hasCover ? Visibility.Visible : Visibility.Collapsed;
            Pulse.Visibility = MiniCover.Visibility == Visibility.Visible || _micShown ? Visibility.Collapsed : Visibility.Visible;
        }

        // ───────────── Discord microphone ─────────────

        private void InitMic()
        {
            if (_s.DiscordAppId.Length == 0) return;
            _mic = new DiscordMic(_s.DiscordAppId);
            _mic.Changed += () => Dispatcher.InvokeAsync(() => ShowMic(_mic.Linked, _mic.NeedsLink, _mic.Muted));
            _mic.Start();
        }

        /// linked: Discord answers and muted is real; needsLink: Discord waits for the user's one-time authorization.
        private void ShowMic(bool linked, bool needsLink, bool muted)
        {
            bool shown = linked || needsLink;
            string glyph = linked && muted ? "\uEC54" : "\uE720";
            Brush brush = needsLink ? (Brush)FindResource("Faint") : muted ? MicMutedBrush : Brushes.White;
            MiniMic.Text = glyph; MiniMic.Foreground = brush;
            MicBtn.Content = glyph; MicBtn.Foreground = brush;
            MicBtn.ToolTip = needsLink ? "Link Discord (one click on Authorize)" : muted ? "Discord: muted. Click to unmute" : "Discord: mic on. Click to mute";
            MiniMic.Visibility = MicBtn.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (shown == _micShown) return;
            _micShown = shown;
            UpdateMusicCompact();
            Retarget();
        }

        private async void Mic_Click(object sender, RoutedEventArgs e)
        {
            if (_mic == null) return;
            if (_mic.NeedsLink) _mic.Link(); else await _mic.ToggleAsync();
        }

        private void MiniMic_Click(object sender, MouseButtonEventArgs e)
        {
            if (_expanded || _alarm) return; // hidden under the open island: the click is not for it
            e.Handled = true;
            Mic_Click(sender, e);
        }


        private async void Prev_Click(object sender, RoutedEventArgs e) { if (_session != null) await _session.TrySkipPreviousAsync(); }
        private async void Play_Click(object sender, RoutedEventArgs e) { if (_session != null) await _session.TryTogglePlayPauseAsync(); }
        private async void Next_Click(object sender, RoutedEventArgs e) { if (_session != null) await _session.TrySkipNextAsync(); }

        // ───────────── Volume (Core Audio) ─────────────

        private void InitVolume()
        {
            try
            {
                _audioEnum = new MMDeviceEnumerator();
                _speaker = _audioEnum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _speaker.AudioEndpointVolume.OnVolumeNotification += d =>
                    Dispatcher.InvokeAsync(() => ShowHud(d.MasterVolume, d.Muted));
            }
            catch { }
        }

        private void ShowHud(float volume, bool muted)
        {
            int pct = (int)Math.Round(volume * 100);
            HudText.Text = muted ? "—" : pct.ToString();
            HudIcon.Text = muted || pct == 0 ? "\uE74F" : pct < 34 ? "\uE993" : pct < 67 ? "\uE994" : "\uE995";
            var target = muted ? 0 : (HudW - 28 - 14 - 40 - 20) * volume;
            HudFill.BeginAnimation(WidthProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(120)));
            if (_expanded) return;
            _hud = true;
            _hudTimer.Stop();
            _hudTimer.Start();
            UpdateLayers();
        }

        // ───────────── YouTube Music volume: the page's own slider, through Kitsu Music ─────────────

        private bool _volLoading, _volSending;
        private int? _volPending;
        private double _volTouched = -10;

        private async Task RefreshMusicVolumeAsync()
        {
            if (_preview || !_s.Music) return;
            int? v = await MusicVolume.GetAsync();
            // Not while the hand is on it: the page's value would pull the thumb back.
            if (_volSending || _clock.Elapsed.TotalSeconds - _volTouched < 1.5) return;
            ShowMusicVolume(v);
        }

        /// null: no page to drive, the row hides.
        private void ShowMusicVolume(int? volume)
        {
            MusicVolRow.Visibility = volume == null ? Visibility.Collapsed : Visibility.Visible;
            if (volume is not int v) return;
            _volLoading = true;
            MusicVolSlider.Value = v;
            _volLoading = false;
            ShowMusicVolumeText(v);
        }

        private void ShowMusicVolumeText(int v)
        {
            MusicVolText.Text = v.ToString();
            MusicVolIcon.Text = v == 0 ? "\uE74F" : v < 34 ? "\uE993" : v < 67 ? "\uE994" : "\uE995";
        }

        private void MusicVol_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_volLoading) return;
            int v = (int)Math.Round(MusicVolSlider.Value);
            ShowMusicVolumeText(v);
            _volTouched = _clock.Elapsed.TotalSeconds;
            _volPending = v;
            if (!_volSending) SendMusicVolume();
        }

        /// Follows the gesture: one request at a time, always the latest value.
        private async void SendMusicVolume()
        {
            _volSending = true;
            try
            {
                while (_volPending is int v)
                {
                    _volPending = null;
                    await MusicVolume.SetAsync(v);
                }
            }
            finally { _volSending = false; }
        }

        private void MusicVol_Release(object sender, MouseButtonEventArgs e) => e.Handled = true; // not a click on the island

        private void MusicVol_Wheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true; // not a page change
            MusicVolSlider.Value = Math.Clamp(Math.Round(MusicVolSlider.Value) + (e.Delta > 0 ? 5 : -5), 0, 100);
        }

        // ───────────── Notification area icon ─────────────

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        private void CreateTray()
        {
            var menu = new Forms.ContextMenuStrip();
            _trayToggle = new Forms.ToolStripMenuItem("Hide Ilot");
            _trayToggle.Click += (_, _) => SetUserHidden(!_userHidden);
            menu.Items.Add(_trayToggle);
            menu.Items.Add("Options…", null, (_, _) => { if (_userHidden) SetUserHidden(false); OpenOptions(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Quit", null, (_, _) => Close());

            _tray = new Forms.NotifyIcon { Icon = MakeTrayIcon(), Text = "Ilot (right-click the island for options)", ContextMenuStrip = menu, Visible = true };
        }

        private static Drawing.Icon MakeTrayIcon()
        {
            using var bmp = new Drawing.Bitmap(32, 32);
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Drawing.Color.Transparent);
                using var black = new Drawing.SolidBrush(Drawing.Color.FromArgb(10, 10, 10));
                using var cyan = new Drawing.SolidBrush(Drawing.Color.FromArgb(79, 209, 255));
                g.FillRectangle(black, 2, 8, 28, 16);
                g.FillEllipse(cyan, 6, 12, 8, 8);
            }
            return Drawing.Icon.FromHandle(bmp.GetHicon());
        }

        private static bool IsStartupOn()
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue("Ilot") is string;
        }

        private static void SetStartup(bool on)
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) k.SetValue("Ilot", "\"" + Environment.ProcessPath + "\"");
            else k.DeleteValue("Ilot", false);
        }

        // ───────────── Preview mode: renders the states to PNG ─────────────

        public async Task RenderPreviewAsync(string dir, bool liveMedia = false, bool volume = false, string? mic = null)
        {
            if (mic != null) ShowMic(mic != "link", mic == "link", mic == "muted"); // sample Discord microphone: "on", "muted" or "link"
            if (volume) ShowMusicVolume(await MusicVolume.GetAsync() ?? 60); // the YouTube Music volume row: real value, or a sample
            Directory.CreateDirectory(dir);
            await Task.Delay(400);
            RefreshStats(); await Task.Delay(1000); RefreshStats();
            // Sample track by default; --live-media shows what is really playing.
            if (liveMedia) await InitMediaAsync();
            else ShowMedia("Night Drive", "Synthwave Radio", true, null);
            await Task.Delay(1200);
            Save(base.Content as FrameworkElement, Path.Combine(dir, "1-compact.png"));

            ShowHud(0.62f, false);
            await Task.Delay(900);
            Save(base.Content as FrameworkElement, Path.Combine(dir, "2-volume.png"));

            _hudTimer.Stop(); _hud = false;
            _expanded = true; RefreshStats(); UpdateLayers();
            await Task.Delay(1400);
            Save(base.Content as FrameworkElement, Path.Combine(dir, "3-medium.png"));

            SetPage(1);
            await Task.Delay(1600);
            Save(base.Content as FrameworkElement, Path.Combine(dir, "4-apps.png"));
            _s.FanManual = true; _s.FanPercent = 60;
            SetPage(2);
            await Task.Delay(1400);
            Save(base.Content as FrameworkElement, Path.Combine(dir, "5-fans.png"));
            SetPage(0);

            _s.Big = true; ApplyLayout(); Retarget();
            await Task.Delay(1800);
            Save(base.Content as FrameworkElement, Path.Combine(dir, "6-large.png"));
            _s.Big = false; ApplyLayout(); Retarget();
            await Task.Delay(800);

            _s.Music = false; ApplySettings();
            await Task.Delay(1400);
            Save(base.Content as FrameworkElement, Path.Combine(dir, "7-no-music.png"));

            _s.Music = true; _expanded = false; ApplySettings();
            await Task.Delay(900);
            HourPulse(new DateTime(2026, 12, 21, 20, 0, 0));
            await Task.Delay(700);
            Save(base.Content as FrameworkElement, Path.Combine(dir, "8-pulse.png"));
            await Task.Delay(2600);
            StartAlarm("Break the Boss is ready");
            await Task.Delay(900);
            Save(base.Content as FrameworkElement, Path.Combine(dir, "10-alarm.png"));
            StopAlarm();
            await Task.Delay(700);
            OpenOptions();
            await Task.Delay(800);
            Save(OptionsPanel, Path.Combine(dir, "9-options.png"), 14);
            Close();
        }

        private void Save(FrameworkElement? el, string path, double pad = 0)
        {
            if (el == null) return;
            // What to capture, in the element's own coordinates: the island and its glow, or the whole element plus padding.
            var area = new Rect(-pad, -pad, el.ActualWidth + pad * 2, el.ActualHeight + pad * 2);
            if (el.IsAncestorOf(Island))
            {
                var isl = Island.TransformToAncestor(el).TransformBounds(new Rect(0, 0, Island.ActualWidth, Island.ActualHeight));
                area = Low ? new Rect(isl.X - 36, isl.Y - 28, isl.Width + 72, el.ActualHeight - isl.Y + 28)
                           : new Rect(isl.X - 36, 0, isl.Width + 72, isl.Bottom + 28);
            }
            area.Offset(VisualTreeHelper.GetOffset(el)); // VisualBrush counts from the parent
            int w = (int)Math.Ceiling(area.Width), h = (int)Math.Ceiling(area.Height);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(66, 46, 108), Color.FromRgb(18, 14, 32), 90), null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(el) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area, Stretch = Stretch.None }, null, new Rect(0, 0, area.Width, area.Height));
            }
            var rtb = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
        }

        private void Cleanup()
        {
            _tick.Stop();
            _frontTimer.Stop();
            if (_animating) CompositionTarget.Rendering -= OnFrame;
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            _mic?.Dispose();
            _speaker?.Dispose();
            _audioEnum?.Dispose();
        }
    }
}
