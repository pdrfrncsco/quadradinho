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
    /// via ear-clipping with automatic road recessing and anchored downhill foundations (<c>-3.5m</c>),
    /// assigns height/material typologies compatible with URP High and Low_Legacy, and decorates iconic landmarks.
    /// </summary>
    internal static class LuandaBuildingsGeoJsonBuilder
    {
        public const string DefaultBuildingsGeoJsonPath = "Assets/_Project/Data/Maps/luanda_buildings.geojson";

        private const double MetersPerDegreeLat = 111320.0;
        private const float BuildingHeightScale = 0.55f;
        private const float MaxCampusBuildingAreaRealM2 = 15000f;
        private const float MinPolygonAreaWorldM2 = 2.0f;
        private const float FoundationDepthBelowMinTerrain = 3.5f;
        private const float FlatSurfaceOffsetMeters = 0.04f;
        private const float PierTopAboveBayWater = 1.20f;
        private const float PierBottomBelowBayWater = 1.20f;
        private const float MinRecessClearanceMeters = 0.65f;
        private const float BayWaterY = LuandaGeoJsonRoadImporter.BayWaterElevationY;

        internal struct GeoBuildingsReport
        {
            public int RealBuildingsExtruded;
            public int PlazasAndParksPlaced;
            public int PiersExtruded;
            public int LandmarkDetailsPlaced;
            public int RecessedPolygonsCount;
            public int SkippedGiantOrInvalidCount;
            public int EarClipFallbacksCount;
            public bool BuiltAssembleiaNacional;
            public bool BuiltLargoIndependencia;
            public bool BuiltSagradaFamilia;
            public bool BuiltBna;
            public bool BuiltFortalezaSaoMiguel;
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
            string geoJsonAssetPath = DefaultBuildingsGeoJsonPath)
        {
            var report = default(GeoBuildingsReport);
            string fullPath = ResolveProjectPath(geoJsonAssetPath);
            if (!File.Exists(fullPath))
            {
                Debug.LogWarning($"[Quadradinho] Ficheiro de edifícios GeoJSON não encontrado em '{geoJsonAssetPath}'. A usar apenas blockout genérico.");
                return report;
            }

            string rawJson = File.ReadAllText(fullPath, Encoding.UTF8);
            JObject root = JObject.Parse(rawJson);
            var features = root["features"] as JArray;
            if (features == null || features.Count == 0)
            {
                return report;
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

                IconicLandmarkKind landmarkKind = DetectIconicLandmark(featureId, props);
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

                bool landmarkDetailAddedForFeature = false;

                for (int pIdx = 0; pIdx < polygons.Count; pIdx++)
                {
                    JArray outerRing = polygons[pIdx][0] as JArray;
                    if (outerRing == null || outerRing.Count < 3) continue;

                    Vector2[] rawProjected = ProjectRing(outerRing, originLon, originLat, cosLat0, worldScale);
                    Vector2[] cleaned = CleanRing2D(rawProjected, out float signedArea);
                    if (cleaned == null || cleaned.Length < 3)
                    {
                        report.SkippedGiantOrInvalidCount++;
                        continue;
                    }

                    float worldArea = Mathf.Abs(signedArea);
                    float realAreaM2 = worldArea / scaleSq;

                    // Drop huge unsubdivided campus/compound polygons except historic fortifications
                    string historicTag = GetProp(props, "historic");
                    bool isFort = historicTag == "fort" || historicTag == "castle" || historicTag == "fortress" ||
                                  landmarkKind == IconicLandmarkKind.FortalezaSaoMiguel;
                    if (kind == GeoFeatureKind.RealBuilding && !isFort && realAreaM2 > MaxCampusBuildingAreaRealM2)
                    {
                        report.SkippedGiantOrInvalidCount++;
                        continue;
                    }

                    // Always reserve plazas/parks/buildings against generic blockout with 6m margin
                    ComputeCentroidAndBounds(cleaned, out Vector2 centroid, out float minTerY, out float maxTerY, ctx);

                    if (kind == GeoFeatureKind.FlatPlaza || kind == GeoFeatureKind.FlatParkOrPitch)
                    {
                        // Keep real plazas/parks flat (+0.04m, no collider) and block generic houses inside them (+6m)
                        ReservePolygonAndCenter(cleaned, centroid, 6.0f, reservedAreas, occupiedFootprints);

                        Mesh flatMesh = BuildFlatDrapedPolygonMesh(
                            cleaned, ctx, FlatSurfaceOffsetMeters, out bool usedFallback);
                        if (usedFallback) report.EarClipFallbacksCount++;

                        if (flatMesh != null)
                        {
                            Material mat = kind == GeoFeatureKind.FlatParkOrPitch ? ctx.Mats.FoliageGreen : ctx.Mats.Sidewalk;
                            ctx.AddMesh(flatMesh, mat, kind == GeoFeatureKind.FlatParkOrPitch ? "GeoPark" : "GeoPlaza", withCollider: false);
                            report.PlazasAndParksPlaced++;
                        }

                        if (landmarkKind == IconicLandmarkKind.LargoIndependencia && !landmarkDetailAddedForFeature)
                        {
                            // Prefer placing the monument inside the smaller central island polygon (pIdx == 0) of relation/8259302
                            AddLargoIndependenciaMonument(ctx, centroid, reservedAreas);
                            report.BuiltLargoIndependencia = true;
                            report.LandmarkDetailsPlaced++;
                            landmarkDetailAddedForFeature = true;
                        }
                        continue;
                    }

                    if (kind == GeoFeatureKind.Pier)
                    {
                        if (ctx.SpatialIndex.DoesPolygonCrossRoadCenterline(cleaned))
                        {
                            report.SkippedGiantOrInvalidCount++;
                            continue;
                        }

                        ReservePolygonAndCenter(cleaned, centroid, 4.0f, reservedAreas, occupiedFootprints);
                        Mesh pierMesh = BuildExtrudedPolygonMesh(
                            cleaned,
                            bottomY: BayWaterY - PierBottomBelowBayWater,
                            topY: BayWaterY + PierTopAboveBayWater,
                            visibleBaseY: BayWaterY,
                            out bool usedFallback);
                        if (usedFallback) report.EarClipFallbacksCount++;

                        if (pierMesh != null)
                        {
                            ctx.AddMesh(pierMesh, ctx.Mats.BuildingConcrete, "GeoPier", withCollider: true);
                            report.PiersExtruded++;
                        }
                        continue;
                    }

                    // Real 3D Building: verify dry ground and protect asphalt by discarding road-straddling polys
                    // or receding street-facing edges cleanly out of widened Unity avenues.
                    if (ctx.Coast.IsPointInBayWater(centroid.x, centroid.y, inwardLandMarginMeters: 0f))
                    {
                        report.SkippedGiantOrInvalidCount++;
                        continue;
                    }

                    if (!RecessOrValidatePolygonAgainstRoads(
                        cleaned,
                        ctx.SpatialIndex,
                        out Vector2[] finalPoly,
                        out bool wasRecessed))
                    {
                        report.SkippedGiantOrInvalidCount++;
                        continue;
                    }

                    if (wasRecessed)
                    {
                        report.RecessedPolygonsCount++;
                    }

                    ReservePolygonAndCenter(finalPoly, centroid, 6.0f, reservedAreas, occupiedFootprints);
                    ComputeCentroidAndBounds(finalPoly, out centroid, out minTerY, out maxTerY, ctx);

                    int featureHash = ComputeStableHash(featureId, centroid);
                    float buildingHeight = ComputeScaledBuildingHeight(props, centroid, historicTag, landmarkKind, featureHash);
                    Material buildingMat = ResolveBuildingMaterial(ctx.Mats, props, buildingHeight, landmarkKind, featureHash);

                    float bottomY = minTerY - FoundationDepthBelowMinTerrain;
                    float topY = maxTerY + buildingHeight;
                    Mesh bldMesh = BuildExtrudedPolygonMesh(
                        finalPoly,
                        bottomY: bottomY,
                        topY: topY,
                        visibleBaseY: maxTerY,
                        out bool bldFallback);
                    if (bldFallback) report.EarClipFallbacksCount++;

                    if (bldMesh != null)
                    {
                        ctx.AddMesh(bldMesh, buildingMat, "GeoBuilding", withCollider: true);
                        ctx.RealBuildingPolygons.Add(finalPoly);
                        report.RealBuildingsExtruded++;
                        ctx.BuildingAndLandmarkCount++;
                    }

                    if (!landmarkDetailAddedForFeature && landmarkKind != IconicLandmarkKind.None)
                    {
                        ApplyLandmarkTopperDetails(
                            ctx, landmarkKind, finalPoly, centroid, topY, buildingHeight, reservedAreas, ref report);
                        landmarkDetailAddedForFeature = true;
                    }
                    else if (GetProp(props, "building") == "church" || GetProp(props, "amenity") == "place_of_worship")
                    {
                        // Add modest distinct pitched roof crest for non-Sagrada-Família churches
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

            return report;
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

            // Skip site/construction shell around Fortaleza (relation/10755449 is the real fort wall polygon)
            if (building == "construction" && landuse == "military")
            {
                return GeoFeatureKind.None;
            }

            if (!string.IsNullOrEmpty(building))
            {
                return GeoFeatureKind.RealBuilding;
            }

            if (historic == "fort" || historic == "castle" || historic == "fortress")
            {
                return GeoFeatureKind.RealBuilding;
            }

            if (tourism == "hotel" || tourism == "hostel" || tourism == "guest_house")
            {
                return GeoFeatureKind.RealBuilding;
            }

            if (featureId == "relation/10755449")
            {
                return GeoFeatureKind.RealBuilding;
            }

            return GeoFeatureKind.None;
        }

        private static IconicLandmarkKind DetectIconicLandmark(string featureId, JObject props)
        {
            string name = (props["name"]?.Value<string>() ?? string.Empty).ToLowerInvariant();
            if (featureId == "relation/7647149" || name.Contains("assembleia nacional"))
            {
                return IconicLandmarkKind.AssembleiaNacional;
            }
            if (featureId == "relation/8259302" || name.Contains("largo da independ"))
            {
                return IconicLandmarkKind.LargoIndependencia;
            }
            if (featureId == "way/60120336" || name.Contains("sagrada fam"))
            {
                return IconicLandmarkKind.SagradaFamilia;
            }
            if (featureId == "way/37013316" || name.Contains("banco nacional de angola"))
            {
                return IconicLandmarkKind.BancoNacionalAngola;
            }
            if (featureId == "relation/10755449" || GetProp(props, "historic") == "castle" || name.Contains("fortaleza de são miguel"))
            {
                return IconicLandmarkKind.FortalezaSaoMiguel;
            }
            return IconicLandmarkKind.None;
        }

        private static float ComputeScaledBuildingHeight(
            JObject props,
            Vector2 centroid,
            string historicTag,
            IconicLandmarkKind landmarkKind,
            int hash)
        {
            if (landmarkKind == IconicLandmarkKind.FortalezaSaoMiguel ||
                historicTag == "fort" || historicTag == "castle" || historicTag == "fortress")
            {
                return 7.2f;
            }

            if (TryParseFloatTag(GetProp(props, "height"), out float rawMeters) && rawMeters > 0.5f)
            {
                return Mathf.Clamp(rawMeters * BuildingHeightScale, 5f, 48f);
            }

            if (TryParseFloatTag(GetProp(props, "building:levels"), out float levels) && levels > 0.2f)
            {
                return Mathf.Clamp(levels * 3.4f * BuildingHeightScale, 5f, 48f);
            }

            if (landmarkKind == IconicLandmarkKind.AssembleiaNacional) return 14f;
            if (landmarkKind == IconicLandmarkKind.BancoNacionalAngola) return 12.5f;
            if (landmarkKind == IconicLandmarkKind.SagradaFamilia) return 10.5f;

            string bld = GetProp(props, "building");
            string office = GetProp(props, "office");
            string amenity = GetProp(props, "amenity");
            string tourism = GetProp(props, "tourism");

            if (bld == "office" || bld == "commercial" || !string.IsNullOrEmpty(office) ||
                amenity == "bank" || tourism == "hotel" || tourism == "hostel")
            {
                return 14f + (Mathf.Abs(hash) % 9); // 14..22 m
            }

            if (bld == "government" || bld == "public" || amenity == "townhall" ||
                amenity == "courthouse" || amenity == "police")
            {
                return 10f + (Mathf.Abs(hash) % 6); // 10..15 m
            }

            if (bld == "church" || amenity == "place_of_worship")
            {
                return 9f + (Mathf.Abs(hash) % 4); // 9..12 m
            }

            if (bld == "industrial" || bld == "warehouse" || amenity == "marketplace" || bld == "retail")
            {
                return 6f + (Mathf.Abs(hash) % 4); // 6..9 m
            }

            if (LuandaCoastlineAndHorizonBuilder.MainlandSignedLandDistance(centroid.x, centroid.y) < 12f)
            {
                return 6f + (Mathf.Abs(hash) % 4); // Lower coastal typology on Ilha de Luanda
            }

            return 7f + (Mathf.Abs(hash) % 6); // 7..12 m residential / house / default
        }

        private static Material ResolveBuildingMaterial(
            LuandaGeoJsonRoadImporter.MaterialsBundle mats,
            JObject props,
            float heightMeters,
            IconicLandmarkKind landmarkKind,
            int hash)
        {
            string bld = GetProp(props, "building");
            string historic = GetProp(props, "historic");
            string office = GetProp(props, "office");
            string amenity = GetProp(props, "amenity");
            string name = (props["name"]?.Value<string>() ?? string.Empty).ToLowerInvariant();

            if (landmarkKind == IconicLandmarkKind.FortalezaSaoMiguel ||
                historic == "fort" || historic == "castle" || historic == "fortress")
            {
                return mats.BuildingWarm;
            }

            if (landmarkKind == IconicLandmarkKind.SagradaFamilia ||
                bld == "church" || amenity == "place_of_worship")
            {
                return mats.BodyWhite;
            }

            bool isInstitutionalOrColonial =
                landmarkKind == IconicLandmarkKind.BancoNacionalAngola ||
                landmarkKind == IconicLandmarkKind.AssembleiaNacional ||
                bld == "government" || bld == "public" || bld == "courthouse" ||
                office == "government" || amenity == "townhall" || amenity == "courthouse" ||
                name.Contains("governo provincial") || name.Contains("palácio da justiça");

            if (isInstitutionalOrColonial)
            {
                return (landmarkKind == IconicLandmarkKind.BancoNacionalAngola ||
                        name.Contains("gpl") || name.Contains("governo provincial"))
                    ? mats.LandmarkTerracotta
                    : mats.BuildingWarm;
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

        private static void ApplyLandmarkTopperDetails(
            LuandaUrbanSceneryKitBuilder.SceneryBatchContext ctx,
            IconicLandmarkKind kind,
            Vector2[] poly,
            Vector2 centroid,
            float roofY,
            float buildingHeight,
            List<(Vector2 center, float radius)> reservedAreas,
            ref GeoBuildingsReport report)
        {
            switch (kind)
            {
                case IconicLandmarkKind.AssembleiaNacional:
                    // Silver-grey stepped drum & dome resting directly on Assembleia Nacional's roof
                    ctx.AddBox(new Vector3(centroid.x, roofY + 0.6f, centroid.y), Quaternion.identity, new Vector3(14f, 1.2f, 14f), ctx.Mats.BodyWhite, "AssembleiaGeoBase", false);
                    ctx.AddBox(new Vector3(centroid.x, roofY + 2.8f, centroid.y), Quaternion.identity, new Vector3(11.2f, 3.2f, 11.2f), ctx.Mats.RivalSilver ?? ctx.Mats.BuildingConcrete, "AssembleiaGeoDrum", false);
                    ctx.AddBox(new Vector3(centroid.x, roofY + 3.0f, centroid.y), Quaternion.identity, new Vector3(11.6f, 1.4f, 11.6f), ctx.Mats.GlassBlue ?? ctx.Mats.PoleMetal, "AssembleiaGeoWindows", false);
                    ctx.AddBox(new Vector3(centroid.x, roofY + 5.6f, centroid.y), Quaternion.Euler(0f, 45f, 0f), new Vector3(8.8f, 2.4f, 8.8f), ctx.Mats.RivalSilver ?? ctx.Mats.PoleMetal, "AssembleiaGeoDome1", false);
                    ctx.AddBox(new Vector3(centroid.x, roofY + 7.4f, centroid.y), Quaternion.Euler(0f, 22.5f, 0f), new Vector3(5.4f, 1.8f, 5.4f), ctx.Mats.PoleMetal, "AssembleiaGeoDome2", false);
                    ctx.AddBox(new Vector3(centroid.x, roofY + 9.0f, centroid.y), Quaternion.identity, new Vector3(1.8f, 1.8f, 1.8f), ctx.Mats.FoliageGold, "AssembleiaGeoFinial", false);
                    report.BuiltAssembleiaNacional = true;
                    report.LandmarkDetailsPlaced++;
                    break;

                case IconicLandmarkKind.BancoNacionalAngola:
                    // White classical portico/colonnade highlighting the Marginal-facing north facade (+Z) & white roof cupola
                    ComputePrincipalAxis(poly, out Vector2 axisBna, out float lenLongBna, out float lenShortBna);
                    Vector2 northNormal = new Vector2(-axisBna.y, axisBna.x);
                    if (northNormal.y < 0f) northNormal = -northNormal;
                    Quaternion bnaRot = Quaternion.LookRotation(new Vector3(northNormal.x, 0f, northNormal.y), Vector3.up);
                    Vector3 bnaCenter = new Vector3(centroid.x, roofY, centroid.y);
                    float facadeOffset = Mathf.Clamp(lenShortBna * 0.42f, 4f, 9f);
                    float wingWidth = Mathf.Clamp(lenLongBna * 0.65f, 12f, 26f);

                    ctx.AddBox(bnaCenter + Vector3.up * 0.5f, bnaRot, new Vector3(wingWidth + 1.5f, 1.0f, facadeOffset * 2f + 1.0f), ctx.Mats.BodyWhite, "BnaGeoCornice", false);
                    for (int c = -3; c <= 3; c++)
                    {
                        Vector3 pierPos = new Vector3(centroid.x, roofY - buildingHeight * 0.5f, centroid.y) + bnaRot * new Vector3(c * (wingWidth * 0.11f), 0f, facadeOffset + 0.55f);
                        if (ctx.SpatialIndex.ComputeNearestEdgeClearance(pierPos.x, pierPos.z) >= 0.25f)
                        {
                            ctx.AddBox(pierPos, bnaRot, new Vector3(0.65f, buildingHeight, 0.65f), ctx.Mats.BodyWhite, "BnaGeoColonnade", false);
                        }
                    }
                    ctx.AddBox(bnaCenter + Vector3.up * 1.6f, bnaRot, new Vector3(wingWidth * 0.85f, 1.4f, Mathf.Max(6f, facadeOffset * 1.4f)), ctx.Mats.DarkTrim, "BnaGeoRoof", false);
                    ctx.AddBox(bnaCenter + Vector3.up * 3.4f, bnaRot, new Vector3(4.8f, 2.8f, 4.8f), ctx.Mats.BodyWhite, "BnaGeoCupola", false);
                    ctx.AddBox(bnaCenter + Vector3.up * 5.3f, bnaRot, new Vector3(2.2f, 1.2f, 2.2f), ctx.Mats.DarkTrim, "BnaGeoLantern", false);
                    report.BuiltBna = true;
                    report.LandmarkDetailsPlaced++;
                    break;

                case IconicLandmarkKind.SagradaFamilia:
                    // White stepped A-frame gable roof & tall detached bell tower on real Igreja Sagrada Família footprint
                    ComputePrincipalAxis(poly, out Vector2 axisChurch, out float cLong, out float cShort);
                    Quaternion churchRot = Quaternion.LookRotation(new Vector3(axisChurch.x, 0f, axisChurch.y), Vector3.up);
                    float roofLen = Mathf.Clamp(cLong * 0.88f, 10f, 22f);
                    float roofWid = Mathf.Clamp(cShort * 0.78f, 7f, 14f);
                    Vector3 chBase = new Vector3(centroid.x, roofY, centroid.y);

                    ctx.AddBox(chBase + Vector3.up * 1.6f, churchRot, new Vector3(roofWid * 0.78f, 3.2f, roofLen), ctx.Mats.BodyWhite, "SagradaGeoArch1", false);
                    ctx.AddBox(chBase + Vector3.up * 4.4f, churchRot, new Vector3(roofWid * 0.48f, 2.8f, roofLen + 0.4f), ctx.Mats.BodyWhite, "SagradaGeoArch2", false);
                    ctx.AddBox(chBase + Vector3.up * 6.8f, churchRot, new Vector3(roofWid * 0.20f, 2.4f, roofLen + 0.8f), ctx.Mats.LandmarkTerracotta, "SagradaGeoArchCrest", false);

                    Vector3 towerCandidate = new Vector3(centroid.x, ctx.SampleTerrainY(centroid.x, centroid.y), centroid.y) +
                                             churchRot * new Vector3(roofWid * 0.5f + 2.8f, 0f, roofLen * 0.28f);
                    if (ctx.SpatialIndex.ComputeNearestEdgeClearance(towerCandidate.x, towerCandidate.z) >= 1.5f)
                    {
                        float towerBaseY = ctx.SampleTerrainY(towerCandidate.x, towerCandidate.z);
                        towerCandidate.y = towerBaseY;
                        ctx.AddBox(towerCandidate + Vector3.up * ((22f - 3.5f) * 0.5f), churchRot, new Vector3(3.4f, 25.5f, 3.4f), ctx.Mats.BodyWhite, "SagradaGeoTower", true);
                        ctx.AddBox(towerCandidate + Vector3.up * 20.2f, churchRot, new Vector3(3.8f, 2.4f, 3.8f), ctx.Mats.PoleMetal, "SagradaGeoBelfry", false);
                        ctx.AddBox(towerCandidate + Vector3.up * 24.4f, churchRot, new Vector3(0.45f, 4.4f, 0.45f), ctx.Mats.FoliageGold, "SagradaGeoCrossV", false);
                        ctx.AddBox(towerCandidate + Vector3.up * 25.2f, churchRot, new Vector3(2.2f, 0.45f, 0.45f), ctx.Mats.FoliageGold, "SagradaGeoCrossH", false);
                    }
                    report.BuiltSagradaFamilia = true;
                    report.LandmarkDetailsPlaced++;
                    break;

                case IconicLandmarkKind.FortalezaSaoMiguel:
                    // Ochre fortress inner museum keep, battlements & Angola/Luanda flag mast directly on Fortaleza polygon
                    ctx.AddBox(new Vector3(centroid.x, roofY + 1.8f, centroid.y), Quaternion.identity, new Vector3(11.5f, 3.6f, 8.5f), ctx.Mats.BodyWhite, "FortalezaGeoKeep", false);
                    ctx.AddBox(new Vector3(centroid.x, roofY + 3.9f, centroid.y), Quaternion.identity, new Vector3(12.2f, 0.9f, 9.2f), ctx.Mats.LandmarkTerracotta, "FortalezaGeoRoof", false);
                    Vector3 mastBase = new Vector3(centroid.x, roofY, centroid.y) + new Vector3(0f, 0f, -6.5f);
                    ctx.AddBox(mastBase + Vector3.up * 7.5f, Quaternion.identity, new Vector3(0.30f, 15.0f, 0.30f), ctx.Mats.PoleMetal, "FortalezaGeoMast", false);
                    ctx.AddBox(mastBase + new Vector3(1.8f, 13.8f, 0f), Quaternion.identity, new Vector3(3.4f, 1.8f, 0.16f), ctx.Mats.LandmarkTerracotta, "FortalezaGeoFlag", false);
                    report.BuiltFortalezaSaoMiguel = true;
                    report.LandmarkDetailsPlaced++;
                    break;
            }
        }

        private static void AddLargoIndependenciaMonument(
            LuandaUrbanSceneryKitBuilder.SceneryBatchContext ctx,
            Vector2 centerXZ,
            List<(Vector2 center, float radius)> reservedAreas)
        {
            if (ctx.SpatialIndex.ComputeNearestEdgeClearance(centerXZ.x, centerXZ.y) < 1.8f)
            {
                return;
            }

            float groundY = ctx.SampleTerrainY(centerXZ.x, centerXZ.y);
            Vector3 c = new Vector3(centerXZ.x, groundY, centerXZ.y);

            // Green circular garden plinth + white obelisk monument inside Largo da Independência (1º de Maio)
            ctx.AddBox(c + Vector3.up * 0.25f, Quaternion.identity, new Vector3(10.8f, 0.6f, 10.8f), ctx.Mats.Sidewalk, "IndepPlinthRim", false);
            ctx.AddBox(c + Vector3.up * 0.55f, Quaternion.Euler(0f, 45f, 0f), new Vector3(9.4f, 0.5f, 9.4f), ctx.Mats.FoliageGreen, "IndepLawn", false);
            ctx.AddBox(c + Vector3.up * 1.9f, Quaternion.identity, new Vector3(4.2f, 2.4f, 4.2f), ctx.Mats.LandmarkTerracotta, "IndepPedestal", true);
            ctx.AddBox(c + Vector3.up * 14.5f, Quaternion.Euler(0f, 45f, 0f), new Vector3(2.2f, 23.0f, 2.2f), ctx.Mats.BodyWhite, "IndepObelisk", true);
            ctx.AddBox(c + Vector3.up * 26.8f, Quaternion.Euler(0f, 45f, 0f), new Vector3(1.2f, 1.8f, 1.2f), ctx.Mats.FoliageGold, "IndepApex", false);
            reservedAreas.Add((centerXZ, 10f));
        }

        private static bool RecessOrValidatePolygonAgainstRoads(
            Vector2[] ringCCW,
            LuandaUrbanSceneryKitBuilder.RoadSpatialIndex spatialIndex,
            out Vector2[] resultPoly,
            out bool wasRecessed)
        {
            wasRecessed = false;
            var pts = new Vector2[ringCCW.Length];
            Array.Copy(ringCCW, pts, ringCCW.Length);

            float origArea = Mathf.Abs(SignedArea2D(pts));

            // Iteratively push any road-encroaching polygon vertex outward onto the sidewalk clearance boundary
            for (int iter = 0; iter < 4; iter++)
            {
                bool changed = false;
                for (int i = 0; i < pts.Length; i++)
                {
                    float clr = spatialIndex.ComputePointClearanceAndPush(pts[i].x, pts[i].y, out Vector2 pushDir);
                    if (clr < MinRecessClearanceMeters)
                    {
                        float needed = MinRecessClearanceMeters - clr;
                        pts[i] += pushDir * needed;
                        wasRecessed = true;
                        changed = true;
                    }
                }
                if (!changed) break;
            }

            // Reject if entire polygon straddles road centerlines or shrunk excessively
            if (spatialIndex.DoesPolygonCrossRoadCenterline(pts))
            {
                resultPoly = null;
                return false;
            }

            // Subdivide any edge midpoint that still grazes inside an asphalt curve and push it outside
            var refined = new List<Vector2>(pts.Length + 8);
            for (int i = 0; i < pts.Length; i++)
            {
                Vector2 a = pts[i];
                Vector2 b = pts[(i + 1) % pts.Length];
                refined.Add(a);

                Vector2 mid = 0.5f * (a + b);
                float midClr = spatialIndex.ComputePointClearanceAndPush(mid.x, mid.y, out Vector2 midPush);
                if (midClr < 0.25f)
                {
                    refined.Add(mid + midPush * (MinRecessClearanceMeters - midClr));
                    wasRecessed = true;
                }
            }

            Vector2[] cleaned = CleanRing2D(refined.ToArray(), out float finalSignedArea);
            if (cleaned == null || cleaned.Length < 3)
            {
                resultPoly = null;
                return false;
            }

            float finalArea = Mathf.Abs(finalSignedArea);
            if (finalArea < MinPolygonAreaWorldM2 || finalArea < origArea * 0.18f)
            {
                resultPoly = null;
                return false;
            }

            // Final strict verification on all vertices and edges (must guarantee 0 asphalt overlaps)
            if (!spatialIndex.IsPolygonClearOfRoads(cleaned, requiredEdgeMargin: 0.05f))
            {
                resultPoly = null;
                return false;
            }

            resultPoly = cleaned;
            return true;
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

            var verts = new List<Vector3>(n + n * 4);
            var norms = new List<Vector3>(n + n * 4);
            var uvs = new List<Vector2>(n + n * 4);
            var tris = new List<int>(roofTris.Count + n * 6);

            // Top cap (in Unity left-handed XZ, reverse CCW winding for upward +Y normal)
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

            // Extruded walls with flat sharp normals & facade atlas UVs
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

                // Outward normal for CCW polygon in XZ plane: rotate +90 CW -> (ab.y, 0, -ab.x)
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
            LuandaUrbanSceneryKitBuilder.SceneryBatchContext ctx,
            float yOffset,
            out bool usedFallback)
        {
            usedFallback = false;
            int n = polyCCW.Length;
            List<int> rawTris = TriangulatePolygonCCW(polyCCW, out usedFallback);
            if (rawTris.Count < 3) return null;

            var verts = new Vector3[n];
            var norms = new Vector3[n];
            var uvs = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                Vector2 p = polyCCW[i];
                float terY = ctx.SampleTerrainY(p.x, p.y);
                verts[i] = new Vector3(p.x, terY + yOffset, p.y);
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
                        continue; // Reflex or collinear vertex in CCW polygon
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
                    // Fallback if self-intersecting GeoJSON polygon prevents pure ear clipping
                    usedFallback = true;
                    break;
                }
            }

            if (remaining.Count == 3)
            {
                result.Add(remaining[0]);
                result.Add(remaining[1]);
                result.Add(remaining[2]);
            }
            else if (remaining.Count > 3)
            {
                int pivot = remaining[0];
                for (int i = 1; i < remaining.Count - 1; i++)
                {
                    result.Add(pivot);
                    result.Add(remaining[i]);
                    result.Add(remaining[i + 1]);
                }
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

            // Remove nearly collinear intermediate vertices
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

            // Enforce CCW winding (signedArea > 0)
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
