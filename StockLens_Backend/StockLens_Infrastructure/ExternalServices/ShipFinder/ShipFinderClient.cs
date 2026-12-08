using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StockLens_Infrastructure.ExternalServices.ShipFinder
{
    public class ShipFinderClient : IShipFinderClient
    {
        private readonly HttpClient _httpClient;
        private readonly ShipFinderSettings _settings;
        private readonly IMemoryCache _cache;
        private readonly ILogger<ShipFinderClient> _logger;

        private static readonly TimeSpan PortCodeCacheDuration = TimeSpan.FromHours(24);

        public ShipFinderClient(
            HttpClient httpClient,
            IOptions<ShipFinderSettings> settings,
            IMemoryCache cache,
            ILogger<ShipFinderClient> logger)
        {
            _httpClient = httpClient;
            _settings = settings.Value;
            _cache = cache;
            _logger = logger;
        }

        public async Task<ShipFinderPortTrafficResult> GetPortMaritimeTrafficAsync(
            string portKeyword,
            string? portCode,
            double[]? zoneBoundingBox,
            string[]? anchorMmsis = null,
            double? centerLat = null,
            double? centerLon = null,
            CancellationToken cancellationToken = default)
        {
            var result = new ShipFinderPortTrafficResult
            {
                PortName = string.IsNullOrWhiteSpace(portKeyword) ? "Adani Mundra Port" : portKeyword,
                PortCode = !string.IsNullOrWhiteSpace(portCode) ? portCode.Trim() : _settings.DefaultPortCode,
                IsConfigured = _settings.IsConfigured,
                FetchedAtUtc = DateTime.UtcNow
            };

            if (!_settings.IsConfigured)
            {
                result.ErrorMessage = "ShipFinder API key is not configured. Add ShipFinder:ApiKey in appsettings.json or set SHIPFINDER_API_KEY.";
                return result;
            }

            var resolvedPortCode = await ResolvePortCodeAsync(portKeyword, result.PortCode, cancellationToken);
            if (!string.IsNullOrWhiteSpace(resolvedPortCode))
            {
                result.PortCode = resolvedPortCode;
            }

            var errors = new List<string>();

            // Primary path for trial/standard keys: use enabled & unmetered VesselsNearby around a stationed port tug MMSI
            if (anchorMmsis != null && anchorMmsis.Length > 0)
            {
                foreach (var mmsi in anchorMmsis.Where(m => !string.IsNullOrWhiteSpace(m)))
                {
                    var nearby = await FetchVesselListAsync(
                        $"/v1/AIS/VesselsNearby?key={Uri.EscapeDataString(_settings.ApiKey)}&mmsi={Uri.EscapeDataString(mmsi.Trim())}",
                        "Nearby",
                        errors,
                        cancellationToken);

                    if (nearby.Count > 0 && IsNearPortCenter(nearby, centerLat, centerLon))
                    {
                        ClassifyNearbyVessels(nearby, result, portKeyword, result.PortCode, centerLat, centerLon);
                        return result;
                    }

                    if (errors.Any(e => e.Contains("status 29", StringComparison.OrdinalIgnoreCase) ||
                                        e.Contains("status 38", StringComparison.OrdinalIgnoreCase)))
                    {
                        result.ErrorMessage = string.Join(" | ", errors.Distinct());
                        return result;
                    }
                }
            }

            // Fallback path for enterprise keys with Voyage + VesselsInZone permissions enabled
            var startTimeUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var endTimeUnix = DateTimeOffset.UtcNow.AddDays(5).ToUnixTimeSeconds();

            var arrivalsTask = FetchVesselListAsync(
                $"/v1/Voyage/PortExpectedArrivals?key={Uri.EscapeDataString(_settings.ApiKey)}&port_code={Uri.EscapeDataString(result.PortCode)}&start_time={startTimeUnix}&end_time={endTimeUnix}&ship_type=0",
                "Inbound",
                errors,
                cancellationToken);

            var berthedTask = FetchVesselListAsync(
                $"/v1/Voyage/PortBerthedVessels?key={Uri.EscapeDataString(_settings.ApiKey)}&port_code={Uri.EscapeDataString(result.PortCode)}",
                "Berthed",
                errors,
                cancellationToken);

            var anchoredTask = FetchVesselListAsync(
                $"/v1/Voyage/PortAnchoredVessels?key={Uri.EscapeDataString(_settings.ApiKey)}&port_code={Uri.EscapeDataString(result.PortCode)}",
                "Anchored",
                errors,
                cancellationToken);

            var regionParam = BuildZonePolygon(zoneBoundingBox);
            var zoneTask = !string.IsNullOrWhiteSpace(regionParam)
                ? FetchVesselListAsync(
                    $"/v1/AIS/VesselsInZone?key={Uri.EscapeDataString(_settings.ApiKey)}&region={Uri.EscapeDataString(regionParam)}&output=1",
                    "Passing",
                    errors,
                    cancellationToken)
                : Task.FromResult(new List<ShipFinderVesselRecord>());

            await Task.WhenAll(arrivalsTask, berthedTask, anchoredTask, zoneTask);

            result.ExpectedArrivals = arrivalsTask.Result;
            result.BerthedVessels = berthedTask.Result;
            result.AnchoredVessels = anchoredTask.Result;

            // Filter out vessels already accounted for in berthed/anchored so "Passing" reflects live transit/nearby traffic
            var stationaryMmsis = new HashSet<string>(
                result.BerthedVessels.Select(v => v.Mmsi)
                    .Concat(result.AnchoredVessels.Select(v => v.Mmsi))
                    .Where(m => !string.IsNullOrWhiteSpace(m)),
                StringComparer.OrdinalIgnoreCase);

            result.PassingVessels = zoneTask.Result
                .Where(v => string.IsNullOrWhiteSpace(v.Mmsi) || !stationaryMmsis.Contains(v.Mmsi))
                .ToList();

            if (errors.Count > 0 &&
                result.ExpectedArrivals.Count == 0 &&
                result.BerthedVessels.Count == 0 &&
                result.AnchoredVessels.Count == 0 &&
                result.PassingVessels.Count == 0)
            {
                result.ErrorMessage = string.Join(" | ", errors.Distinct());
            }

            return result;
        }

        private static bool IsNearPortCenter(List<ShipFinderVesselRecord> vessels, double? centerLat, double? centerLon)
        {
            if (!centerLat.HasValue || !centerLon.HasValue)
            {
                return true;
            }

            var withCoords = vessels.Where(v => v.Latitude.HasValue && v.Longitude.HasValue).ToList();
            if (withCoords.Count == 0)
            {
                return true;
            }

            return withCoords.Any(v =>
                Math.Abs(v.Latitude!.Value - centerLat.Value) <= 0.50 &&
                Math.Abs(v.Longitude!.Value - centerLon.Value) <= 0.50);
        }

        private static void ClassifyNearbyVessels(
            List<ShipFinderVesselRecord> nearby,
            ShipFinderPortTrafficResult result,
            string portKeyword,
            string portCode,
            double? centerLat,
            double? centerLon)
        {
            var destTokens = new List<string> { "MUNDRA", "INMUN", "ADANI" };
            if (!string.IsNullOrWhiteSpace(portKeyword))
            {
                destTokens.Add(portKeyword.Trim().ToUpperInvariant());
            }
            if (!string.IsNullOrWhiteSpace(portCode))
            {
                destTokens.Add(portCode.Trim().ToUpperInvariant());
            }

            foreach (var v in nearby)
            {
                var destUpper = (v.Destination ?? string.Empty).Trim().ToUpperInvariant();
                var statusUpper = (v.Status ?? string.Empty).Trim().ToUpperInvariant();
                var speed = v.SpeedKnots;

                var headingToPort = destTokens.Any(t => !string.IsNullOrWhiteSpace(t) && destUpper.Contains(t));
                var isMoored = statusUpper.Contains("MOOR") || statusUpper == "5";
                var isAnchored = statusUpper.Contains("ANCHOR") || statusUpper == "1";

                if (isAnchored || (!isMoored && speed.HasValue && speed.Value <= 1.0 && !IsInsideTightPortBox(v, centerLat, centerLon)))
                {
                    v.Status = string.IsNullOrWhiteSpace(v.Status) || v.Status == "Nearby" ? "Anchored" : v.Status;
                    result.AnchoredVessels.Add(v);
                }
                else if (isMoored || (speed.HasValue && speed.Value <= 0.5))
                {
                    v.Status = string.IsNullOrWhiteSpace(v.Status) || v.Status == "Nearby" ? "Berthed" : v.Status;
                    result.BerthedVessels.Add(v);
                }
                else if (headingToPort)
                {
                    v.Status = string.IsNullOrWhiteSpace(v.Status) || v.Status == "Nearby" ? "Inbound" : v.Status;
                    result.ExpectedArrivals.Add(v);
                }
                else
                {
                    v.Status = string.IsNullOrWhiteSpace(v.Status) || v.Status == "Nearby" ? "Passing" : v.Status;
                    result.PassingVessels.Add(v);
                }
            }
        }

        private static bool IsInsideTightPortBox(ShipFinderVesselRecord v, double? centerLat, double? centerLon)
        {
            if (!centerLat.HasValue || !centerLon.HasValue || !v.Latitude.HasValue || !v.Longitude.HasValue)
            {
                return true;
            }

            // Tight ~3.3 km x 3.6 km box covering Mundra jetties/terminals so offshore anchored ships (~3-10 nm south) stay in Anchored
            return Math.Abs(v.Latitude.Value - centerLat.Value) <= 0.03 &&
                   Math.Abs(v.Longitude.Value - centerLon.Value) <= 0.035;
        }

        private async Task<string?> ResolvePortCodeAsync(string portKeyword, string fallbackCode, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(portKeyword))
            {
                return fallbackCode;
            }

            var cacheKey = $"shipfinder:portcode:{portKeyword.Trim().ToLowerInvariant()}";
            if (_cache.TryGetValue<string>(cacheKey, out var cached) && !string.IsNullOrWhiteSpace(cached))
            {
                return cached;
            }

            try
            {
                var url = $"/v1/Voyage/PortInfo?key={Uri.EscapeDataString(_settings.ApiKey)}&keywords={Uri.EscapeDataString(portKeyword.Trim())}&max=6";
                using var response = await _httpClient.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    return fallbackCode;
                }

                var json = await response.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(json);
                var items = ExtractArrayElement(doc.RootElement);
                if (items.HasValue)
                {
                    foreach (var item in items.Value.EnumerateArray())
                    {
                        var code = GetStringProp(item, "port_code", "portCode", "portcode", "code", "unlocode");
                        if (!string.IsNullOrWhiteSpace(code))
                        {
                            _cache.Set(cacheKey, code, PortCodeCacheDuration);
                            return code;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to resolve ShipFinder port code for keyword {Keyword}; using fallback {Fallback}", portKeyword, fallbackCode);
            }

            return fallbackCode;
        }

        private async Task<List<ShipFinderVesselRecord>> FetchVesselListAsync(
            string relativeUrl,
            string defaultStatus,
            List<string> errors,
            CancellationToken cancellationToken)
        {
            var vessels = new List<ShipFinderVesselRecord>();

            try
            {
                using var response = await _httpClient.GetAsync(relativeUrl, cancellationToken);
                var payload = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    var msg = $"ShipFinder HTTP {(int)response.StatusCode} ({defaultStatus})";
                    _logger.LogWarning("{Message}: {Body}", msg, payload);
                    lock (errors) { errors.Add(msg); }
                    return vessels;
                }

                if (string.IsNullOrWhiteSpace(payload))
                {
                    return vessels;
                }

                using var doc = JsonDocument.Parse(payload);
                var root = doc.RootElement;

                // Check for ShipFinder error envelope (e.g. status != 0 or code != 0/200)
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var apiErr = CheckApiError(root);
                    if (!string.IsNullOrWhiteSpace(apiErr))
                    {
                        _logger.LogWarning("ShipFinder API error ({Category}): {Error}", defaultStatus, apiErr);
                        lock (errors) { errors.Add($"{defaultStatus}: {apiErr}"); }
                        return vessels;
                    }
                }

                var arrayEl = ExtractArrayElement(root);
                if (!arrayEl.HasValue)
                {
                    return vessels;
                }

                foreach (var item in arrayEl.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    vessels.Add(ParseVessel(item, defaultStatus));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error querying ShipFinder endpoint ({Category})", defaultStatus);
                lock (errors) { errors.Add($"{defaultStatus}: {ex.Message}"); }
            }

            return vessels;
        }

        private static string? CheckApiError(JsonElement root)
        {
            if (root.TryGetProperty("status", out var statusEl) && statusEl.ValueKind == JsonValueKind.Number)
            {
                var s = statusEl.GetInt32();
                if (s != 0 && s != 200)
                {
                    var msg = GetStringProp(root, "msg", "message", "error");
                    return !string.IsNullOrWhiteSpace(msg)
                        ? $"ShipFinder status {s}: {msg}"
                        : $"ShipFinder returned status code {s}";
                }
            }

            if (root.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.Number)
            {
                var c = codeEl.GetInt32();
                if (c != 0 && c != 200)
                {
                    var msg = GetStringProp(root, "msg", "message", "error");
                    return !string.IsNullOrWhiteSpace(msg)
                        ? $"ShipFinder code {c}: {msg}"
                        : $"ShipFinder returned error code {c}";
                }
            }

            return null;
        }

        private static JsonElement? ExtractArrayElement(JsonElement root)
        {
            if (root.ValueKind == JsonValueKind.Array)
            {
                return root;
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var key in new[] { "data", "result", "results", "list", "vessels", "ships", "items", "records" })
            {
                if (root.TryGetProperty(key, out var prop))
                {
                    if (prop.ValueKind == JsonValueKind.Array)
                    {
                        return prop;
                    }
                    if (prop.ValueKind == JsonValueKind.Object)
                    {
                        var nested = ExtractArrayElement(prop);
                        if (nested.HasValue) return nested;
                    }
                }
            }

            return null;
        }

        private static ShipFinderVesselRecord ParseVessel(JsonElement item, string defaultStatus)
        {
            var mmsi = GetStringProp(item, "mmsi", "MMSI");
            var imo = GetStringProp(item, "imo", "IMO");
            var name = GetStringProp(item, "shipname", "ship_name", "shipName", "vessel_name", "vesselName", "name", "Name");
            var type = GetStringProp(item, "shiptype", "ship_type", "shipType", "vessel_type", "vesselType", "type", "shiptype_text");
            var flag = GetStringProp(item, "flag", "country", "flag_country", "nationality");
            var navStatus = GetStringProp(item, "nav_status", "navStatus", "status_text", "status");
            var dest = GetStringProp(item, "dest", "destination", "Destination");
            var eta = GetStringProp(item, "eta", "ETA", "expected_arrival", "expectedArrival");
            var arrivalTime = GetStringProp(item, "ata", "arrival_time", "arrivalTime", "berth_time", "anchor_time");
            var berth = GetStringProp(item, "berth", "berth_name", "berthName", "terminal");
            var lastTime = GetStringProp(item, "last_time", "lastTime", "updatetime", "update_time", "timestamp", "postime");

            return new ShipFinderVesselRecord
            {
                Mmsi = mmsi,
                Imo = imo == "0" ? string.Empty : imo,
                ShipName = string.IsNullOrWhiteSpace(name) ? (string.IsNullOrWhiteSpace(mmsi) ? "Unknown Vessel" : $"MMSI {mmsi}") : name,
                ShipType = FormatShipType(type),
                Flag = flag,
                Status = string.IsNullOrWhiteSpace(navStatus) ? defaultStatus : navStatus,
                Destination = dest,
                Eta = FormatTimestamp(eta),
                ArrivalTime = FormatTimestamp(arrivalTime),
                BerthName = berth,
                Longitude = GetDoubleProp(item, "lon", "lng", "longitude", "Lon"),
                Latitude = GetDoubleProp(item, "lat", "latitude", "Lat"),
                SpeedKnots = GetDoubleProp(item, "sog", "speed", "Speed"),
                Course = GetDoubleProp(item, "cog", "course", "Course"),
                Heading = GetDoubleProp(item, "hdg", "heading", "true_heading"),
                Draught = GetDoubleProp(item, "draught", "draft"),
                Dwt = GetDoubleProp(item, "dwt", "deadweight"),
                LastUpdatedUtc = FormatTimestamp(lastTime)
            };
        }

        private static string FormatTimestamp(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Trim() == "0")
            {
                return string.Empty;
            }

            if (long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix))
            {
                if (unix <= 0) return string.Empty;
                // Handle both seconds (10 digits) and milliseconds (13 digits)
                var dto = unix > 9_999_999_999L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(unix)
                    : DateTimeOffset.FromUnixTimeSeconds(unix);
                return dto.ToOffset(TimeSpan.FromHours(5.5)).ToString("dd MMM yyyy, HH:mm 'IST'", CultureInfo.InvariantCulture);
            }

            return raw;
        }

        private static string FormatShipType(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
            {
                return raw;
            }

            var label = code switch
            {
                >= 80 and <= 89 => "Tanker",
                >= 70 and <= 79 => "Cargo",
                >= 60 and <= 69 => "Passenger",
                50 => "Pilot Vessel",
                51 => "Search & Rescue",
                52 => "Tug",
                53 => "Port Tender",
                54 => "Anti-Pollution",
                55 => "Law Enforcement",
                58 => "Medical Transport",
                59 => "Special Craft",
                >= 40 and <= 49 => "High-Speed Craft",
                30 => "Fishing",
                31 or 32 => "Towing",
                33 => "Dredging",
                34 => "Diving Ops",
                35 => "Military Ops",
                36 => "Sailing",
                37 => "Pleasure Craft",
                >= 20 and <= 29 => "Wing in Ground",
                _ => "Vessel"
            };

            return $"{label} ({code})";
        }

        private static string BuildZonePolygon(double[]? bbox)
        {
            if (bbox == null || bbox.Length < 4)
            {
                return string.Empty;
            }

            // Clamp to <= 1 deg x 1 deg per ShipFinder VesselsInZone recommendation
            var minLon = bbox[0];
            var minLat = bbox[1];
            var maxLon = Math.Min(bbox[2], minLon + 0.95);
            var maxLat = Math.Min(bbox[3], minLat + 0.95);

            return string.Create(
                CultureInfo.InvariantCulture,
                $"{minLon:F4},{minLat:F4}-{maxLon:F4},{minLat:F4}-{maxLon:F4},{maxLat:F4}-{minLon:F4},{maxLat:F4}");
        }

        private static string GetStringProp(JsonElement obj, params string[] names)
        {
            foreach (var name in names)
            {
                if (obj.TryGetProperty(name, out var el))
                {
                    if (el.ValueKind == JsonValueKind.String)
                    {
                        var s = el.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
                    }
                    else if (el.ValueKind == JsonValueKind.Number)
                    {
                        return el.GetRawText();
                    }
                }
            }
            return string.Empty;
        }

        private static double? GetDoubleProp(JsonElement obj, params string[] names)
        {
            foreach (var name in names)
            {
                if (obj.TryGetProperty(name, out var el))
                {
                    if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d))
                    {
                        return d;
                    }
                    if (el.ValueKind == JsonValueKind.String &&
                        double.TryParse(el.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
                    {
                        return parsed;
                    }
                }
            }
            return null;
        }
    }
}
