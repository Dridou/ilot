using System;
using System.IO;
using System.Text.Json;

namespace Ilot
{
    /// Réglages d'Ilot, enregistrés dans %APPDATA%\Ilot\reglages.json.
    public sealed class Settings
    {
        /// "survol" : s'ouvre au passage de la souris ; "clic" : s'ouvre au clic ; "ouvert" : toujours ouvert.
        public string Mode { get; set; } = "survol";
        public bool Music { get; set; } = true;
        public bool CompactStats { get; set; } = true;
        /// Ouvert en grand (tout sur un écran) plutôt qu'en moyen (pages).
        public bool Big { get; set; } = false;
        /// Pulse à chaque heure pile : "grand" (s'agrandit et montre l'heure), "lueur" (lumière seule) ou "aucun".
        public string HourPulse { get; set; } = "grand";
        /// Tri de la page Programmes : "ram" ou "cpu".
        public string ProcSort { get; set; } = "ram";
        /// Ventilateurs : false = BIOS (auto) ; true = FanPercent appliqué par le service IlotFans.
        public bool FanManual { get; set; } = false;
        public int FanPercent { get; set; } = 50;
        public bool HideFullscreen { get; set; } = true;
        public string Accent { get; set; } = "#4FD1FF";
        public double Scale { get; set; } = 1.0;

        private static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ilot", "reglages.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
            catch { }
            return new Settings();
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
