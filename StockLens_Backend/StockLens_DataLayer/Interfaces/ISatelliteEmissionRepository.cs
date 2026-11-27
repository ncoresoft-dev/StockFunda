using StockLens_DataLayer.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_DataLayer.Interfaces
{
    public interface ISatelliteEmissionRepository
    {
        Task<IReadOnlyList<SatelliteMonthlyEmission>> GetBySiteAsync(
            string siteId,
            DateTime fromDateUtc,
            CancellationToken cancellationToken = default);

        async Task<IReadOnlyList<SatelliteMonthlyEmission>> GetBySiteRangeAsync(
            string siteId,
            DateTime fromDateUtc,
            DateTime toDateExclusiveUtc,
            CancellationToken cancellationToken = default)
        {
            var rows = await GetBySiteAsync(siteId, fromDateUtc, cancellationToken);
            return rows.Where(r => r.FromDateUtc < toDateExclusiveUtc).OrderBy(r => r.FromDateUtc).ToList();
        }

        Task UpsertMonthlyEmissionsAsync(
            IEnumerable<SatelliteMonthlyEmission> records,
            CancellationToken cancellationToken = default);
    }
}
