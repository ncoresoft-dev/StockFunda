using System.Threading;
using System.Threading.Tasks;
using StockLens_Infrastructure.ExternalServices.Copernicus;

namespace StockLens_Infrastructure.ExternalServices.Mapbox
{
    public interface IMapboxStaticMapService
    {
        /// <summary>
        /// Fetches a high-resolution optical satellite map for an industrial facility.
        /// </summary>
        Task<(byte[] ImageBytes, string ContentType, int Width, int Height)> GetStaticSatelliteImageAsync(
            IndustrialSiteConfig site,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Fetches a high-resolution @2x optical satellite image for an explicit geographic bounding box.
        /// </summary>
        Task<(byte[] ImageBytes, string ContentType, int Width, int Height)> GetStaticSatelliteImageForBoundsAsync(
            double minLon,
            double minLat,
            double maxLon,
            double maxLat,
            int width = 1024,
            int height = 1024,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Checks whether Mapbox has a configured access token.
        /// </summary>
        bool IsConfigured { get; }
    }
}
