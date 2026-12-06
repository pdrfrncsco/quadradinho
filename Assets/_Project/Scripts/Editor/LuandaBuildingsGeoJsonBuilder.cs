using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Parses real Luanda OpenStreetMap GeoJSON footprints (<c>Assets/_Project/Data/Maps/luanda_buildings.geojson</c>),
    /// projects coordinates using the exact Mutamba origin and <c>WorldScale</c>, triangulates 2D polygons
    /// via strict ear-clipping (zero broken fan-fallback triangles), preserves iconic landmarks against
    /// widened Unity avenues, and anchors downhill foundations (<c>-3.5m</c>).
    /// </summary>
    internal static class LuandaBuildingsGeoJsonBuilder
    {
        public const string DefaultBuildingsGeoJsonPath = "Assets/_Project/Data/Maps/luanda_buildings.geojson";

        private const double MetersPerDegreeLat = 111320.0;
        private const float BuildingHeightScale = 0.55f;
        private const float MaxCampusBuildingAreaRealM2 = 15000f;
        private const float MinPolygonAreaWorldM2 = 2.0f;
        private const float FoundationDepthBelowMinTerrain = 3.5f;
        private const float PierTopAboveBayWater = 1.20f;
        private const float PierBottomBelowBayWater = 1.20f;
        private const float MinRecessClearanceMeters = 0.65f;
        private const float BayWaterY = LuandaGeoJsonRoadImporter.BayWaterElevationY;

        internal readonly struct GeoBuildingsReport
        {
            public readonly int RealBuildingsExtruded;
            public readonly int PlazasAndParksPlaced;
            public readonly int PiersExtruded;
            public readonly int SkippedHeroDuplicatesCount;
            public readonly int RecessedPolygonsCount;
            public readonly int SkippedGiantOrInvalidCount;
            public readonly int EarClipFallbacksCount;

            public GeoBuildingsReport(
                int realBuildingsExtruded,
                int plazasAndParksPlaced,
                int piersExtruded,
                int skippedHeroDuplicatesCount,
                int recessedPolygonsCount,
                int skippedGiantOrInvalidCount,
                int earClipFallbacksCount)
            {
                RealBuildingsExtruded = realBuildingsExtruded;
                PlazasAndParksPlaced = plazasAndParksPlaced;
                PiersExtruded = piersExtruded;
                SkippedHeroDuplicatesCount = skippedHeroDuplicatesCount;
                RecessedPolygonsCount = recessedPolygonsCount;
                SkippedGiantOrInvalidCount = skippedGiantOrInvalidCount;
                EarClipFallbacksCount = earClipFallbacksCount;
            }
        }

        internal readonly struct OccupiedFootprintBounds
        {
            public readonly Rect ExpandedAabb;
            public readonly Vector2[] RingXZ;

            public OccupiedFootprintBounds(Vector2[] ringXZ, float expandMeters)
            {
                RingXZ = ringXZ;
                float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                for (int i = 0; i < ringXZ.Length; i++)
                {
                    Vector2 p = ringXZ[i];
                    if (p.x < minX) minX = p.x;
                    if (p.x > maxX) maxX = p.x;
                    if (p.y < minZ) minZ = p.y;
                    if (p.y > maxZ) maxZ = p.y;
                }
                ExpandedAabb = Rect.MinMaxRect(
                    minX - expandMeters,
                    minZ - expandMeters,
                    maxX + expandMeters,
                    maxZ + expandMeters);
            }
        }

        private enum GeoFeatureKind
        {
            None = 0,
            RealBuilding = 1,
            FlatPlaza = 2,
            FlatParkOrPitch = 3,
            Pier = 4
        }

        private enum IconicLandmarkKind
        {
            None = 0,
            AssembleiaNacional = 1,
            LargoIndependencia = 2,
            SagradaFamilia = 3,
            BancoNacionalAngola = 4,
            FortalezaSaoMiguel = 5
        }

        public static GeoBuildingsReport BuildFromGeoJson(
            LuandaUrbanSceneryKitBuilder.SceneryBatchContext ctx,
            List<(Vector2 center, float radius)> reservedAreas,
            List<OccupiedFootprintBounds> occupiedFootprints,
            double originLat,
            double originLon,
            float worldScale,
            IReadOnlyList<(Vector2 center, float radius)> heroLandmarkExclusions = null,
            string geoJsonAssetPath = DefaultBuildingsGeoJsonPath)
        {
            int realBuildingsExtruded = 0;
            int plazasAndParksPlaced = 0;
            int piersExtruded = 0;
            int skippedHeroDuplicatesCount = 0;
            int recessedPolygonsCount = 0;
            int skippedGiantOrInvalidCount = 0;
            int earClipFallbacksCount = 0;

            string fullPath = ResolveProjectPath(geoJsonAssetPath);
            if (!File.Exists(fullPath))
            {
                Debug.LogWarning($"[Quadradinho] Ficheiro de edifícios GeoJSON não encontrado em '{geoJsonAssetPath}'.");
                return default;
            }

            string rawJson = File.ReadAllText(fullPath, Encoding.UTF8);
            JObject root = JObject.Parse(rawJson);
            var features = root["features"] as JArray;
            if (features == null || features.Count == 0)
            {
                return default;
            }

            double cosLat0 = Math.Cos(originLat * Math.PI / 180.0);
            float scaleSq = Mathf.Max(0.01f, worldScale * worldScale);

            foreach (JToken token in features)
            {
                if (!(token is JObject feat)) continue;
                var geometry = feat["geometry"] as JObject;
                var props = feat["properties"] as JObject;
                if (geometry == null || props == null) continue;

                string geomType = geometry["type"]?.Value<string>();
                if (geomType != "Polygon" && geomType != "MultiPolygon")
                {
                    continue;
                }

                string featureId = feat["id"]?.Value<string>() ?? string.Empty;
                GeoFeatureKind kind = ClassifyFeature(featureId, props);
                if (kind == GeoFeatureKind.None)
                {
                    continue;
                }

                bool isKnownHeroByMetadata = IsHeroLandmarkByIdOrName(featureId, props);
                var coordsToken = geometry["coordinates"] as JArray;
                if (coordsToken == null || coordsToken.Count == 0) continue;

                var polygons = new List<JArray>(geomType == "Polygon" ? 1 : coordsToken.Count);
                if (geomType == "Polygon")
                {
                    polygons.Add(coordsToken);
                }
                else
                {
                    for (int p = 0; p < coordsToken.Count; p++)
                    {
                        if (coordsToken[p] is JArray polyArr && polyArr.Count > 0)
                        {
                            polygons.Add(polyArr);
                        }
                    }
                }

                for (int pIdx = 0; pIdx < polygons.Count; pIdx++)
                {
                    JArray outerRing = polygons[pIdx][0] as JArray;
                    if (outerRing == null || outerRing.Count < 3) continue;

                    Vector2[] rawProjected = ProjectRing(outerRing, originLon, originLat, cosLat0, worldScale);
                    Vector2[] cleaned = CleanRing2D(rawProjected, out float signedArea);
                    if (cleaned == null || cleaned.Length < 3)
                    {
                        skippedGiantOrInvalidCount++;
                        continue;
                    }

                    float worldArea = Mathf.Abs(signedArea);
                    float realAreaM2 = worldArea / scaleSq;

                    string historicTag = GetProp(props, "historic");
                    if (kind == GeoFeatureKind.RealBuilding && realAreaM2 > MaxCampusBuildingAreaRealM2)
                    {
                        skippedGiantOrInvalidCount++;
                        continue;
                    }

                    ComputeCentroidAndBounds(cleaned, out Vector2 centroid, out float minTerY, out float maxTerY, ctx);

                    // Anti-duplication: skip any GeoJSON polygon belonging to the 20 dedicated Hero Landmarks or Fuel Stations
                    if (isKnownHeroByMetadata || IsInsideExclusionZone(centroid, cleaned, heroLandmarkExclusions))
                    {
                        skippedHeroDuplicatesCount++;
                        continue;
                    }

                    if (kind == GeoFeatureKind.FlatPlaza || kind == GeoFeatureKind.FlatParkOrPitch)
                    {
                        ReservePolygonAndCenter(cleaned, centroid, 5.0f, reservedAreas, occupiedFootprints);

                        // Never emit flat plaza/park plates across or enclosing any road or roundabout
                        if (ctx.SpatialIndex.DoesPolygonCrossRoadCenterline(cleaned) ||
                            ctx.SpatialIndex.DoesAnyRoadPassInsidePolygon(cleaned) ||
                            !ctx.SpatialIndex.IsPolygonClearOfRoads(cleaned, requiredEdgeMargin: 0.25f))
                        {
                            continue;
                        }

                        Mesh flatMesh = BuildFlatDrapedPolygonMesh(
                            cleaned, minTerY - 0.03f, out bool usedFallback);
                        if (usedFallback)
                        {
                            earClipFallbacksCount++;
                            continue;
                        }

                        if (flatMesh != null)
                        {
                            Material mat = kind == GeoFeatureKind.FlatParkOrPitch ? ctx.Mats.FoliageGreen : ctx.Mats.Sidewalk;
                            ctx.AddMesh(flatMesh, mat, kind == GeoFeatureKind.FlatParkOrPitch ? "GeoPark" : "GeoPlaza", withCollider: false);
                            plazasAndParksPlaced++;
                        }
                        continue;
                    }

                    if (kind == GeoFeatureKind.Pier)
                    {
                        if (LuandaCoastlineAndHorizonBuilder.MainlandSignedLandDistance(centroid.x, centroid.y) < -80f ||
                            ctx.SpatialIndex.DoesPolygonCrossRoadCenterline(cleaned) ||
                            ctx.SpatialIndex.DoesAnyRoadPassInsidePolygon(cleaned))
                        {
                            skippedGiantOrInvalidCount++;
                            continue;
                        }

                        ReservePolygonAndCenter(cleaned, centroid, 4.0f, reservedAreas, occupiedFootprints);
                        Mesh pierMesh = BuildExtrudedPolygonMesh(
                            cleaned,
                            bottomY: BayWaterY - PierBottomBelowBayWater,
                            topY: BayWaterY + PierTopAboveBayWater,
                            visibleBaseY: BayWaterY,
                            out bool usedFallback);
                        if (usedFallback)
                        {
                            earClipFallbacksCount++;
                            continue;
                        }

                        if (pierMesh != null)
                        {
                            ctx.AddMesh(pierMesh, ctx.Mats.BuildingConcrete, "GeoPier", withCollider: true);
                            piersExtruded++;
                        }
                        continue;
                    }

                    // Real 3D Building
                    if (ctx.Coast.IsPointInBayWater(centroid.x, centroid.y, inwardLandMarginMeters: 0f))
                    {
                        skippedGiantOrInvalidCount++;
                        continue;
                    }

                    if (!RecessOrValidatePolygonAgainstRoads(
                        cleaned,
                        ctx.SpatialIndex,
                        isIconicLandmark: false,
                        out Vector2[] finalPoly,
                        out bool wasRecessed))
                    {
                        skippedGiantOrInvalidCount++;
                        continue;
                    }

                    if (ctx.SpatialIndex.DoesAnyRoadPassInsidePolygon(finalPoly))
                    {
                        skippedGiantOrInvalidCount++;
                        continue;
                    }

                    if (wasRecessed)
                    {
                        recessedPolygonsCount++;
                    }

                    ComputeCentroidAndBounds(finalPoly, out centroid, out minTerY, out maxTerY, ctx);
                    int featureHash = ComputeStableHash(featureId, centroid);
                    float buildingHeight = ComputeScaledBuildingHeight(props, centroid, historicTag, featureHash);
                    Material buildingMat = ResolveBuildingMaterial(ctx.Mats, props, buildingHeight, featureHash);

                    float bottomY = minTerY - FoundationDepthBelowMinTerrain;
                    float topY = maxTerY + buildingHeight;
                    Mesh bldMesh = BuildExtrudedPolygonMesh(
                        finalPoly,
                        bottomY: bottomY,
                        topY: topY,
                        visibleBaseY: maxTerY,
                        out bool bldFallback);

                    if (bldFallback || bldMesh == null)
                    {
                        earClipFallbacksCount++;
                        if (bldMesh != null) UnityEngine.Object.DestroyImmediate(bldMesh);
                        continue;
                    }

                    ReservePolygonAndCenter(finalPoly, centroid, 6.0f, reservedAreas, occupiedFootprints);
                    ctx.AddMesh(bldMesh, buildingMat, "GeoBuilding", withCollider: true);
                    ctx.RealBuildingPolygons.Add(finalPoly);
                    realBuildingsExtruded++;
                    ctx.BuildingAndLandmarkCount++;

                    if (GetProp(props, "building") == "church" || GetProp(props, "amenity") == "place_of_worship")
                    {
                        ComputePrincipalAxis(finalPoly, out Vector2 axis, out float extentLong, out float extentShort);
                        Quaternion churchRot = Quaternion.LookRotation(new Vector3(axis.x, 0f, axis.y), Vector3.up);
                        ctx.AddBox(
                            new Vector3(centroid.x, topY + 0.7f, centroid.y),
                            churchRot,
                            new Vector3(Mathf.Min(extentShort * 0.72f, 10f), 1.4f, Mathf.Min(extentLong * 0.80f, 16f)),
                            ctx.Mats.LandmarkTerracotta,
                            "ChurchRoofCrest",
                            withCollider: false);
                    }
                }
            }

            return new GeoBuildingsReport(
                realBuildingsExtruded,
                plazasAndParksPlaced,
                piersExtruded,
                skippedHeroDuplicatesCount,
                recessedPolygonsCount,
                skippedGiantOrInvalidCount,
                earClipFallbacksCount);
        }

        private static bool IsHeroLandmarkByIdOrName(string featureId, JObject props)
        {
            if (featureId == "relation/7647149" ||
                featureId == "relation/8259302" ||
                featureId == "way/60120336" ||
                featureId == "way/37013316" ||
                featureId == "relation/10755449" ||
                featureId == "way/1124468591" ||
                featureId == "way/226831624" ||
                featureId == "way/228856485" ||
                featureId == "relation/15054948" ||
                featureId == "way/60167078" ||
                featureId == "way/151235605" ||
                featureId == "way/36963342" ||
                featureId == "way/37053633" ||
                featureId == "relation/8268983" ||
                featureId == "way/37010124" ||
                featureId == "way/234416014" ||
                featureId == "way/426006622" ||
                featureId == "way/313650777" ||
                featureId == "way/5070203")
            {
                return true;
            }

            string name = (props["name"]?.Value<string>() ?? string.Empty).ToLowerInvariant();
            if (string.IsNullOrEmpty(name)) return false;

            return name.Contains("fortaleza de são miguel")
                || name.Contains("fortaleza de sao miguel")
                || name.Contains("shopping fortaleza")
                || name.Contains("porto de luanda")
                || name.Contains("bungo")
                || name.Contains("banco nacional de angola")
                || name.Contains("correios de angola")
                || name.Contains("soldado desconhecido")
                || name.Contains("comando provincial")
                || name.Contains("sonangol sede")
                || name.Contains("palácio de ferro")
                || name.Contains("palacio de ferro")
                || name.Contains("governo provincial de luanda")
                || name.Contains("coqueiros")
                || name.Contains("assembleia nacional")
                || name.Contains("josina machel")
                || name.Contains("susana machel")
                || name.Contains("agostinho neto")
                || name.Contains("kinaxixi")
                || name.Contains("sagrada fam")
                || name.Contains("heroínas")
                || name.Contains("heroinas")
                || name.Contains("largo da independ")
                || name.Contains("largo 1")
                || name.Contains("cidadela")
                || name.Contains("aeroporto");
        }

        private static bool IsInsideExclusionZone(
            Vector2 centroid,
            Vector2[] poly,
            IReadOnlyList<(Vector2 center, float radius)> exclusions)
        {
            if (exclusions == null || exclusions.Count == 0) return false;
            for (int i = 0; i < exclusions.Count; i++)
            {
                Vector2 c = exclusions[i].center;
                float rSq = exclusions[i].radius * exclusions[i].radius;
                if ((centroid - c).sqrMagnitude <= rSq)
                {
                    return true;
                }
                for (int v = 0; v < poly.Length; v++)
                {
                    if ((poly[v] - c).sqrMagnitude <= rSq)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static GeoFeatureKind ClassifyFeature(string featureId, JObject props)
        {
            string building = GetProp(props, "building");
            string historic = GetProp(props, "historic");
            string tourism = GetProp(props, "tourism");
            string place = GetProp(props, "place");
            string leisure = GetProp(props, "leisure");
            string manMade = GetProp(props, "man_made");
            string landuse = GetProp(props, "landuse");
            string amenity = GetProp(props, "amenity");

            // Fuel stations (including Sonangol - PA Fortaleza with building=yes) are built exclusively by LuandaFuelStationsBuilder
            if (amenity == "fuel")
            {
                return GeoFeatureKind.None;
            }

            if (place == "square" || leisure == "park" || leisure == "pitch" || leisure == "garden")
            {
                return (leisure == "park" || leisure == "pitch" || leisure == "garden")
                    ? GeoFeatureKind.FlatParkOrPitch
                    : GeoFeatureKind.FlatPlaza;
            }

            if (manMade == "pier")
            {
                return GeoFeatureKind.Pier;
            }

            if (building == "collapsed")
            {
                return GeoFeatureKind.None;
            }

            if (building == "construction" && landuse == "military")
            {
                return GeoFeatureKind.None;
            }

            bool isBuildingCandidate =
                !string.IsNullOrEmpty(building) ||
                historic == "fort" || historic == "castle" || historic == "fortress" ||
                tourism == "hotel" || tourism == "hostel" || tourism == "guest_house" ||
                featureId == "relation/10755449";

            if (!isBuildingCandidate)
            {
                return GeoFeatureKind.None;
            }

            // Strict MVP filter: keep ONLY named buildings OR >= 4 levels OR >= 12m height; discard small unnamed boxes
            bool hasName = !string.IsNullOrWhiteSpace(props["name"]?.Value<string>());
            bool hasMinLevels = TryParseFloatTag(GetProp(props, "building:levels"), out float levelsVal) && levelsVal >= 4f;
            bool hasMinHeight = TryParseFloatTag(GetProp(props, "height"), out float heightVal) && heightVal >= 12f;
            if (!hasName && !hasMinLevels && !hasMinHeight)
            {
                return GeoFeatureKind.None;
            }

            return GeoFeatureKind.RealBuilding;
        }

        private static float ComputeScaledBuildingHeight(
            JObject props,
            Vector2 centroid,
            string historicTag,
            int hash)
        {
            if (historicTag == "fort" || historicTag == "castle" || historicTag == "fortress")
            {
                return 8.5f;
            }

            if (TryParseFloatTag(GetProp(props, "height"), out float rawMeters) && rawMeters > 0.5f)
            {
                return Mathf.Clamp(rawMeters * BuildingHeightScale, 6f, 48f);
            }

            if (TryParseFloatTag(GetProp(props, "building:levels"), out float levels) && levels > 0.2f)
            {
                return Mathf.Clamp(levels * 3.4f * BuildingHeightScale, 6f, 48f);
            }

            string bld = GetProp(props, "building");
            string office = GetProp(props, "office");
            string amenity = GetProp(props, "amenity");
            string tourism = GetProp(props, "tourism");

            if (bld == "office" || bld == "commercial" || !string.IsNullOrEmpty(office) ||
                amenity == "bank" || tourism == "hotel" || tourism == "hostel")
            {
                return 14f + (Mathf.Abs(hash) % 9);
            }

            if (bld == "government" || bld == "public" || amenity == "townhall" ||
                amenity == "courthouse" || amenity == "police")
            {
                return 11f + (Mathf.Abs(hash) % 6);
            }

            if (bld == "church" || amenity == "place_of_worship")
            {
                return 9f + (Mathf.Abs(hash) % 4);
            }

            if (bld == "industrial" || bld == "warehouse" || amenity == "marketplace" || bld == "retail")
            {
                return 6f + (Mathf.Abs(hash) % 4);
            }

            if (LuandaCoastlineAndHorizonBuilder.MainlandSignedLandDistance(centroid.x, centroid.y) < 12f)
            {
                return 6f + (Mathf.Abs(hash) % 4);
            }

            return 7f + (Mathf.Abs(hash) % 6);
        }

        private static Material ResolveBuildingMaterial(
            LuandaGeoJsonRoadImporter.MaterialsBundle mats,
            JObject props,
            float heightMeters,
            int hash)
        {
            string bld = GetProp(props, "building");
            string historic = GetProp(props, "historic");
            string office = GetProp(props, "office");
            string amenity = GetProp(props, "amenity");
            string name = (props["name"]?.Value<string>() ?? string.Empty).ToLowerInvariant();

            if (historic == "fort" || historic == "castle" || historic == "fortress")
            {
                return mats.BuildingWarm;
            }

            if (bld == "church" || amenity == "place_of_worship")
            {
                return mats.BodyWhite;
            }

            bool isInstitutionalOrColonial =
                bld == "government" || bld == "public" || bld == "courthouse" ||
                office == "government" || amenity == "townhall" || amenity == "courthouse" ||
                name.Contains("palácio da justiça");

            if (isInstitutionalOrColonial)
            {
                return mats.BuildingWarm;
            }

            bool hasTenOrMoreLevels = TryParseFloatTag(GetProp(props, "building:levels"), out float lv) && lv >= 10f;
            bool isModernGlassTower =
                hasTenOrMoreLevels ||
                heightMeters >= 24f ||
                bld == "office" ||
                !string.IsNullOrEmpty(office) ||
                amenity == "bank";

            if (isModernGlassTower && mats.GlassTower != null)
            {
                return mats.GlassTower;
            }

            if (bld == "industrial" || bld == "warehouse" || bld == "garages" || amenity == "marketplace")
            {
                return mats.BuildingConcrete;
            }

            return (Mathf.Abs(hash) % 3 == 0) ? mats.BuildingConcrete : mats.BuildingWarm;
        }

        private static bool RecessOrValidatePolygonAgainstRoads(
            Vector2[] ringCCW,
            LuandaUrbanSceneryKitBuilder.RoadSpatialIndex spatialIndex,
            bool isIconicLandmark,
            out Vector2[] resultPoly,
            out bool wasRecessed)
        {
            wasRecessed = false;
            float origArea = Mathf.Abs(SignedArea2D(ringCCW));

            // 1. Fast path: already completely clear of all roads without any vertex distortion
            if (!spatialIndex.DoesPolygonCrossRoadCenterline(ringCCW) &&
                spatialIndex.IsPolygonClearOfRoads(ringCCW, requiredEdgeMargin: 0.20f))
            {
                resultPoly = ringCCW;
                return true;
            }

            // 2. Uniform shrink toward centroid (preserves exact shape and prevents concave self-intersections!)
            Vector2 centroid = ComputeSimpleCentroid(ringCCW);
            float[] shrinkFactors = isIconicLandmark
                ? new[] { 0.88f, 0.78f, 0.68f, 0.58f }
                : new[] { 0.85f, 0.72f };

            for (int f = 0; f < shrinkFactors.Length; f++)
            {
                float s = shrinkFactors[f];
                var scaled = new Vector2[ringCCW.Length];
                for (int i = 0; i < ringCCW.Length; i++)
                {
                    scaled[i] = Vector2.Lerp(centroid, ringCCW[i], s);
                }

                if (!spatialIndex.DoesPolygonCrossRoadCenterline(scaled) &&
                    spatialIndex.IsPolygonClearOfRoads(scaled, requiredEdgeMargin: 0.15f))
                {
                    Vector2[] cleanedScaled = CleanRing2D(scaled, out float areaScaled);
                    if (cleanedScaled != null && Mathf.Abs(areaScaled) >= MinPolygonAreaWorldM2)
                    {
                        wasRecessed = true;
                        resultPoly = cleanedScaled;
                        return true;
                    }
                }
            }

            // 3. For iconic landmarks only, try nudging the shrunk footprint away from the encroaching avenue
            if (isIconicLandmark)
            {
                spatialIndex.ComputePointClearanceAndPush(centroid.x, centroid.y, out Vector2 pushDir);
                if (pushDir.sqrMagnitude < 0.001f) pushDir = Vector2.right;

                for (float offset = 2.0f; offset <= 12.0f; offset += 2.0f)
                {
                    for (int sign = 1; sign >= -1; sign -= 2)
                    {
                        Vector2 shift = pushDir * (offset * sign);
                        var shifted = new Vector2[ringCCW.Length];
                        for (int i = 0; i < ringCCW.Length; i++)
                        {
                            shifted[i] = Vector2.Lerp(centroid, ringCCW[i], 0.75f) + shift;
                        }

                        if (!spatialIndex.DoesPolygonCrossRoadCenterline(shifted) &&
                            spatialIndex.IsPolygonClearOfRoads(shifted, requiredEdgeMargin: 0.15f))
                        {
                            Vector2[] cleanedShifted = CleanRing2D(shifted, out float areaShifted);
                            if (cleanedShifted != null && Mathf.Abs(areaShifted) >= origArea * 0.25f)
                            {
                                wasRecessed = true;
                                resultPoly = cleanedShifted;
                                return true;
                            }
                        }
                    }
                }
            }

            resultPoly = null;
            return false;
        }

        private static void ReservePolygonAndCenter(
            Vector2[] poly,
            Vector2 centroid,
            float marginMeters,
            List<(Vector2 center, float radius)> reservedAreas,
            List<OccupiedFootprintBounds> occupiedFootprints)
        {
            float maxRadius = 0f;
            for (int i = 0; i < poly.Length; i++)
            {
                float d = Vector2.Distance(centroid, poly[i]);
                if (d > maxRadius) maxRadius = d;
            }
            reservedAreas?.Add((centroid, Mathf.Min(maxRadius + marginMeters, 45f)));
            occupiedFootprints?.Add(new OccupiedFootprintBounds(poly, marginMeters));
        }

        private static Mesh BuildExtrudedPolygonMesh(
            Vector2[] polyCCW,
            float bottomY,
            float topY,
            float visibleBaseY,
            out bool usedFallback)
        {
            usedFallback = false;
            int n = polyCCW.Length;
            List<int> roofTris = TriangulatePolygonCCW(polyCCW, out usedFallback);
            if (usedFallback || roofTris.Count < 3)
            {
                return null;
            }

            var verts = new List<Vector3>(n + n * 4);
            var norms = new List<Vector3>(n + n * 4);
            var uvs = new List<Vector2>(n + n * 4);
            var tris = new List<int>(roofTris.Count + n * 6);

            for (int i = 0; i < n; i++)
            {
                Vector2 p = polyCCW[i];
                verts.Add(new Vector3(p.x, topY, p.y));
                norms.Add(Vector3.up);
                uvs.Add(new Vector2(0.15f + (p.x * 0.01f - Mathf.Floor(p.x * 0.01f)) * 0.7f, 0.94f));
            }
            for (int t = 0; t + 2 < roofTris.Count; t += 3)
            {
                tris.Add(roofTris[t]);
                tris.Add(roofTris[t + 2]);
                tris.Add(roofTris[t + 1]);
            }

            float vBot = Mathf.Max(0f, (bottomY - visibleBaseY) / 14.0f);
            float vTop = Mathf.Max(vBot + 0.25f, (topY - visibleBaseY) / 14.0f);
            float perimeterCursor = 0f;

            for (int i = 0; i < n; i++)
            {
                Vector2 a = polyCCW[i];
                Vector2 b = polyCCW[(i + 1) % n];
                Vector2 ab = b - a;
                float edgeLen = ab.magnitude;
                if (edgeLen < 0.02f) continue;

                Vector3 outNorm = new Vector3(ab.y / edgeLen, 0f, -ab.x / edgeLen);
                int vIdx = verts.Count;

                verts.Add(new Vector3(a.x, bottomY, a.y));
                verts.Add(new Vector3(a.x, topY, a.y));
                verts.Add(new Vector3(b.x, topY, b.y));
                verts.Add(new Vector3(b.x, bottomY, b.y));

                for (int k = 0; k < 4; k++) norms.Add(outNorm);

                float u0 = perimeterCursor / 12.0f;
                float u1 = (perimeterCursor + edgeLen) / 12.0f;
                perimeterCursor += edgeLen;

                uvs.Add(new Vector2(u0, vBot));
                uvs.Add(new Vector2(u0, vTop));
                uvs.Add(new Vector2(u1, vTop));
                uvs.Add(new Vector2(u1, vBot));

                tris.Add(vIdx);
                tris.Add(vIdx + 1);
                tris.Add(vIdx + 2);
                tris.Add(vIdx);
                tris.Add(vIdx + 2);
                tris.Add(vIdx + 3);
            }

            var mesh = new Mesh
            {
                name = "GeoBuilding_Mesh",
                indexFormat = verts.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16
            };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh BuildFlatDrapedPolygonMesh(
            Vector2[] polyCCW,
            float flatY,
            out bool usedFallback)
        {
            usedFallback = false;
            int n = polyCCW.Length;
            List<int> rawTris = TriangulatePolygonCCW(polyCCW, out usedFallback);
            if (usedFallback || rawTris.Count < 3) return null;

            var verts = new Vector3[n];
            var norms = new Vector3[n];
            var uvs = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                Vector2 p = polyCCW[i];
                verts[i] = new Vector3(p.x, flatY, p.y);
                norms[i] = Vector3.up;
                uvs[i] = new Vector2(p.x * 0.05f, p.y * 0.05f);
            }

            var cwTris = new int[rawTris.Count];
            for (int t = 0; t + 2 < rawTris.Count; t += 3)
            {
                cwTris[t] = rawTris[t];
                cwTris[t + 1] = rawTris[t + 2];
                cwTris[t + 2] = rawTris[t + 1];
            }

            var mesh = new Mesh { name = "GeoFlatSurface_Mesh" };
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.triangles = cwTris;
            mesh.RecalculateBounds();
            return mesh;
        }

        private static List<int> TriangulatePolygonCCW(Vector2[] polyCCW, out bool usedFallback)
        {
            usedFallback = false;
            int n = polyCCW.Length;
            var result = new List<int>(Mathf.Max(3, (n - 2) * 3));
            if (n < 3) return result;
            if (n == 3)
            {
                result.Add(0);
                result.Add(1);
                result.Add(2);
                return result;
            }

            var remaining = new List<int>(n);
            for (int i = 0; i < n; i++) remaining.Add(i);

            int maxIterations = n * n + 16;
            int iterations = 0;

            while (remaining.Count > 3 && iterations++ < maxIterations)
            {
                bool clipped = false;
                int m = remaining.Count;

                for (int k = 0; k < m; k++)
                {
                    int iPrev = remaining[(k - 1 + m) % m];
                    int iCurr = remaining[k];
                    int iNext = remaining[(k + 1) % m];

                    Vector2 a = polyCCW[iPrev];
                    Vector2 b = polyCCW[iCurr];
                    Vector2 c = polyCCW[iNext];

                    if (Cross2D(b - a, c - b) <= 1e-5f)
                    {
                        continue;
                    }

                    bool containsPoint = false;
                    for (int j = 0; j < m; j++)
                    {
                        int idx = remaining[j];
                        if (idx == iPrev || idx == iCurr || idx == iNext) continue;

                        Vector2 p = polyCCW[idx];
                        if ((p - a).sqrMagnitude < 1e-6f || (p - b).sqrMagnitude < 1e-6f || (p - c).sqrMagnitude < 1e-6f)
                        {
                            continue;
                        }

                        if (PointInTriangleInclusive(p, a, b, c))
                        {
                            containsPoint = true;
                            break;
                        }
                    }

                    if (!containsPoint)
                    {
                        result.Add(iPrev);
                        result.Add(iCurr);
                        result.Add(iNext);
                        remaining.RemoveAt(k);
                        clipped = true;
                        break;
                    }
                }

                if (!clipped)
                {
                    // Never emit a broken triangle fan that can shoot outside concave polygons!
                    usedFallback = true;
                    result.Clear();
                    return result;
                }
            }

            if (remaining.Count == 3)
            {
                result.Add(remaining[0]);
                result.Add(remaining[1]);
                result.Add(remaining[2]);
            }

            return result;
        }

        private static Vector2[] ProjectRing(
            JArray ring,
            double originLon,
            double originLat,
            double cosLat0,
            float worldScale)
        {
            var pts = new Vector2[ring.Count];
            int count = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                if (!(ring[i] is JArray c) || c.Count < 2) continue;
                double lon = c[0].Value<double>();
                double lat = c[1].Value<double>();
                float x = (float)((lon - originLon) * MetersPerDegreeLat * cosLat0 * worldScale);
                float z = (float)((lat - originLat) * MetersPerDegreeLat * worldScale);
                pts[count++] = new Vector2(x, z);
            }

            if (count < pts.Length)
            {
                Array.Resize(ref pts, count);
            }
            return pts;
        }

        private static Vector2[] CleanRing2D(Vector2[] raw, out float signedArea)
        {
            signedArea = 0f;
            if (raw == null || raw.Length < 3) return null;

            var dedup = new List<Vector2>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                if (dedup.Count == 0 || (raw[i] - dedup[dedup.Count - 1]).sqrMagnitude >= 0.12f * 0.12f)
                {
                    dedup.Add(raw[i]);
                }
            }

            if (dedup.Count >= 2 && (dedup[dedup.Count - 1] - dedup[0]).sqrMagnitude < 0.12f * 0.12f)
            {
                dedup.RemoveAt(dedup.Count - 1);
            }

            if (dedup.Count < 3) return null;

            var simplified = new List<Vector2>(dedup.Count);
            for (int i = 0; i < dedup.Count; i++)
            {
                Vector2 prev = dedup[(i - 1 + dedup.Count) % dedup.Count];
                Vector2 curr = dedup[i];
                Vector2 next = dedup[(i + 1) % dedup.Count];
                Vector2 e1 = curr - prev;
                Vector2 e2 = next - curr;
                float denom = e1.magnitude * e2.magnitude;
                if (denom > 1e-5f && Mathf.Abs(Cross2D(e1, e2)) / denom < 0.005f)
                {
                    continue;
                }
                simplified.Add(curr);
            }

            if (simplified.Count < 3)
            {
                simplified = dedup;
            }

            signedArea = SignedArea2D(simplified);
            if (Mathf.Abs(signedArea) < MinPolygonAreaWorldM2)
            {
                return null;
            }

            if (signedArea < 0f)
            {
                simplified.Reverse();
                signedArea = -signedArea;
            }

            return simplified.ToArray();
        }

        private static void ComputeCentroidAndBounds(
            Vector2[] poly,
            out Vector2 centroid,
            out float minTerrainY,
            out float maxTerrainY,
            LuandaUrbanSceneryKitBuilder.SceneryBatchContext ctx)
        {
            centroid = ComputeSimpleCentroid(poly);
            minTerrainY = ctx.SampleTerrainY(centroid.x, centroid.y);
            maxTerrainY = minTerrainY;

            for (int i = 0; i < poly.Length; i++)
            {
                float y = ctx.SampleTerrainY(poly[i].x, poly[i].y);
                if (y < minTerrainY) minTerrainY = y;
                if (y > maxTerrainY) maxTerrainY = y;
            }
        }

        private static Vector2 ComputeSimpleCentroid(Vector2[] poly)
        {
            Vector2 sum = Vector2.zero;
            for (int i = 0; i < poly.Length; i++) sum += poly[i];
            return poly.Length > 0 ? sum / poly.Length : Vector2.zero;
        }

        private static void ComputePrincipalAxis(
            Vector2[] poly,
            out Vector2 axisLong,
            out float extentLong,
            out float extentShort)
        {
            float bestLenSq = 0f;
            axisLong = Vector2.right;
            for (int i = 0; i < poly.Length; i++)
            {
                Vector2 d = poly[(i + 1) % poly.Length] - poly[i];
                float lSq = d.sqrMagnitude;
                if (lSq > bestLenSq)
                {
                    bestLenSq = lSq;
                    axisLong = d.normalized;
                }
            }

            Vector2 axisPerp = new Vector2(-axisLong.y, axisLong.x);
            float minL = float.MaxValue, maxL = float.MinValue;
            float minS = float.MaxValue, maxS = float.MinValue;
            for (int i = 0; i < poly.Length; i++)
            {
                float pl = Vector2.Dot(poly[i], axisLong);
                float ps = Vector2.Dot(poly[i], axisPerp);
                if (pl < minL) minL = pl;
                if (pl > maxL) maxL = pl;
                if (ps < minS) minS = ps;
                if (ps > maxS) maxS = ps;
            }

            extentLong = Mathf.Max(2f, maxL - minL);
            extentShort = Mathf.Max(2f, maxS - minS);
        }

        private static float SignedArea2D(IReadOnlyList<Vector2> poly)
        {
            float sum = 0f;
            for (int i = 0; i < poly.Count; i++)
            {
                Vector2 a = poly[i];
                Vector2 b = poly[(i + 1) % poly.Count];
                sum += (a.x * b.y) - (b.x * a.y);
            }
            return sum * 0.5f;
        }

        private static float Cross2D(Vector2 u, Vector2 v)
        {
            return (u.x * v.y) - (u.y * v.x);
        }

        private static bool PointInTriangleInclusive(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            return Cross2D(b - a, p - a) >= -1e-5f
                && Cross2D(c - b, p - b) >= -1e-5f
                && Cross2D(a - c, p - c) >= -1e-5f;
        }

        private static string GetProp(JObject props, string key)
        {
            string val = props[key]?.Value<string>();
            return string.IsNullOrWhiteSpace(val) ? string.Empty : val.Trim().ToLowerInvariant();
        }

        private static bool TryParseFloatTag(string raw, out float value)
        {
            value = 0f;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            var sb = new StringBuilder(raw.Length);
            bool seenDigit = false;
            bool seenDot = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (char.IsDigit(ch))
                {
                    sb.Append(ch);
                    seenDigit = true;
                }
                else if ((ch == '.' || ch == ',') && !seenDot)
                {
                    sb.Append('.');
                    seenDot = true;
                }
                else if (seenDigit)
                {
                    break;
                }
            }

            return seenDigit && float.TryParse(sb.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static int ComputeStableHash(string id, Vector2 centroid)
        {
            unchecked
            {
                int h = 17;
                if (!string.IsNullOrEmpty(id))
                {
                    for (int i = 0; i < id.Length; i++) h = (h * 31) ^ id[i];
                }
                h = (h * 397) ^ Mathf.RoundToInt(centroid.x * 10f);
                h = (h * 397) ^ Mathf.RoundToInt(centroid.y * 10f);
                return h;
            }
        }

        private static string ResolveProjectPath(string assetPath)
        {
            if (Path.IsPathRooted(assetPath)) return assetPath;
            string root = Directory.GetParent(Application.dataPath)?.FullName ?? string.Empty;
            return Path.Combine(root, assetPath.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}