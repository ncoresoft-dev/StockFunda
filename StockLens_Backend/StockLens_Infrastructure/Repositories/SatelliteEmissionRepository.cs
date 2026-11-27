using Microsoft.EntityFrameworkCore;
using StockLens_DataLayer.Entities;
using StockLens_DataLayer.Interfaces;
using StockLens_Infrastructure.DataContext;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.Repositories
{
    public class SatelliteEmissionRepository : ISatelliteEmissionRepository
    {
        private readonly StockLensDataContext _context;

        public SatelliteEmissionRepository(StockLensDataContext context)
        {
            _context = context;
        }

        public async Task<IReadOnlyList<SatelliteMonthlyEmission>> GetBySiteAsync(
            string siteId,
            DateTime fromDateUtc,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(siteId))
            {
                return Array.Empty<SatelliteMonthlyEmission>();
            }

            var normalizedSiteId = siteId.Trim().ToLowerInvariant();

            return await _context.SatelliteMonthlyEmissions
                .AsNoTracking()
                .Where(e => e.SiteId == normalizedSiteId && e.FromDateUtc >= fromDateUtc)
                .OrderBy(e => e.FromDateUtc)
                .ToListAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<SatelliteMonthlyEmission>> GetBySiteRangeAsync(
            string siteId,
            DateTime fromDateUtc,
            DateTime toDateExclusiveUtc,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(siteId))
            {
                return Array.Empty<SatelliteMonthlyEmission>();
            }

            var normalizedSiteId = siteId.Trim().ToLowerInvariant();

            return await _context.SatelliteMonthlyEmissions
                .AsNoTracking()
                .Where(e => e.SiteId == normalizedSiteId && e.FromDateUtc >= fromDateUtc && e.FromDateUtc < toDateExclusiveUtc)
                .OrderBy(e => e.FromDateUtc)
                .ToListAsync(cancellationToken);
        }

        public async Task UpsertMonthlyEmissionsAsync(
            IEnumerable<SatelliteMonthlyEmission> records,
            CancellationToken cancellationToken = default)
        {
            if (records == null) return;

            var incoming = records
                .Where(r => !string.IsNullOrWhiteSpace(r.SiteId) && !string.IsNullOrWhiteSpace(r.Month))
                .GroupBy(r => $"{r.SiteId.Trim().ToLowerInvariant()}|{r.Month.Trim()}", StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            if (incoming.Count == 0) return;

            var siteIds = incoming.Select(r => r.SiteId.Trim().ToLowerInvariant()).Distinct().ToList();
            var months = incoming.Select(r => r.Month.Trim()).Distinct().ToList();

            var existingList = await _context.SatelliteMonthlyEmissions
                .Where(e => siteIds.Contains(e.SiteId) && months.Contains(e.Month))
                .ToListAsync(cancellationToken);

            var existingByKey = existingList.ToDictionary(
                e => $"{e.SiteId}|{e.Month}",
                StringComparer.OrdinalIgnoreCase);

            foreach (var item in incoming)
            {
                var normalizedSiteId = item.SiteId.Trim().ToLowerInvariant();
                var normalizedMonth = item.Month.Trim();
                var key = $"{normalizedSiteId}|{normalizedMonth}";

                if (existingByKey.TryGetValue(key, out var existing))
                {
                    existing.CompanySymbol = item.CompanySymbol;
                    existing.MonthLabel = item.MonthLabel;
                    existing.FromDateUtc = item.FromDateUtc;
                    existing.ToDateUtc = item.ToDateUtc;
                    existing.MeanNo2 = item.MeanNo2;
                    existing.MeanNo2Micromol = item.MeanNo2Micromol;
                    existing.No2SampleCount = item.No2SampleCount;
                    existing.HasValidNo2 = item.HasValidNo2;
                    existing.No2Status = item.No2Status;
                    existing.MeanSo2 = item.MeanSo2;
                    existing.MeanSo2Micromol = item.MeanSo2Micromol;
                    existing.So2SampleCount = item.So2SampleCount;
                    existing.HasValidSo2 = item.HasValidSo2;
                    existing.So2Status = item.So2Status;
                    existing.MeanRadarVvDb = item.MeanRadarVvDb;
                    existing.RadarSampleCount = item.RadarSampleCount;
                    existing.HasValidRadar = item.HasValidRadar;
                    existing.BuiltUpPercent = item.BuiltUpPercent;
                    existing.HeatIntensity = item.HeatIntensity;
                    existing.Sentinel2SampleCount = item.Sentinel2SampleCount;
                    existing.HasValidSentinel2 = item.HasValidSentinel2;
                    existing.IsMonthClosed = item.IsMonthClosed;
                    existing.FetchedAtUtc = item.FetchedAtUtc;
                }
                else
                {
                    item.SiteId = normalizedSiteId;
                    item.Month = normalizedMonth;
                    _context.SatelliteMonthlyEmissions.Add(item);
                }
            }

            await _context.SaveChangesAsync(cancellationToken);
        }
    }
}
