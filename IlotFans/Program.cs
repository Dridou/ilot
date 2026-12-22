// IlotFans: small Windows service (SYSTEM account) that reads and sets the fans for Ilot.
//
// Security, by design:
// - It can only do 3 things: GET (read), SET n (set to n %), AUTO (hand control back to the BIOS).
// - Local channel (named pipe) open only to the Windows account that installed it; the network is refused.
// - Floor and temperature thresholds are hardcoded here, never changeable from Ilot.
// - No word from Ilot for 20 s, or when the service stops: back to the BIOS setting.
// - Above 85 °C (CPU or GPU): 100 % until it drops below 78 °C.

using IlotFans;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

Host.CreateDefaultBuilder(args)
    .UseWindowsService(o => o.ServiceName = "IlotFans")
    .ConfigureServices(s => s.AddHostedService<FanService>())
    .Build()
    .Run();
