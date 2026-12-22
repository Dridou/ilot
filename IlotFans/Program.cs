// IlotFans : petit service Windows (compte SYSTEM) qui lit et règle les ventilateurs pour Ilot.
//
// Sécurité, par conception :
// - Il ne sait faire que 3 choses : GET (lire), SET n (régler à n %), AUTO (rendre la main au BIOS).
// - Canal local (pipe nommé) ouvert au seul compte Windows qui l'a installé ; le réseau est refusé.
// - Plancher et seuils de température codés ici, jamais modifiables depuis Ilot.
// - Sans nouvelles d'Ilot pendant 20 s, ou à l'arrêt du service : retour au réglage du BIOS.
// - Au-dessus de 85 °C (CPU ou GPU) : 100 % jusqu'à redescendre sous 78 °C.

using IlotFans;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

Host.CreateDefaultBuilder(args)
    .UseWindowsService(o => o.ServiceName = "IlotFans")
    .ConfigureServices(s => s.AddHostedService<FanService>())
    .Build()
    .Run();
