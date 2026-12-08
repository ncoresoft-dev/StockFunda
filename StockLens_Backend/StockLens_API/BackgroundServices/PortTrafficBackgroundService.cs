using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StockLens_BusinessLayer.Interfaces;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_API.BackgroundServices
{
    /// <summary>
    /// Periodically polls live AIS vessel traffic for configured port sites (e.g. Adani Mundra Port)
    /// so day-wise arrival/departure summaries accumulate automatically.
    /// </summary>
    public class PortTrafficBackgroundService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<PortTrafficBackgroundService> _logger;
        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(15);

        public PortTrafficBackgroundService(
            IServiceScopeFactory scopeFactory,
            ILogger<PortTrafficBackgroundService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Short startup delay so app boot & seeders finish first
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var satelliteService = scope.ServiceProvider.GetRequiredService<ISatelliteDataService>();
                    var sites = await satelliteService.GetConfiguredSitesAsync(stoppingToken);

                    var portSites = sites
                        .Where(s => !string.IsNullOrWhiteSpace(s.PortCode) ||
                                    (s.Sector ?? string.Empty).Contains("Port", StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    foreach (var site in portSites)
                    {
                        if (stoppingToken.IsCancellationRequested) break;

                        var traffic = await satelliteService.GetPortMaritimeTrafficAsync(site.Id, refresh: true, stoppingToken);
                        if (traffic.IsConfigured && string.IsNullOrWhiteSpace(traffic.ErrorMessage))
                        {
                            _logger.LogInformation(
                                "PortTrafficBackgroundService: Captured snapshot for {SiteId} (Inbound={Inbound}, Berthed={Berthed}, Anchored={Anchored}, Passing={Passing}).",
                                site.Id, traffic.TotalInbound, traffic.TotalBerthed, traffic.TotalAnchored, traffic.TotalPassing);
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "PortTrafficBackgroundService: Error polling port traffic.");
                }

                await Task.Delay(PollInterval, stoppingToken);
            }
        }
    }
}
