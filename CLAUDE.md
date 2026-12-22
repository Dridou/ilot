# Ilot

Encoche façon « Dynamic Island » pour Windows, en haut de l'écran. WPF, .NET 9, C#.
Projet perso d'Adrien : réponses en français, visuel d'abord, peu de mots.

## Construire et lancer
- `dotnet build -c Release` (le `nuget.config` local est nécessaire : le PC n'a pas de source NuGet globale).
- Programme : `bin\Release\net9.0-windows10.0.19041.0\Ilot.exe`. Une seule copie à la fois (mutex) : fermer Ilot avant de recompiler.
- `Ilot.exe --apercu <dossier>` enregistre des PNG de chaque état (compact, volume, étendu, options) sans toucher la souris. S'en servir pour vérifier un changement visuel.

## Fichiers
- `MainWindow.xaml(.cs)` : l'îlot (compact / HUD volume / pulse horaire / moyen sur 3 pages : jauges, programmes, ventilateurs ; grand = les 3 sur un écran, bouton en haut à droite) et le panneau d'options (clic droit).
- `Processes.cs` : relevé CPU/RAM par programme (regroupé par nom), seulement quand la page Programmes est visible.
- `Settings.cs` : réglages, enregistrés dans `%APPDATA%\Ilot\reglages.json`.
- `Native.cs` : appels Windows (fenêtre passive, plein écran, CPU, RAM, VRAM via le compteur PDH « GPU Adapter Memory »).
- `FanClient.cs` : parle au service `IlotFans` par le pipe local `IlotFans` (GET / SET n / AUTO, rien d'autre).
- `IlotFans/` : service Windows (SYSTEM) qui lit et règle les ventilateurs via LibreHardwareMonitorLib 0.9.6 + pilote PawnIO. Plancher 25 %, 100 % au-dessus de 85 °C, retour BIOS après 20 s sans Ilot. Seuls les ventilateurs carte mère suivent le slider ; GPU en auto. Installé dans `C:\Program Files\Ilot\IlotFans` (modifiable par admin seulement). Mise à jour : `dotnet publish IlotFans -c Release -o IlotFans\publish` puis `IlotFans\installer.ps1` en admin.
- `Spring.cs` : animation à ressort de la taille de l'îlot.

## Priorités de design
- Heure, date, CPU, RAM, VRAM d'abord. La musique reste petite (environ moitié de la place des stats), sans animation.
- Secondes seulement quand l'îlot est ouvert. Pas de numéro de semaine ni de jour de l'année.
- Accent par défaut cyan `#4FD1FF`, fond noir. Ne jamais voler le focus de la fenêtre active.
