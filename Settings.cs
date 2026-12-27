using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Ilot
{
    /// Ilot settings, saved in %APPDATA%\Ilot\settings.json.
    public sealed class Settings
    {
        /// "hover": opens when the mouse passes over; "click": opens on click; "open": always open.
        public string Mode { get; set; } = "hover";
        /// Where the island sits: "top" (top of the screen) or "taskbar" (a pill over the middle of the Windows taskbar, opening upward).
        public string Dock { get; set; } = "top";
        public bool Music { get; set; } = true;
        public bool CompactStats { get; set; } = true;
        /// Open as "large" (everything on one screen) instead of "medium" (pages).
        public bool Big { get; set; } = false;
        /// Pulse on the hour: "big" (grows and shows the time), "glow" (light only) or "off".
        public string HourPulse { get; set; } = "big";
        /// Apps page sort: "ram", "cpu" or "vram".
        public string ProcSort { get; set; } = "ram";
        /// Fans: false = BIOS (auto); true = FanPercent applied by the IlotFans service.
        public bool FanManual { get; set; } = false;
        public int FanPercent { get; set; } = 50;
        public bool HideFullscreen { get; set; } = true;
        /// Application ID of the user's own Discord application: shows their Discord microphone in the island. Empty = off.
        public string DiscordAppId { get; set; } = "";
        public string Accent { get; set; } = "#4FD1FF";
        public double Scale { get; set; } = 1.0;

        private static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ilot");
        private static string FilePath => Path.Combine(Dir, "settings.json");
        private static string OldFilePath => Path.Combine(Dir, "reglages.json"); // name used by early versions

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                string path = File.Exists(FilePath) ? FilePath : OldFilePath;
                if (File.Exists(path)) return Parse(File.ReadAllText(path));
            }
            catch { }
            s.Normalize();
            return s;
        }

        /// Settings from the text of a settings file; anything unreadable or out of range falls back to a safe value.
        internal static Settings Parse(string json)
        {
            var s = new Settings();
            try { s = JsonSerializer.Deserialize<Settings>(json) ?? s; }
            catch { }
            s.Normalize();
            return s;
        }

        /// Maps values from early (French) versions and clamps anything out of range.
        private void Normalize()
        {
            Accent ??= ""; ProcSort ??= "";
            Mode = Mode switch { "survol" => "hover", "clic" => "click", "ouvert" => "open", "click" or "open" => Mode, _ => "hover" };
            HourPulse = HourPulse switch { "grand" => "big", "lueur" => "glow", "aucun" => "off", "glow" or "off" => HourPulse, _ => "big" };
            if (Dock != "taskbar") Dock = "top";
            DiscordAppId = new string((DiscordAppId ?? "").Where(char.IsAsciiDigit).ToArray());
            if (ProcSort is not ("cpu" or "vram")) ProcSort = "ram";
            FanPercent = Math.Clamp(FanPercent, 0, 100);
            Scale = Math.Clamp(Scale, 0.8, 1.4);
            if (Accent is not { Length: 7 } || Accent[0] != '#' || !int.TryParse(Accent.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out _))
                Accent = "#4FD1FF";
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}
