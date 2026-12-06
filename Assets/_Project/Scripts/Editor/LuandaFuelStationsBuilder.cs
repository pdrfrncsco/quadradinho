using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Quadradinho.World;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Reads all <c>amenity == "fuel"</c> features (Polygon &amp; Point) from
    /// <c>Assets/_Project/Data/Maps/luanda_buildings.geojson</c>, guarantees at least 4 well-distributed
    /// stations along Luanda's key MVP axes, builds low-poly brand-colored canopies (&gt;= 4.6m clearance),
    /// islands, convenience stores, emissive price totems, and attaches functional <see cref="FuelStationZone"/> triggers.
    /// </summary>
    internal static class LuandaFuelStationsBuilder
    {
        private const double MetersPerDegreeLat = 111320.0;
        private const float FoundationDepth = 3.5f;
        private const float MinStationSpacingMeters = 36f;

        private const string SonangolRedMatPath = "Assets/_Project/Materials/Mat_Luanda_FuelSonangolRed.mat";
        private const string SonangolYellowMatPath = "Assets/_Project/Materials/Mat_Luanda_FuelSonangolYellow.mat";
        private const string PumangolGreenMatPath = "Assets/_Project/Materials/Mat_Luanda_FuelPumangolGreen.mat";

        private enum FuelBrand
        {
            Sonangol = 0,
            Pumangol = 1,
            TotalEnergies = 2
        }

        private readonly struct FuelCandidate
        {
            public readonly string Name;
            public readonly FuelBrand Brand;
            public readonly Vector2 WorldXZ;
            public readonly float ExclusionRadius;

            public FuelCandidate(string name, FuelBrand brand, Vector2 worldXZ, float exclusionRadius)
            {
                Name = name;
                Brand = brand;
                WorldXZ = worldXZ;
                ExclusionRadius = exclusionRadius;
            }
        }

        private sealed class BrandMaterials
        {
            public Material SonangolRed;
            public Material SonangolYellow;
            public Material PumangolGreen;
        }

        public static int BuildAllFuelStations(
            LuandaUrbanSceneryKitBuilder.SceneryBatchContext ctx,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            List<(Vector2 center, float radius)> reservedAreas,
            List<(Vector2 center, float radius)> buildingExclusions,
            double originLat,
            double originLon,
            float worldScale,
            string geoJsonAssetPath = LuandaBuildingsGeoJsonBuilder.DefaultBuildingsGeoJsonPath)
        {
            BrandMaterials brandMats = LoadBrandMaterials();
            double cosLat0 = Math.Cos(originLat * Math.PI / 180.0);

            Vector2 Project(double lat, double lon)
            {
                float x = (float)((lon - originLon) * MetersPerDegreeLat * cosLat0 * worldScale);
                float z = (float)((lat - originLat) * MetersPerDegreeLat * worldScale);
                return new Vector2(x, z);
            }

            var candidates = new List<FuelCandidate>(32);
            LoadGeoJsonFuelCandidates(geoJsonAssetPath, originLat, originLon, cosLat0, worldScale, candidates);

            // Guarantee at least 4 key MVP corridor stations if any zone is missing in GeoJSON
            EnsureZoneStation(candidates, Project(-8.8072, 13.2213), "Sonangol — PA Fortaleza", FuelBrand.Sonangol, minCoverageMeters: 120f);
            EnsureZoneStation(candidates, Project(-8.8065, 13.2412), "Pumangol — Marginal / Porto", FuelBrand.Pumangol, minCoverageMeters: 180f);
            EnsureZoneStation(candidates, Project(-8.8215, 13.2375), "Pumangol — Mutamba / Sagrada Família", FuelBrand.Pumangol, minCoverageMeters: 160f, requireExactBrand: true);
            EnsureZoneStation(candidates, Project(-8.8510, 13.2318), "TotalEnergies — Eixo Aeroporto 4 de Fevereiro", FuelBrand.TotalEnergies, minCoverageMeters: 220f);

            GameObject worldRoot = GameObject.Find("Phase2_WorldSystem") ?? new GameObject("Phase2_WorldSystem");
            Transform existingStations = worldRoot.transform.Find("FuelStations");
            if (existingStations != null)
            {
                UnityEngine.Object.DestroyImmediate(existingStations.gameObject);
            }
            var stationsRoot = new GameObject("FuelStations");
            stationsRoot.transform.SetParent(worldRoot.transform, false);

            var placedCenters = new List<Vector2>(32);
            int builtCount = 0;

            for (int i = 0; i < candidates.Count; i++)
            {
                FuelCandidate cand = candidates[i];
                if (!ctx.Coast.IsFootprintOnDryGround(cand.WorldXZ.x, cand.WorldXZ.y, 4f))
                {
                    continue;
                }

                // Skip duplicates too close to an already placed station
                bool tooClose = false;
                for (int p = 0; p < placedCenters.Count; p++)
                {
                    if ((placedCenters[p] - cand.WorldXZ).sqrMagnitude < MinStationSpacingMeters * MinStationSpacingMeters)
                    {
                        tooClose = true;
                        break;
                    }
                }
                if (tooClose) continue;

                Quaternion rot = ctx.SpatialIndex.TryGetNearestRoadTangent(cand.WorldXZ.x, cand.WorldXZ.y, out Vector2 tangentXZ)
                    ? Quaternion.LookRotation(new Vector3(tangentXZ.x, 0f, tangentXZ.y), Vector3.up)
                    : Quaternion.identity;

                const float padW = 11.5f;
                const float padL = 15.5f;
                if (!LuandaUrbanSceneryKitBuilder.TryResolveClearFootprintPosition(
                    ctx, cand.WorldXZ, rot, padW, padL,
                    requiredMarginMeters: 1.6f, maxSearchRadius: 55f,
                    reservedAreas: reservedAreas, out Vector2 resolvedXZ))
                {
                    continue;
                }

                placedCenters.Add(resolvedXZ);
                float halfExt = 0.5f * Mathf.Sqrt(padW * padW + padL * padL);
                reservedAreas?.Add((resolvedXZ, halfExt + 3f));
                buildingExclusions?.Add((cand.WorldXZ, cand.ExclusionRadius));
                buildingExclusions?.Add((resolvedXZ, halfExt + 5f));
                ctx.PlacedFootprints.Add((resolvedXZ, rot, padW, padL));

                float groundY = ctx.SampleTerrainY(resolvedXZ.x, resolvedXZ.y);
                Vector3 stationCenter = new Vector3(resolvedXZ.x, groundY, resolvedXZ.y);

                BuildLowPolyFuelStationGeometry(ctx, stationCenter, rot, cand.Brand, brandMats);
                SpawnFuelStationTrigger(stationsRoot.transform, stationCenter, rot, cand.Name, GetBrandLabel(cand.Brand), builtCount);

                ctx.BuildingAndLandmarkCount++;
                builtCount++;
            }

            Debug.Log($"[Quadradinho] Bombas de Combustível construídas: {builtCount} estações funcionais (com FuelStationZone + Radar).");
            return builtCount;
        }

        private static void LoadGeoJsonFuelCandidates(
            string geoJsonAssetPath,
            double originLat,
            double originLon,
            double cosLat0,
            float worldScale,
            List<FuelCandidate> outCandidates)
        {
            string fullPath = Path.IsPathRooted(geoJsonAssetPath)
                ? geoJsonAssetPath
                : Path.Combine(Directory.GetParent(Application.dataPath)?.FullName ?? string.Empty, geoJsonAssetPath.Replace('/', Path.DirectorySeparatorChar));

            if (!File.Exists(fullPath)) return;

            JObject root = JObject.Parse(File.ReadAllText(fullPath, Encoding.UTF8));
            if (!(root["features"] is JArray features)) return;

            int unnamedCounter = 0;
            foreach (JToken tok in features)
            {
                if (!(tok is JObject feat)) continue;
                var props = feat["properties"] as JObject;
                var geom = feat["geometry"] as JObject;
                if (props == null || geom == null) continue;

                string amenity = props["amenity"]?.Value<string>();
                if (!string.Equals(amenity, "fuel", StringComparison.OrdinalIgnoreCase)) continue;

                string gType = geom["type"]?.Value<string>();
                JArray coords = geom["coordinates"] as JArray;
                if (coords == null || coords.Count == 0) continue;

                double lat, lon;
                float exclRadius = 18f;

                if (gType == "Point" && coords.Count >= 2)
                {
                    lon = coords[0].Value<double>();
                    lat = coords[1].Value<double>();
                }
                else if (gType == "Polygon" && coords[0] is JArray ring && ring.Count >= 3)
                {
                    ComputeRingLonLatCentroid(ring, out lon, out lat);
                    exclRadius = 24f;
                }
                else if (gType == "MultiPolygon" && coords[0] is JArray poly0 && poly0[0] is JArray mRing && mRing.Count >= 3)
                {
                    ComputeRingLonLatCentroid(mRing, out lon, out lat);
                    exclRadius = 26f;
                }
                else
                {
                    continue;
                }

                float x = (float)((lon - originLon) * MetersPerDegreeLat * cosLat0 * worldScale);
                float z = (float)((lat - originLat) * MetersPerDegreeLat * worldScale);

                string rawName = props["name"]?.Value<string>() ?? string.Empty;
                string rawBrand = props["brand"]?.Value<string>() ?? string.Empty;
                string rawOp = props["operator"]?.Value<string>() ?? string.Empty;
                string combined = (rawName + " " + rawBrand + " " + rawOp).ToLowerInvariant();

                FuelBrand brand;
                if (combined.Contains("total"))
                {
                    brand = FuelBrand.TotalEnergies;
                }
                else if (combined.Contains("puma"))
                {
                    brand = FuelBrand.Pumangol;
                }
                else if (combined.Contains("sonangol"))
                {
                    brand = FuelBrand.Sonangol;
                }
                else
                {
                    brand = (unnamedCounter++ % 2 == 0) ? FuelBrand.Pumangol : FuelBrand.Sonangol;
                }

                string displayName = !string.IsNullOrWhiteSpace(rawName)
                    ? rawName.Trim()
                    : $"{GetBrandLabel(brand)} — Posto Luanda";

                outCandidates.Add(new FuelCandidate(displayName, brand, new Vector2(x, z), exclRadius));
            }
        }

        private static void EnsureZoneStation(
            List<FuelCandidate> candidates,
            Vector2 targetXZ,
            string fallbackName,
            FuelBrand fallbackBrand,
            float minCoverageMeters,
            bool requireExactBrand = false)
        {
            float minSq = minCoverageMeters * minCoverageMeters;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (requireExactBrand && candidates[i].Brand != fallbackBrand) continue;
                if ((candidates[i].WorldXZ - targetXZ).sqrMagnitude <= minSq)
                {
                    return;
                }
            }
            candidates.Add(new FuelCandidate(fallbackName, fallbackBrand, targetXZ, 20f));
        }

        private static void BuildLowPolyFuelStationGeometry(
            LuandaUrbanSceneryKitBuilder.SceneryBatchContext ctx,
            Vector3 c,
            Quaternion rot,
            FuelBrand brand,
            BrandMaterials brandMats)
        {
            ResolveBrandPalette(ctx.Mats, brandMats, brand, out Material primaryMat, out Material accentMat);

            // Compute minimum corner terrain Y so foundations reach -3.5m cleanly on hillsides without floating edges
            float minCornerY = c.y;
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 corner = c + rot * new Vector3(sx * 6.8f, 0f, sz * 8.8f);
                    float cy = ctx.SampleTerrainY(corner.x, corner.z);
                    if (cy < minCornerY) minCornerY = cy;
                }
            }
            float baseBottomY = minCornerY - FoundationDepth;

            // 0. Flush outer access concrete pavement (+0.03m, non-blocking) so station never sits isolated on bare soil
            bool wideApronClear = ctx.SpatialIndex.IsOrientedFootprintClear(
                c.x, c.z, rot, sizeX: 13.6f, sizeZ: 17.6f, requiredMarginMeters: 0.25f, out _, out _);
            float apronW = wideApronClear ? 13.6f : 11.4f;
            float apronL = wideApronClear ? 17.6f : 15.4f;
            float apronTopY = c.y + 0.03f;
            float apronH = Mathf.Max(0.4f, apronTopY - baseBottomY);
            ctx.AddBox(
                new Vector3(c.x, (apronTopY + baseBottomY) * 0.5f, c.z),
                rot,
                new Vector3(apronW, apronH, apronL),
                ctx.Mats.BuildingConcrete,
                "FuelAccessApron",
                withCollider: false);

            // 1. Concrete forecourt pad flush-step (+0.08m) with solid foundation
            const float padSurfaceOffset = 0.08f;
            float padTopY = c.y + padSurfaceOffset;
            float padH = Mathf.Max(0.4f, padTopY - baseBottomY);
            ctx.AddBox(
                new Vector3(c.x, (padTopY + baseBottomY) * 0.5f, c.z),
                rot,
                new Vector3(11.2f, padH, 15.2f),
                ctx.Mats.Sidewalk,
                "FuelPad",
                withCollider: true);

            // Bay ground markings (white stop/bay stripes)
            ctx.AddBox(c + rot * new Vector3(-2.6f, padSurfaceOffset + 0.02f, 0f), rot, new Vector3(0.18f, 0.03f, 8.5f), ctx.Mats.LaneLine, "FuelBayLine", false);
            ctx.AddBox(c + rot * new Vector3(2.6f, padSurfaceOffset + 0.02f, 0f), rot, new Vector3(0.18f, 0.03f, 8.5f), ctx.Mats.LaneLine, "FuelBayLine", false);

            // 2. 4 metallic canopy pillars at outer corners (wide clear lanes for Hiace)
            const float canopyClearBottomY = 4.75f; // >= 4.6m clearance!
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 postPos = c + rot * new Vector3(sx * 4.4f, padSurfaceOffset + canopyClearBottomY * 0.5f, sz * 4.5f);
                    ctx.AddBox(postPos, rot, new Vector3(0.32f, canopyClearBottomY, 0.32f), ctx.Mats.PoleMetal, "FuelPillar", true);
                }
            }

            // 3. High brand-colored canopy roof (>= 4.6m free height, NO collider overhead)
            Vector3 canopyCenter = c + Vector3.up * (padSurfaceOffset + canopyClearBottomY + 0.42f);
            ctx.AddBox(canopyCenter, rot, new Vector3(10.6f, 0.55f, 11.4f), ctx.Mats.BodyWhite, "FuelCanopyDeck", false);
            ctx.AddBox(canopyCenter + Vector3.up * 0.14f, rot, new Vector3(10.85f, 0.36f, 11.65f), primaryMat, "FuelCanopyFascia", false);
            ctx.AddBox(canopyCenter - Vector3.up * 0.14f, rot, new Vector3(10.80f, 0.14f, 11.60f), accentMat, "FuelCanopyTrim", false);

            // 4. 2 central pump islands with dispensers
            for (int iz = -1; iz <= 1; iz += 2)
            {
                Vector3 islPos = c + rot * new Vector3(0f, padSurfaceOffset, iz * 2.2f);
                ctx.AddBox(islPos + Vector3.up * 0.12f, rot, new Vector3(1.1f, 0.24f, 2.6f), ctx.Mats.Curb, "FuelIslandCurb", true);
                ctx.AddBox(islPos + Vector3.up * 1.05f, rot, new Vector3(0.65f, 1.65f, 1.25f), primaryMat, "FuelDispenser", true);
                ctx.AddBox(islPos + Vector3.up * 1.35f, rot, new Vector3(0.70f, 0.42f, 0.82f), ctx.Mats.BodyWhite, "FuelDispenserScreen", false);
            }

            // 5. Small convenience store / kiosk at the rear (-Z or -X side, clear of lanes)
            Vector3 shopCenter = c + rot * new Vector3(-4.1f, 0f, -5.9f);
            float shopTopY = c.y + 3.2f;
            ctx.AddBox(
                new Vector3(shopCenter.x, (shopTopY + baseBottomY) * 0.5f, shopCenter.z),
                rot,
                new Vector3(3.0f, shopTopY - baseBottomY, 3.4f),
                ctx.Mats.BodyWhite,
                "FuelShopBody",
                true);
            ctx.AddBox(shopCenter + Vector3.up * 3.35f, rot, new Vector3(3.3f, 0.35f, 3.7f), primaryMat, "FuelShopRoof", false);
            ctx.AddBox(shopCenter + rot * new Vector3(1.55f, 1.6f, 0f), rot, new Vector3(0.12f, 1.8f, 2.2f), ctx.Mats.GlassBlue, "FuelShopWindow", false);

            // 6. Emissive price totem near entrance
            Vector3 totemPos = c + rot * new Vector3(4.6f, padSurfaceOffset, 6.2f);
            ctx.AddBox(totemPos + Vector3.up * 2.1f, rot, new Vector3(0.35f, 4.2f, 1.1f), primaryMat, "FuelTotemBody", true);
            ctx.AddBox(totemPos + Vector3.up * 3.2f, rot, new Vector3(0.42f, 1.1f, 0.95f), accentMat, "FuelTotemLogo", false);
            ctx.AddBox(totemPos + Vector3.up * 1.85f, rot, new Vector3(0.40f, 1.25f, 0.85f), ctx.Mats.LampGlow, "FuelTotemPricesGlow", false);
        }

        private static void SpawnFuelStationTrigger(
            Transform parent,
            Vector3 center,
            Quaternion rot,
            string stationName,
            string brandName,
            int index)
        {
            var go = new GameObject($"FuelStation_{index:00}_{brandName}");
            go.transform.SetParent(parent, false);
            go.transform.position = center + Vector3.up * 1.8f;
            go.transform.rotation = rot;

            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(10.5f, 3.8f, 11.5f);

            var zone = go.AddComponent<FuelStationZone>();
            zone.Configure(stationName, brandName, 5.0f);
        }

        private static void ResolveBrandPalette(
            LuandaGeoJsonRoadImporter.MaterialsBundle mats,
            BrandMaterials brandMats,
            FuelBrand brand,
            out Material primary,
            out Material accent)
        {
            switch (brand)
            {
                case FuelBrand.Pumangol:
                    primary = brandMats.PumangolGreen;
                    accent = brandMats.SonangolRed;
                    break;
                case FuelBrand.TotalEnergies:
                    primary = mats.CandongueiroBlue;
                    accent = brandMats.SonangolRed;
                    break;
                default:
                    primary = brandMats.SonangolRed;
                    accent = brandMats.SonangolYellow;
                    break;
            }
        }

        private static string GetBrandLabel(FuelBrand brand) => brand switch
        {
            FuelBrand.Pumangol => "Pumangol",
            FuelBrand.TotalEnergies => "TotalEnergies",
            _ => "Sonangol"
        };

        private static void ComputeRingLonLatCentroid(JArray ring, out double lon, out double lat)
        {
            double sumLon = 0.0;
            double sumLat = 0.0;
            int count = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                if (!(ring[i] is JArray c) || c.Count < 2) continue;
                sumLon += c[0].Value<double>();
                sumLat += c[1].Value<double>();
                count++;
            }
            lon = count > 0 ? sumLon / count : 0.0;
            lat = count > 0 ? sumLat / count : 0.0;
        }

        private static BrandMaterials LoadBrandMaterials()
        {
            return new BrandMaterials
            {
                SonangolRed = EnsureMat(SonangolRedMatPath, new Color(0.85f, 0.14f, 0.14f), 0.05f, 0.35f),
                SonangolYellow = EnsureMat(SonangolYellowMatPath, new Color(0.96f, 0.72f, 0.04f), 0.05f, 0.35f),
                PumangolGreen = EnsureMat(PumangolGreenMatPath, new Color(0.05f, 0.48f, 0.24f), 0.05f, 0.35f)
            };
        }

        private static Material EnsureMat(string path, Color color, float metallic, float smoothness)
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(urpLit);
                AssetDatabase.CreateAsset(mat, path);
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }
    }
}
