using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Fetches (via Open-Meteo Elevation Copernicus DEM) or deterministically synthesizes
    /// and caches a 41x41 offline elevation grid covering Luanda's Central Circuit bounding box.
    /// Once persisted to <see cref="ElevationGridAssetPath"/>, all map rebuilds read strictly offline.
    /// </summary>
    public static class LuandaElevationFetcher
    {
        public const string ElevationGridAssetPath = "Assets/_Project/Data/Maps/luanda_elevation_grid.json";
        private const string OpenMeteoEndpoint = "https://api.open-meteo.com/v1/elevation";

        public const int GridResolution = 41;
        public const double GridMinLat = -8.8520;
        public const double GridMaxLat = -8.7680;
        public const double GridMinLon = 13.2000;
        public const double GridMaxLon = 13.2900;

        private const int MaxCoordsPerBatch = 100;
        private const double MetersPerDegreeLat = 111320.0;

        public sealed class ElevationGridData
        {
            public int GridWidth;
            public int GridHeight;
            public double MinLat;
            public double MaxLat;
            public double MinLon;
            public double MaxLon;
            public float MinElevationMeters;
            public float MaxElevationMeters;
            public string Source;
            public string FetchedAtUtc;
            public float[] Elevations;

            public float SampleMeters(double lat, double lon)
            {
                if (Elevations == null || Elevations.Length == 0)
                {
                    return 0f;
                }

                double u = (MaxLon > MinLon) ? (lon - MinLon) / (MaxLon - MinLon) : 0.0;
                double v = (MaxLat > MinLat) ? (lat - MinLat) / (MaxLat - MinLat) : 0.0;

                float fx = Mathf.Clamp((float)u, 0f, 1f) * (GridWidth - 1);
                float fz = Mathf.Clamp((float)v, 0f, 1f) * (GridHeight - 1);

                int x0 = Mathf.FloorToInt(fx);
                int z0 = Mathf.FloorToInt(fz);
                int x1 = Mathf.Min(GridWidth - 1, x0 + 1);
                int z1 = Mathf.Min(GridHeight - 1, z0 + 1);

                float tx = fx - x0;
                float tz = fz - z0;

                float e00 = Elevations[z0 * GridWidth + x0];
                float e10 = Elevations[z0 * GridWidth + x1];
                float e01 = Elevations[z1 * GridWidth + x0];
                float e11 = Elevations[z1 * GridWidth + x1];

                float ex0 = Mathf.Lerp(e00, e10, tx);
                float ex1 = Mathf.Lerp(e01, e11, tx);
                return Mathf.Lerp(ex0, ex1, tz);
            }

            public float SampleMetersAtWorldXZ(float worldX, float worldZ, double originLon, double originLat, float worldScale)
            {
                WorldXZToLonLat(worldX, worldZ, originLon, originLat, worldScale, out double lon, out double lat);
                return SampleMeters(lat, lon);
            }
        }

        public static void WorldXZToLonLat(
            float worldX,
            float worldZ,
            double originLon,
            double originLat,
            float worldScale,
            out double lon,
            out double lat)
        {
            double scale = Math.Max(0.0001, worldScale);
            double cosLat0 = Math.Cos(originLat * Math.PI / 180.0);
            lat = originLat + worldZ / (MetersPerDegreeLat * scale);
            lon = originLon + worldX / (MetersPerDegreeLat * cosLat0 * scale);
        }

        /// <summary>
        /// Loads the cached offline elevation JSON from disk, or generates a deterministic
        /// Luanda coastal-to-plateau fallback grid on disk if no cache file exists yet.
        /// Never makes network requests when the cache already exists.
        /// </summary>
        public static ElevationGridData LoadOfflineOrFallback()
        {
            string fullPath = ResolveProjectPath(ElevationGridAssetPath);
            if (File.Exists(fullPath))
            {
                try
                {
                    ElevationGridData cached = ReadGridFromDisk(fullPath);
                    bool boundsMatch =
                        Math.Abs(cached.MinLat - GridMinLat) < 0.0005 &&
                        Math.Abs(cached.MaxLat - GridMaxLat) < 0.0005 &&
                        Math.Abs(cached.MinLon - GridMinLon) < 0.0005 &&
                        Math.Abs(cached.MaxLon - GridMaxLon) < 0.0005;
                    if (boundsMatch)
                    {
                        return cached;
                    }
                    Debug.LogWarning($"[Quadradinho] Cache '{ElevationGridAssetPath}' com bounding box desactualizado. A regenerar fallback para novo Circuito Central.");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[Quadradinho] Erro ao ler '{ElevationGridAssetPath}' ({ex.Message}). A regenerar fallback offline.");
                }
            }

            ElevationGridData fallback = BuildDeterministicLuandaFallbackGrid();
            WriteGridToDisk(fallback, fullPath);
            return fallback;
        }

        /// <summary>
        /// Fetches the 41x41 Copernicus DEM elevation grid from Open-Meteo in batches of 100 coordinates,
        /// saving to <see cref="ElevationGridAssetPath"/>. Falls back deterministically if any batch fails.
        /// </summary>
        public static ElevationGridData FetchAndSaveElevationGrid()
        {
            int total = GridResolution * GridResolution;
            var elevations = new float[total];
            var lats = new double[total];
            var lons = new double[total];

            for (int row = 0; row < GridResolution; row++)
            {
                double v = row / (double)(GridResolution - 1);
                double lat = GridMinLat + (GridMaxLat - GridMinLat) * v;
                for (int col = 0; col < GridResolution; col++)
                {
                    double u = col / (double)(GridResolution - 1);
                    double lon = GridMinLon + (GridMaxLon - GridMinLon) * u;
                    int idx = row * GridResolution + col;
                    lats[idx] = lat;
                    lons[idx] = lon;
                }
            }

            bool fetchSucceeded = TryFetchAllBatches(lats, lons, elevations, out string failReason);
            ElevationGridData grid;

            if (fetchSucceeded)
            {
                ComputeMinMax(elevations, out float minE, out float maxE);
                grid = new ElevationGridData
                {
                    GridWidth = GridResolution,
                    GridHeight = GridResolution,
                    MinLat = GridMinLat,
                    MaxLat = GridMaxLat,
                    MinLon = GridMinLon,
                    MaxLon = GridMaxLon,
                    MinElevationMeters = minE,
                    MaxElevationMeters = maxE,
                    Source = "Open-Meteo Copernicus DEM",
                    FetchedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    Elevations = elevations
                };
                Debug.Log($"[Quadradinho] Elevação DEM real de Luanda obtida via Open-Meteo ({GridResolution}x{GridResolution} pontos, min={minE:F1}m, max={maxE:F1}m) e guardada em '{ElevationGridAssetPath}'.");
            }
            else
            {
                Debug.LogWarning($"[Quadradinho] Open-Meteo Elevation indisponível ({failReason}). A aplicar perfil topográfico determinístico de Luanda (0m Baía -> 45m–58m Planalto) e a guardar em '{ElevationGridAssetPath}'.");
                grid = BuildDeterministicLuandaFallbackGrid();
            }

            WriteGridToDisk(grid, ResolveProjectPath(ElevationGridAssetPath));
            return grid;
        }

        private static bool TryFetchAllBatches(double[] lats, double[] lons, float[] outElevations, out string failReason)
        {
            failReason = string.Empty;
            int total = lats.Length;
            int batchCount = Mathf.CeilToInt(total / (float)MaxCoordsPerBatch);

            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "QuadradinhoUnityEditor/1.0");

                for (int batchIdx = 0; batchIdx < batchCount; batchIdx++)
                {
                    int start = batchIdx * MaxCoordsPerBatch;
                    int count = Mathf.Min(MaxCoordsPerBatch, total - start);

                    if (EditorUtility.DisplayCancelableProgressBar(
                        "Open-Meteo Elevation (Luanda DEM)",
                        $"A transferir lote {batchIdx + 1}/{batchCount} ({start + count}/{total} coordenadas)...",
                        (batchIdx + 1f) / batchCount))
                    {
                        failReason = "Cancelado pelo utilizador";
                        return false;
                    }

                    if (batchIdx > 0)
                    {
                        Thread.Sleep(1400);
                    }

                    string url = BuildBatchUrl(lats, lons, start, count);
                    HttpResponseMessage resp = null;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        resp = client.GetAsync(url).GetAwaiter().GetResult();
                        if ((int)resp.StatusCode != 429 && resp.StatusCode != HttpStatusCode.ServiceUnavailable)
                        {
                            break;
                        }

                        int waitMs = 4500 * (attempt + 1);
                        if (resp.Headers.RetryAfter?.Delta != null)
                        {
                            waitMs = Mathf.Clamp((int)resp.Headers.RetryAfter.Delta.Value.TotalMilliseconds, 1500, 10000);
                        }
                        resp.Dispose();
                        Thread.Sleep(waitMs);
                    }

                    if (resp == null || !resp.IsSuccessStatusCode)
                    {
                        failReason = resp == null ? "Sem resposta HTTP" : $"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})";
                        return false;
                    }

                    string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    resp.Dispose();
                    JObject json = JObject.Parse(body);
                    var arr = json["elevation"] as JArray;
                    if (arr == null || arr.Count != count)
                    {
                        failReason = $"Resposta inválida no lote {batchIdx + 1}";
                        return false;
                    }

                    for (int k = 0; k < count; k++)
                    {
                        JToken tok = arr[k];
                        float val = (tok == null || tok.Type == JTokenType.Null) ? 0f : tok.Value<float>();
                        if (float.IsNaN(val) || float.IsInfinity(val)) val = 0f;
                        outElevations[start + k] = val;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private static string BuildBatchUrl(double[] lats, double[] lons, int start, int count)
        {
            var latSb = new StringBuilder(count * 10);
            var lonSb = new StringBuilder(count * 10);
            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    latSb.Append(',');
                    lonSb.Append(',');
                }
                latSb.Append(lats[start + i].ToString("F6", CultureInfo.InvariantCulture));
                lonSb.Append(lons[start + i].ToString("F6", CultureInfo.InvariantCulture));
            }
            return $"{OpenMeteoEndpoint}?latitude={latSb}&longitude={lonSb}";
        }

        internal static ElevationGridData BuildDeterministicLuandaFallbackGrid()
        {
            int total = GridResolution * GridResolution;
            var elevations = new float[total];

            for (int row = 0; row < GridResolution; row++)
            {
                double v = row / (double)(GridResolution - 1);
                double lat = GridMinLat + (GridMaxLat - GridMinLat) * v;
                for (int col = 0; col < GridResolution; col++)
                {
                    double u = col / (double)(GridResolution - 1);
                    double lon = GridMinLon + (GridMaxLon - GridMinLon) * u;
                    elevations[row * GridResolution + col] = EvaluateDeterministicLuandaAltitude(lat, lon);
                }
            }

            ComputeMinMax(elevations, out float minE, out float maxE);
            return new ElevationGridData
            {
                GridWidth = GridResolution,
                GridHeight = GridResolution,
                MinLat = GridMinLat,
                MaxLat = GridMaxLat,
                MinLon = GridMinLon,
                MaxLon = GridMaxLon,
                MinElevationMeters = minE,
                MaxElevationMeters = maxE,
                Source = "Fallback Topográfico Luanda",
                FetchedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Elevations = elevations
            };
        }

        private static float EvaluateDeterministicLuandaAltitude(double lat, double lon)
        {
            // Ilha de Luanda sand spit & Chicala bar running diagonally NNE from (-8.807, 13.2226) to (-8.767, 13.2574).
            // Never return submerged 0m along the Ilha strip; keep dry coastal relief (1.5m - 3.0m).
            if (lat >= -8.808 && lat <= -8.767)
            {
                double ilhaCenterLon = 13.2226 + (lat - (-8.807)) * 0.87;
                double ilhaOffset = Math.Abs(lon - ilhaCenterLon);
                if (ilhaOffset <= 0.0045)
                {
                    float crestFactor = 1f - Mathf.Clamp01((float)(ilhaOffset / 0.0045));
                    return Mathf.Lerp(1.5f, 3.0f, Mathf.SmoothStep(0f, 1f, crestFactor));
                }
            }

            // Mainland coastline curve from Samba/Corimba south (-8.852) -> Praia do Bispo (-8.818) ->
            // Av. 4 de Fevereiro Marginal (-8.810) -> Porto/Boavista -> Sonils/Sambizanga north (-8.768).
            double shorelineLon;
            if (lat < -8.814)
            {
                shorelineLon = 13.2005 + Math.Max(0.0, (lat - (-8.842)) * 0.82);
            }
            else if (lat < -8.804)
            {
                shorelineLon = 13.2235 + (lat - (-8.814)) * 2.15;
            }
            else
            {
                shorelineLon = 13.2450 + (lat - (-8.804)) * 0.88;
            }

            double inlandDeg = lon - shorelineLon;
            if (inlandDeg <= 0.0)
            {
                return 0f;
            }

            // Smooth escarpment climb: Marginal/Samba beach (2.2m) -> Baixa/Mutamba (~18-24m) -> Planalto (45-58m)
            float uInland = Mathf.Clamp01((float)(inlandDeg / 0.0145));
            float smoothInland = uInland * uInland * (3f - 2f * uInland);

            float vSouth = Mathf.Clamp01((float)((GridMaxLat - lat) / (GridMaxLat - GridMinLat)));
            float plateau = Mathf.Lerp(42f, 56f, 0.45f * vSouth + 0.55f * Mathf.Clamp01((float)((lon - 13.230) / 0.045)));
            float ridgeRipple = 2.0f * Mathf.Sin((float)(lat * 420.0)) * Mathf.Cos((float)(lon * 380.0));

            // Cidade Alta / Fortaleza escarpment rise around (-8.8180, 13.2320)
            double dLatCidadeAlta = (lat - (-8.8180)) / 0.0042;
            double dLonCidadeAlta = (lon - 13.2320) / 0.0045;
            float cidadeAltaBoost = 28f * Mathf.Exp(-(float)(dLatCidadeAlta * dLatCidadeAlta + dLonCidadeAlta * dLonCidadeAlta))
                                       * Mathf.Clamp01((float)(inlandDeg / 0.0045));

            float h = 2.0f * (1f - smoothInland) + smoothInland * plateau + ridgeRipple * smoothInland + cidadeAltaBoost;
            return Mathf.Clamp(h, 0f, 58f);
        }

        private static void ComputeMinMax(float[] values, out float minVal, out float maxVal)
        {
            minVal = float.MaxValue;
            maxVal = float.MinValue;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] < minVal) minVal = values[i];
                if (values[i] > maxVal) maxVal = values[i];
            }
            if (values.Length == 0)
            {
                minVal = 0f;
                maxVal = 0f;
            }
        }

        private static ElevationGridData ReadGridFromDisk(string fullPath)
        {
            string raw = File.ReadAllText(fullPath, Encoding.UTF8);
            JObject obj = JObject.Parse(raw);
            var arr = obj["elevations"] as JArray;
            if (arr == null || arr.Count == 0)
            {
                throw new InvalidDataException("Array 'elevations' ausente ou vazio.");
            }

            var values = new float[arr.Count];
            for (int i = 0; i < arr.Count; i++)
            {
                values[i] = arr[i].Value<float>();
            }
            ComputeMinMax(values, out float minE, out float maxE);

            return new ElevationGridData
            {
                GridWidth = obj["gridWidth"]?.Value<int>() ?? GridResolution,
                GridHeight = obj["gridHeight"]?.Value<int>() ?? GridResolution,
                MinLat = obj["minLat"]?.Value<double>() ?? GridMinLat,
                MaxLat = obj["maxLat"]?.Value<double>() ?? GridMaxLat,
                MinLon = obj["minLon"]?.Value<double>() ?? GridMinLon,
                MaxLon = obj["maxLon"]?.Value<double>() ?? GridMaxLon,
                MinElevationMeters = obj["minElevationMeters"]?.Value<float>() ?? minE,
                MaxElevationMeters = obj["maxElevationMeters"]?.Value<float>() ?? maxE,
                Source = obj["source"]?.Value<string>() ?? "Cache Offline",
                FetchedAtUtc = obj["fetchedAtUtc"]?.Value<string>() ?? string.Empty,
                Elevations = values
            };
        }

        private static void WriteGridToDisk(ElevationGridData grid, string fullPath)
        {
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var rounded = new JArray();
            for (int i = 0; i < grid.Elevations.Length; i++)
            {
                rounded.Add(Math.Round(grid.Elevations[i], 2));
            }

            var obj = new JObject
            {
                ["gridWidth"] = grid.GridWidth,
                ["gridHeight"] = grid.GridHeight,
                ["minLat"] = grid.MinLat,
                ["maxLat"] = grid.MaxLat,
                ["minLon"] = grid.MinLon,
                ["maxLon"] = grid.MaxLon,
                ["minElevationMeters"] = Math.Round(grid.MinElevationMeters, 2),
                ["maxElevationMeters"] = Math.Round(grid.MaxElevationMeters, 2),
                ["source"] = grid.Source,
                ["fetchedAtUtc"] = grid.FetchedAtUtc,
                ["elevations"] = rounded
            };

            File.WriteAllText(fullPath, obj.ToString(Formatting.Indented), Encoding.UTF8);
            AssetDatabase.ImportAsset(ElevationGridAssetPath, ImportAssetOptions.ForceUpdate);
        }

        private static string ResolveProjectPath(string assetPath)
        {
            if (Path.IsPathRooted(assetPath)) return assetPath;
            string root = Directory.GetParent(Application.dataPath)?.FullName ?? string.Empty;
            return Path.Combine(root, assetPath.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
