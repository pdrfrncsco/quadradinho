using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Quadradinho.Editor
{
    /// <summary>
    /// Builds the 21 dedicated low-poly Iconic Hero Landmarks of Luanda's Núcleo Ouro MVP
    /// as individually selectable, editable static <see cref="GameObject"/> children under
    /// <c>Luanda_HeroLandmarks</c>, anchored at verified real-world GPS coordinates (<= 8.0m max
    /// perpendicular road-clearance adjustment, falling back to 0.85x podium scale rather than
    /// teleporting across neighborhoods) with -4.0m foundations and 25m+ anti-duplication exclusion.
    /// </summary>
    internal static class LuandaHeroLandmarksBuilder
    {
        private const double MetersPerDegreeLat = 111320.0;
        private const float FoundationDepth = 4.0f;
        private const float MaxPerpendicularNudgeMeters = 8.0f;
        private const float MinAntiDuplicationRadiusMeters = 25.0f;

        private const string CraneOrangeMatPath = "Assets/_Project/Materials/Mat_Luanda_CraneOrange.mat";
        private const string PalacioOchreMatPath = "Assets/_Project/Materials/Mat_Luanda_PalacioOchre.mat";
        private const string RedAccentMatPath = "Assets/_Project/Materials/Mat_Luanda_AccentRed.mat";

        internal readonly struct HeroLandmarksReport
        {
            public readonly int BuiltCount;
            public readonly List<string> BuiltNames;

            public HeroLandmarksReport(int builtCount, List<string> builtNames)
            {
                BuiltCount = builtCount;
                BuiltNames = builtNames ?? new List<string>();
            }
        }

        private sealed class ExtraMaterials
        {
            public Material CraneOrange;
            public Material PalacioOchre;
            public Material RedAccent;
        }

        private readonly struct LandmarkSpec
        {
            public readonly string ObjectName;
            public readonly string DisplayName;
            public readonly double Lat;
            public readonly double Lon;
            public readonly float SizeX;
            public readonly float SizeZ;
            public readonly float YawDeg;
            public readonly float ExclusionRadius;
            public readonly bool AllowHarbourWater;
            public readonly bool AlignToNearestRoad;
            public readonly string GeoMatchKeyword;
            public readonly Action<LandmarkMeshCollector, Vector3, Quaternion, float> Builder;

            public LandmarkSpec(
                string objectName,
                string displayName,
                double lat,
                double lon,
                float sizeX,
                float sizeZ,
                float yawDeg,
                float exclusionRadius,
                bool allowHarbourWater,
                bool alignToNearestRoad,
                string geoMatchKeyword,
                Action<LandmarkMeshCollector, Vector3, Quaternion, float> builder)
            {
                ObjectName = objectName;
                DisplayName = displayName;
                Lat = lat;
                Lon = lon;
                SizeX = sizeX;
                SizeZ = sizeZ;
                YawDeg = yawDeg;
                ExclusionRadius = exclusionRadius;
                AllowHarbourWater = allowHarbourWater;
                AlignToNearestRoad = alignToNearestRoad;
                GeoMatchKeyword = geoMatchKeyword;
                Builder = builder;
            }
        }

        /// <summary>
        /// Collects per-landmark parts, converts them into local coordinates relative to the landmark GameObject,
        /// and emits one editable static GameObject (<c>Landmark_*</c>) with a multi-submesh Mesh and MeshCollider.
        /// </summary>
        private sealed class LandmarkMeshCollector
        {
            public readonly LuandaUrbanSceneryKitBuilder.SceneryBatchContext SceneryCtx;
            public readonly Vector3 PivotWorld;
            public readonly Dictionary<Material, List<Mesh>> VisualGroups = new Dictionary<Material, List<Mesh>>();
            public readonly List<Mesh> ColliderParts = new List<Mesh>(16);

            public LandmarkMeshCollector(LuandaUrbanSceneryKitBuilder.SceneryBatchContext sceneryCtx, Vector3 pivotWorld)
            {
                SceneryCtx = sceneryCtx;
                PivotWorld = pivotWorld;
            }

            public void AddBox(
                Vector3 worldCenter,
                Quaternion rotation,
                Vector3 size,
                Material mat,
                string partTag,
                bool withCollider,
                bool mapWallFacade = false,
                float visibleBaseWorldY = 0f)
            {
                if (mat == null) return;
                Vector3 localCenter = worldCenter - PivotWorld;
                float localBaseY = visibleBaseWorldY - PivotWorld.y;
                Mesh box = LuandaUrbanSceneryKitBuilder.CreateOrientedBoxMesh(
                    localCenter, rotation, size, mapWallFacade, localBaseY);

                if (!VisualGroups.TryGetValue(mat, out List<Mesh> list))
                {
                    list = new List<Mesh>(8);
                    VisualGroups[mat] = list;
                }
                list.Add(box);

                if (withCollider)
                {
                    Mesh colBox = LuandaUrbanSceneryKitBuilder.CreateOrientedBoxMesh(
                        localCenter, rotation, size, mapWallFacade: false, visibleBaseWorldY: 0f);
                    ColliderParts.Add(colBox);
                }
            }

            public void AddGroundedBox(
                Vector3 groundCenter,
                Quaternion rot,
                Vector3 sizeAboveGround,
                Material mat,
                string prefix,
                bool withCollider,
                bool mapWallFacade = false)
            {
                float totalH = sizeAboveGround.y + FoundationDepth;
                float centerY = groundCenter.y + (sizeAboveGround.y - FoundationDepth) * 0.5f;
                AddBox(
                    new Vector3(groundCenter.x, centerY, groundCenter.z),
                    rot,
                    new Vector3(sizeAboveGround.x, totalH, sizeAboveGround.z),
                    mat,
                    prefix,
                    withCollider,
                    mapWallFacade,
                    groundCenter.y);
            }

            public void AddGroundedPalmTree(Vector3 worldPos, Quaternion yawRot, float height)
            {
                float terrainY = SceneryCtx.SampleTerrainY(worldPos.x, worldPos.z);
                float bottomY = terrainY - 1.0f;
                float crownTopY = Mathf.Max(terrainY, worldPos.y) + height;
                float trunkH = Mathf.Max(1.5f, crownTopY - bottomY);

                AddBox(
                    new Vector3(worldPos.x, (bottomY + crownTopY) * 0.5f, worldPos.z),
                    yawRot,
                    new Vector3(0.36f, trunkH, 0.36f),
                    SceneryCtx.Mats.TreeTrunk,
                    "LandmarkPalmTrunk",
                    withCollider: false);

                Vector3 crownPos = new Vector3(worldPos.x, crownTopY, worldPos.z);
                for (int i = 0; i < 3; i++)
                {
                    Quaternion frondRot = yawRot * Quaternion.Euler(14f, i * 60f, 0f);
                    AddBox(crownPos + Vector3.up * 0.1f, frondRot, new Vector3(0.75f, 0.22f, 3.8f), SceneryCtx.Mats.FoliageGreen, "LandmarkPalmFrond", false);
                }
                AddBox(crownPos + Vector3.up * 0.5f, yawRot * Quaternion.Euler(0f, 30f, 0f), new Vector3(1.5f, 0.55f, 1.5f), SceneryCtx.Mats.FoliageGreen, "LandmarkPalmCrown", false);
            }

            public GameObject BuildEditableGameObject(Transform parent, string objectName)
            {
                var subMeshes = new List<Mesh>(VisualGroups.Count);
                var subMats = new List<Material>(VisualGroups.Count);

                foreach (KeyValuePair<Material, List<Mesh>> kvp in VisualGroups)
                {
                    if (kvp.Value == null || kvp.Value.Count == 0) continue;
                    var groupCombine = new CombineInstance[kvp.Value.Count];
                    for (int i = 0; i < kvp.Value.Count; i++)
                    {
                        groupCombine[i] = new CombineInstance
                        {
                            mesh = kvp.Value[i],
                            transform = Matrix4x4.identity
                        };
                    }

                    var mergedGroup = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt16 };
                    mergedGroup.CombineMeshes(groupCombine, mergeSubMeshes: true, useMatrices: false);
                    for (int i = 0; i < kvp.Value.Count; i++)
                    {
                        UnityEngine.Object.DestroyImmediate(kvp.Value[i]);
                    }
                    kvp.Value.Clear();

                    subMeshes.Add(mergedGroup);
                    subMats.Add(kvp.Key);
                }

                var finalCombine = new CombineInstance[subMeshes.Count];
                for (int i = 0; i < subMeshes.Count; i++)
                {
                    finalCombine[i] = new CombineInstance
                    {
                        mesh = subMeshes[i],
                        transform = Matrix4x4.identity
                    };
                }

                var visualMesh = new Mesh
                {
                    name = $"{objectName}_Mesh",
                    indexFormat = UnityEngine.Rendering.IndexFormat.UInt16
                };
                visualMesh.CombineMeshes(finalCombine, mergeSubMeshes: false, useMatrices: false);
                visualMesh.RecalculateBounds();

                for (int i = 0; i < subMeshes.Count; i++)
                {
                    UnityEngine.Object.DestroyImmediate(subMeshes[i]);
                }

                AssetDatabase.CreateAsset(visualMesh, $"{LuandaGeoJsonRoadImporter.GeneratedMeshesFolder}/{visualMesh.name}.asset");

                var go = new GameObject(objectName);
                go.transform.SetParent(parent, false);
                go.transform.position = PivotWorld;
                go.transform.rotation = Quaternion.identity;
                go.isStatic = true;

                go.AddComponent<MeshFilter>().sharedMesh = visualMesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = subMats.ToArray();

                if (ColliderParts.Count > 0)
                {
                    var colCombine = new CombineInstance[ColliderParts.Count];
                    for (int i = 0; i < ColliderParts.Count; i++)
                    {
                        colCombine[i] = new CombineInstance
                        {
                            mesh = ColliderParts[i],
                            transform = Matrix4x4.identity
                        };
                    }

                    var colMesh = new Mesh
                    {
                        name = $"{objectName}_Col",
                        indexFormat = UnityEngine.Rendering.IndexFormat.UInt16
                    };
                    colMesh.CombineMeshes(colCombine, mergeSubMeshes: true, useMatrices: false);
                    colMesh.RecalculateBounds();

                    for (int i = 0; i < ColliderParts.Count; i++)
                    {
                        UnityEngine.Object.DestroyImmediate(ColliderParts[i]);
                    }
                    ColliderParts.Clear();

                    AssetDatabase.CreateAsset(colMesh, $"{LuandaGeoJsonRoadImporter.GeneratedMeshesFolder}/{colMesh.name}.asset");
                    var mc = go.AddComponent<MeshCollider>();
                    mc.sharedMesh = colMesh;
                }

                return go;
            }
        }

        public static HeroLandmarksReport BuildAllHeroLandmarks(
            LuandaUrbanSceneryKitBuilder.SceneryBatchContext ctx,
            List<LuandaGeoJsonRoadImporter.RoadFeatureData> roads,
            List<(Vector2 center, float radius)> reservedAreas,
            List<(Vector2 center, float radius)> heroExclusions,
            double originLat,
            double originLon,
            float worldScale)
        {
            ExtraMaterials extra = LoadExtraMaterials();
            double cosLat0 = Math.Cos(originLat * Math.PI / 180.0);

            Vector2 Project(double lat, double lon)
            {
                float x = (float)((lon - originLon) * MetersPerDegreeLat * cosLat0 * worldScale);
                float z = (float)((lat - originLat) * MetersPerDegreeLat * worldScale);
                return new Vector2(x, z);
            }

            List<(string nameLower, Vector2 worldXZ)> geoNamedCentroids = LoadNamedGeoJsonCentroids(
                LuandaBuildingsGeoJsonBuilder.DefaultBuildingsGeoJsonPath, originLon, originLat, cosLat0, worldScale);

            GameObject existingRoot = GameObject.Find("Luanda_HeroLandmarks");
            if (existingRoot != null)
            {
                UnityEngine.Object.DestroyImmediate(existingRoot);
            }
            var heroRoot = new GameObject("Luanda_HeroLandmarks");
            heroRoot.isStatic = true;

            LandmarkSpec[] specs =
            {
                new LandmarkSpec("Landmark_MausoleuAgostinhoNeto", "Memorial Agostinho Neto", -8.82135, 13.21535, 24f, 24f, 0f, 38f, false, false, "agostinho neto",
                    (m, p, r, s) => BuildMausoleuAgostinhoNeto(m, p, r, s)),
                new LandmarkSpec("Landmark_FortalezaSaoMiguel", "Fortaleza de São Miguel", -8.80785, 13.22325, 22f, 22f, -22f, 34f, false, false, "fortaleza de s",
                    (m, p, r, s) => BuildFortalezaSaoMiguel(m, p, r, s, extra)),
                new LandmarkSpec("Landmark_ShoppingFortaleza", "Shopping Fortaleza", -8.80955, 13.22660, 20f, 15f, 0f, 28f, false, true, "shopping fortaleza",
                    (m, p, r, s) => BuildShoppingFortaleza(m, p, r, s)),
                new LandmarkSpec("Landmark_EstadioCoqueiros", "Estádio dos Coqueiros", -8.81425, 13.22595, 38f, 28f, 12f, 44f, false, false, "coqueiros",
                    (m, p, r, s) => BuildEstadioCoqueiros(m, p, r, s)),
                new LandmarkSpec("Landmark_CorreiosDeAngola", "Correios de Angola", -8.81220, 13.23010, 18f, 10f, 0f, 25f, false, true, "correios de angola",
                    (m, p, r, s) => BuildCorreiosDeAngola(m, p, r, s)),
                new LandmarkSpec("Landmark_MemorialSoldadoDesconhecido", "Memorial Soldado Desconhecido", -8.81175, 13.23040, 9.5f, 9.5f, 15f, 25f, false, false, "soldado desconhecido",
                    (m, p, r, s) => BuildSoldadoDesconhecido(m, p, r, s)),
                new LandmarkSpec("Landmark_ComandoProvincial", "Comando Provincial de Luanda", -8.81260, 13.22925, 16f, 11f, 0f, 25f, false, true, "comando provincial",
                    (m, p, r, s) => BuildComandoProvincial(m, p, r, s)),
                new LandmarkSpec("Landmark_SonangolSede", "Edifício Sede da Sonangol", -8.81370, 13.23065, 15.5f, 13.5f, 0f, 26f, false, true, "sonangol sede",
                    (m, p, r, s) => BuildSonangolSede(m, p, r, s)),
                new LandmarkSpec("Landmark_PalacioDeFerro", "Palácio de Ferro", -8.81465, 13.23090, 15f, 12f, 0f, 25f, false, true, "palacio de ferro",
                    (m, p, r, s) => BuildPalacioDeFerro(m, p, r, s, extra)),
                new LandmarkSpec("Landmark_GovernoProvincial", "Governo Provincial de Luanda (GPL)", -8.81545, 13.23310, 20f, 14f, 0f, 26f, false, true, "governo provincial",
                    (m, p, r, s) => BuildGovernoProvincial(m, p, r, s)),
                new LandmarkSpec("Landmark_BNA", "Banco Nacional de Angola (BNA)", -8.81085, 13.23450, 23f, 15f, 18f, 32f, false, false, "banco nacional de angola",
                    (m, p, r, s) => BuildBancoNacionalAngola(m, p, r, s)),
                new LandmarkSpec("Landmark_EstacaoBungo", "Estação do Bungo (CFL)", -8.80525, 13.24435, 27f, 14.5f, 10f, 36f, false, false, "bungo",
                    (m, p, r, s) => BuildEstacaoDoBungo(m, p, r, s, extra)),
                new LandmarkSpec("Landmark_PortoDeLuanda", "Porto de Luanda", -8.80150, 13.24400, 56f, 26f, 14f, 52f, true, false, "porto de luanda",
                    (m, p, r, s) => BuildPortoDeLuanda(m, p, r, s, extra)),
                new LandmarkSpec("Landmark_AssembleiaNacional", "Assembleia Nacional (Cidade Alta)", -8.82275, 13.22435, 28f, 20f, 12f, 40f, false, false, "assembleia nacional",
                    (m, p, r, s) => BuildAssembleiaNacional(m, p, r, s)),
                new LandmarkSpec("Landmark_HospitalJosinaMachel", "Hospital Josina Machel (Maria Pia)", -8.82385, 13.22680, 30f, 20f, 8f, 42f, false, false, "josina machel",
                    (m, p, r, s) => BuildHospitalJosinaMachel(m, p, r, s, extra)),
                new LandmarkSpec("Landmark_LargoKinaxixi", "Largo do Kinaxixi", -8.81805, 13.24145, 22f, 22f, 0f, 28f, false, false, "kinaxixi",
                    (m, p, r, s) => BuildLargoKinaxixi(m, p, r, s)),
                new LandmarkSpec("Landmark_IgrejaSagradaFamilia", "Igreja da Sagrada Família", -8.82480, 13.23850, 19f, 24f, 0f, 28f, false, false, "sagrada fam",
                    (m, p, r, s) => BuildIgrejaSagradaFamilia(m, p, r, s)),
                new LandmarkSpec("Landmark_LargoHeroinas", "Largo das Heroínas", -8.82355, 13.24780, 15f, 15f, 0f, 25f, false, false, "hero",
                    (m, p, r, s) => BuildLargoHeroinas(m, p, r, s)),
                new LandmarkSpec("Landmark_Largo1DeMaio", "Largo 1.º de Maio / Independência", -8.82715, 13.24395, 11.2f, 11.2f, 0f, 32f, false, false, "independ",
                    (m, p, r, s) => BuildLargoPrimeiroDeMaio(m, p, r, s)),
                new LandmarkSpec("Landmark_CidadelaDesportiva", "Cidadela Desportiva & Pavilhão", -8.82605, 13.25530, 50f, 32f, -8f, 65f, false, false, "cidadela",
                    (m, p, r, s) => BuildCidadelaDesportiva(m, p, r, s, extra)),
                new LandmarkSpec("Landmark_Aeroporto4DeFevereiro", "Aeroporto Internacional 4 de Fevereiro", -8.85800, 13.23150, 60f, 32f, 20f, 80f, false, false, "aeroporto",
                    (m, p, r, s) => BuildAeroporto4DeFevereiro(m, p, r, s, extra)),
            };

            var builtNames = new List<string>(specs.Length);
            var placementLog = new List<string>(specs.Length);

            for (int i = 0; i < specs.Length; i++)
            {
                LandmarkSpec spec = specs[i];
                Vector2 verifiedXZ = Project(spec.Lat, spec.Lon);

                // Cross-check GeoJSON centroid ONLY when name matches AND it lies very close (<= 10m world / ~25m real)
                Vector2 anchorXZ = verifiedXZ;
                if (!string.IsNullOrEmpty(spec.GeoMatchKeyword) &&
                    TryFindNearbyGeoCentroid(spec.GeoMatchKeyword, verifiedXZ, maxWorldDist: 10.0f, geoNamedCentroids, out Vector2 geoXZ) &&
                    ctx.SpatialIndex.ComputeNearestEdgeClearance(geoXZ.x, geoXZ.y) >=
                    ctx.SpatialIndex.ComputeNearestEdgeClearance(verifiedXZ.x, verifiedXZ.y))
                {
                    anchorXZ = Vector2.Lerp(verifiedXZ, geoXZ, 0.5f);
                }

                Quaternion rot = Quaternion.Euler(0f, spec.YawDeg, 0f);
                if (spec.AlignToNearestRoad && ctx.SpatialIndex.TryGetNearestRoadTangent(anchorXZ.x, anchorXZ.y, out Vector2 tangentXZ))
                {
                    rot = Quaternion.LookRotation(new Vector3(tangentXZ.x, 0f, tangentXZ.y), Vector3.up) * Quaternion.Euler(0f, spec.YawDeg, 0f);
                }

                ResolveExactPlacementWithin8Meters(
                    ctx, anchorXZ, verifiedXZ, rot, spec.SizeX, spec.SizeZ, spec.AllowHarbourWater,
                    out Vector2 resolvedXZ, out float podiumScale, out float displacementFromVerified, out bool isClearOfRoads);

                float placedW = spec.SizeX * podiumScale;
                float placedL = spec.SizeZ * podiumScale;
                float halfExtent = 0.5f * Mathf.Sqrt(placedW * placedW + placedL * placedL);
                float exclRadius = Mathf.Max(MinAntiDuplicationRadiusMeters, Mathf.Max(spec.ExclusionRadius, halfExtent + 6f));

                reservedAreas?.Add((resolvedXZ, halfExtent + 2.5f));
                heroExclusions?.Add((verifiedXZ, exclRadius));
                heroExclusions?.Add((resolvedXZ, exclRadius));
                if (isClearOfRoads)
                {
                    ctx.PlacedFootprints.Add((resolvedXZ, rot, placedW, placedL));
                }

                float groundY = spec.AllowHarbourWater
                    ? Mathf.Max(ctx.SampleTerrainY(resolvedXZ.x, resolvedXZ.y), LuandaGeoJsonRoadImporter.BayWaterElevationY + 1.1f)
                    : ctx.SampleTerrainY(resolvedXZ.x, resolvedXZ.y);

                Vector3 pivotWorld = new Vector3(resolvedXZ.x, groundY, resolvedXZ.y);
                var collector = new LandmarkMeshCollector(ctx, pivotWorld);
                spec.Builder(collector, pivotWorld, rot, podiumScale);
                collector.BuildEditableGameObject(heroRoot.transform, spec.ObjectName);

                ctx.BuildingAndLandmarkCount++;
                builtNames.Add(spec.ObjectName);
                placementLog.Add($"{spec.ObjectName} (desloc={displacementFromVerified:F2}m, escala={podiumScale:0.00}x)");
            }

            Debug.Log($"[Quadradinho] {builtNames.Count}/21 Marcos Icónicos sob 'Luanda_HeroLandmarks': {string.Join(" | ", placementLog)}");
            return new HeroLandmarksReport(builtNames.Count, builtNames);
        }

        private static void ResolveExactPlacementWithin8Meters(
            LuandaUrbanSceneryKitBuilder.SceneryBatchContext ctx,
            Vector2 anchorXZ,
            Vector2 verifiedXZ,
            Quaternion rot,
            float sizeX,
            float sizeZ,
            bool allowHarbourWater,
            out Vector2 resolvedXZ,
            out float podiumScale,
            out float displacementFromVerified,
            out bool isClearOfRoads)
        {
            bool IsClearAt(float cx, float cz, float scale, out Vector2 pushDir)
            {
                float w = sizeX * scale;
                float l = sizeZ * scale;
                float dryHalf = allowHarbourWater ? 0f : Mathf.Min(6.0f, 0.25f * Mathf.Sqrt(w * w + l * l));
                if (!allowHarbourWater && !ctx.Coast.IsFootprintOnDryGround(cx, cz, dryHalf))
                {
                    pushDir = Vector2.up;
                    ctx.SpatialIndex.IsOrientedFootprintClear(cx, cz, rot, w, l, 0.35f, out _, out pushDir);
                    return false;
                }
                return ctx.SpatialIndex.IsOrientedFootprintClear(cx, cz, rot, w, l, 0.35f, out _, out pushDir);
            }

            float[] scales = { 1.0f, 0.85f };
            float[] nudges = { 0f, 1.0f, 2.0f, 3.0f, 4.0f, 5.0f, 6.0f, 7.0f, MaxPerpendicularNudgeMeters };

            Vector2 bestXZ = verifiedXZ;
            float bestScale = 0.85f;
            float bestScore = float.MinValue;

            for (int sIdx = 0; sIdx < scales.Length; sIdx++)
            {
                float sc = scales[sIdx];
                if (IsClearAt(anchorXZ.x, anchorXZ.y, sc, out Vector2 initPush) &&
                    Vector2.Distance(anchorXZ, verifiedXZ) <= MaxPerpendicularNudgeMeters)
                {
                    resolvedXZ = anchorXZ;
                    podiumScale = sc;
                    displacementFromVerified = Vector2.Distance(resolvedXZ, verifiedXZ);
                    isClearOfRoads = true;
                    return;
                }

                Vector2 perpDir = initPush.sqrMagnitude > 0.001f ? initPush.normalized : Vector2.right;
                for (int nIdx = 1; nIdx < nudges.Length; nIdx++)
                {
                    float dist = nudges[nIdx];
                    for (int sign = 1; sign >= -1; sign -= 2)
                    {
                        Vector2 cand = anchorXZ + perpDir * (dist * sign);
                        float totalDisp = Vector2.Distance(cand, verifiedXZ);
                        if (totalDisp > MaxPerpendicularNudgeMeters) continue;

                        if (IsClearAt(cand.x, cand.y, sc, out _))
                        {
                            resolvedXZ = cand;
                            podiumScale = sc;
                            displacementFromVerified = totalDisp;
                            isClearOfRoads = true;
                            return;
                        }

                        float edgeClear = ctx.SpatialIndex.ComputeNearestEdgeClearance(cand.x, cand.y);
                        if (edgeClear > bestScore)
                        {
                            bestScore = edgeClear;
                            bestXZ = cand;
                            bestScale = sc;
                        }
                    }
                }
            }

            // Should never need >8m: keep strict <= 8m displacement with 0.85x podium scale
            resolvedXZ = Vector2.Distance(bestXZ, verifiedXZ) <= MaxPerpendicularNudgeMeters ? bestXZ : verifiedXZ;
            podiumScale = bestScale;
            displacementFromVerified = Vector2.Distance(resolvedXZ, verifiedXZ);
            isClearOfRoads = IsClearAt(resolvedXZ.x, resolvedXZ.y, podiumScale, out _);
        }

        private static List<(string nameLower, Vector2 worldXZ)> LoadNamedGeoJsonCentroids(
            string geoJsonAssetPath,
            double originLon,
            double originLat,
            double cosLat0,
            float worldScale)
        {
            var result = new List<(string, Vector2)>(128);
            string fullPath = Path.IsPathRooted(geoJsonAssetPath)
                ? geoJsonAssetPath
                : Path.Combine(Directory.GetParent(Application.dataPath)?.FullName ?? string.Empty, geoJsonAssetPath.Replace('/', Path.DirectorySeparatorChar));

            if (!File.Exists(fullPath)) return result;

            JObject root = JObject.Parse(File.ReadAllText(fullPath, Encoding.UTF8));
            if (!(root["features"] is JArray features)) return result;

            foreach (JToken tok in features)
            {
                if (!(tok is JObject feat)) continue;
                var props = feat["properties"] as JObject;
                var geom = feat["geometry"] as JObject;
                if (props == null || geom == null) continue;

                string name = props["name"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(name)) continue;

                string gType = geom["type"]?.Value<string>();
                var coords = geom["coordinates"] as JArray;
                if (coords == null || coords.Count == 0) continue;

                JArray ring = null;
                if (gType == "Polygon") ring = coords[0] as JArray;
                else if (gType == "MultiPolygon" && coords[0] is JArray poly0) ring = poly0[0] as JArray;
                if (ring == null || ring.Count < 3) continue;

                double sumLon = 0.0, sumLat = 0.0;
                int count = 0;
                for (int i = 0; i < ring.Count; i++)
                {
                    if (!(ring[i] is JArray c) || c.Count < 2) continue;
                    sumLon += c[0].Value<double>();
                    sumLat += c[1].Value<double>();
                    count++;
                }
                if (count == 0) continue;

                float x = (float)((sumLon / count - originLon) * MetersPerDegreeLat * cosLat0 * worldScale);
                float z = (float)((sumLat / count - originLat) * MetersPerDegreeLat * worldScale);
                result.Add((name.Trim().ToLowerInvariant(), new Vector2(x, z)));
            }
            return result;
        }

        private static bool TryFindNearbyGeoCentroid(
            string keywordLower,
            Vector2 verifiedXZ,
            float maxWorldDist,
            List<(string nameLower, Vector2 worldXZ)> centroids,
            out Vector2 foundXZ)
        {
            float bestSq = maxWorldDist * maxWorldDist;
            foundXZ = verifiedXZ;
            bool found = false;

            for (int i = 0; i < centroids.Count; i++)
            {
                if (!centroids[i].nameLower.Contains(keywordLower)) continue;
                float dSq = (centroids[i].worldXZ - verifiedXZ).sqrMagnitude;
                if (dSq < bestSq)
                {
                    bestSq = dSq;
                    foundXZ = centroids[i].worldXZ;
                    found = true;
                }
            }
            return found;
        }

        private static Vector3 S(float x, float y, float z, float xzScale) => new Vector3(x * xzScale, y, z * xzScale);

        private static void BuildFortalezaSaoMiguel(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s, ExtraMaterials extra)
        {
            ctx.AddGroundedBox(c, rot, S(22f, 1.0f, 22f, s), ctx.SceneryCtx.Mats.Sidewalk, "FortalezaTerrace", true);
            ctx.AddGroundedBox(c, rot, S(18.5f, 5.6f, 18.5f, s), extra.PalacioOchre, "FortalezaWallCore", true);
            ctx.AddGroundedBox(c, rot * Quaternion.Euler(0f, 45f, 0f), S(19.5f, 6.0f, 12.5f, s), extra.PalacioOchre, "FortalezaStarBastion", true);
            ctx.AddBox(c + Vector3.up * 6.0f, rot, S(19.0f, 0.7f, 19.0f, s), ctx.SceneryCtx.Mats.BodyWhite, "FortalezaParapet", false);

            ctx.AddBox(c + Vector3.up * 7.2f, rot, S(10.2f, 3.4f, 7.4f, s), ctx.SceneryCtx.Mats.BodyWhite, "FortalezaKeep", true);
            ctx.AddBox(c + Vector3.up * 9.3f, rot, S(10.8f, 0.9f, 8.0f, s), ctx.SceneryCtx.Mats.LandmarkTerracotta, "FortalezaKeepRoof", false);

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 offset = rot * S(sx * 9.2f, 0f, sz * 9.2f, s);
                    ctx.AddGroundedBox(c + offset, rot, S(2.8f, 7.4f, 2.8f, s), ctx.SceneryCtx.Mats.BodyWhite, "FortalezaGuarita", true);
                    ctx.AddBox(c + offset + Vector3.up * 8.1f, rot, S(3.2f, 1.4f, 3.2f, s), ctx.SceneryCtx.Mats.LandmarkTerracotta, "FortalezaGuaritaCap", false);
                }
            }

            Vector3 mastPos = c + rot * S(0f, 0f, -5.2f, s);
            ctx.AddBox(mastPos + Vector3.up * 13.5f, rot, new Vector3(0.28f, 13f, 0.28f), ctx.SceneryCtx.Mats.PoleMetal, "FortalezaMast", false);
            ctx.AddBox(mastPos + rot * new Vector3(1.8f, 18.6f, 0f), rot, new Vector3(3.4f, 1.8f, 0.16f), extra.RedAccent, "FortalezaFlag", false);
        }

        private static void BuildShoppingFortaleza(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(19.6f, 1.2f, 14.5f, s), ctx.SceneryCtx.Mats.Sidewalk, "ShoppingPodium", true);
            ctx.AddGroundedBox(c, rot, S(18.0f, 9.5f, 12.5f, s), ctx.SceneryCtx.Mats.BuildingConcrete, "ShoppingBody", true, true);
            ctx.AddBox(c + rot * S(0f, 5.4f, 6.4f, s), rot, S(15.5f, 7.2f, 0.5f, s), ctx.SceneryCtx.Mats.GlassBlue, "ShoppingGlassFacade", false);
            ctx.AddBox(c + rot * S(0f, 5.4f, -6.4f, s), rot, S(15.5f, 7.2f, 0.5f, s), ctx.SceneryCtx.Mats.GlassBlue, "ShoppingGlassRear", false);
            ctx.AddBox(c + Vector3.up * 10.1f, rot, S(20.0f, 0.8f, 14.8f, s), ctx.SceneryCtx.Mats.BodyWhite, "ShoppingCanopy", false);
            ctx.AddBox(c + Vector3.up * 10.8f, rot, S(11.5f, 1.2f, 7.6f, s), ctx.SceneryCtx.Mats.PoleMetal, "ShoppingSkylight", false);
        }

        private static void BuildPortoDeLuanda(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s, ExtraMaterials extra)
        {
            ctx.AddGroundedBox(c, rot, S(55f, 1.6f, 25f, s), ctx.SceneryCtx.Mats.BuildingConcrete, "PortoWharf", true);

            ctx.AddGroundedBox(c + rot * S(-14.5f, 0f, -6.0f, s), rot, S(20f, 6.5f, 8.5f, s), ctx.SceneryCtx.Mats.RivalSilver, "PortoWarehouse1", true);
            ctx.AddBox(c + rot * S(-14.5f, 7.0f, -6.0f, s), rot, S(20.6f, 1.0f, 9.1f, s), ctx.SceneryCtx.Mats.PoleMetal, "PortoWarehouseRoof1", false);
            ctx.AddGroundedBox(c + rot * S(11.5f, 0f, -6.0f, s), rot, S(20f, 6.5f, 8.5f, s), ctx.SceneryCtx.Mats.RivalSilver, "PortoWarehouse2", true);
            ctx.AddBox(c + rot * S(11.5f, 7.0f, -6.0f, s), rot, S(20.6f, 1.0f, 9.1f, s), ctx.SceneryCtx.Mats.PoleMetal, "PortoWarehouseRoof2", false);

            Material[] containerMats = { ctx.SceneryCtx.Mats.CandongueiroBlue, extra.RedAccent, extra.CraneOrange };
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 4; col++)
                {
                    int stackH = 1 + ((row + col) % 2);
                    Vector3 baseOff = rot * S(-20f + col * 6.0f, 1.6f, 3.0f + row * 2.4f, s);
                    for (int h = 0; h < stackH; h++)
                    {
                        Material cMat = containerMats[(row + col + h) % containerMats.Length];
                        ctx.AddBox(c + baseOff + Vector3.up * (1.1f + h * 2.2f), rot, S(5.2f, 2.1f, 2.0f, s), cMat, "PortoContainer", h == 0);
                    }
                }
            }

            for (int g = 0; g < 4; g++)
            {
                Vector3 gBase = c + rot * S(-19f + g * 12.8f, 1.6f, 8.8f, s);
                for (int lx = -1; lx <= 1; lx += 2)
                {
                    for (int lz = -1; lz <= 1; lz += 2)
                    {
                        Vector3 legOff = rot * new Vector3(lx * 2.1f * s, 8.5f, lz * 2.1f * s);
                        ctx.AddBox(gBase + legOff, rot, new Vector3(0.55f, 17f, 0.55f), extra.CraneOrange, "PortoCraneLeg", false);
                    }
                }
                ctx.AddBox(gBase + Vector3.up * 17.2f, rot, S(5.0f, 1.2f, 5.0f, s), ctx.SceneryCtx.Mats.BodyWhite, "PortoCraneFrame", false);
                ctx.AddBox(gBase + rot * S(0f, 16.2f, 4.2f, s), rot, new Vector3(1.1f, 1.1f, 19f * s), extra.CraneOrange, "PortoCraneBoom", false);
                ctx.AddBox(gBase + Vector3.up * 21.5f, rot, new Vector3(1.2f, 7.5f, 1.2f), ctx.SceneryCtx.Mats.BodyWhite, "PortoCraneApex", false);
            }
        }

        private static void BuildEstacaoDoBungo(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s, ExtraMaterials extra)
        {
            ctx.AddGroundedBox(c + rot * S(0f, 0f, -4.0f, s), rot, S(24f, 1.0f, 7.0f, s), ctx.SceneryCtx.Mats.Sidewalk, "BungoPlinth", true);
            ctx.AddGroundedBox(c + rot * S(0f, 0f, -4.0f, s), rot, S(22f, 7.5f, 5.8f, s), ctx.SceneryCtx.Mats.BodyWhite, "BungoStationHall", true, true);
            ctx.AddBox(c + rot * S(0f, 8.0f, -4.0f, s), rot, S(23.2f, 1.2f, 6.8f, s), ctx.SceneryCtx.Mats.LandmarkTerracotta, "BungoStationRoof", false);
            ctx.AddBox(c + rot * S(0f, 9.6f, -4.0f, s), rot, S(5.2f, 2.2f, 3.8f, s), ctx.SceneryCtx.Mats.CandongueiroBlue, "BungoClockCrown", false);

            Vector3 platPos = c + rot * S(0f, 0f, 2.4f, s);
            ctx.AddGroundedBox(platPos, rot, S(24f, 0.5f, 6.4f, s), ctx.SceneryCtx.Mats.Sidewalk, "BungoPlatform", true);
            for (int p = -2; p <= 2; p++)
            {
                ctx.AddBox(platPos + rot * S(p * 4.8f, 2.6f, 0f, s), rot, new Vector3(0.32f, 4.4f, 0.32f), ctx.SceneryCtx.Mats.PoleMetal, "BungoCanopyPost", false);
            }
            ctx.AddBox(platPos + rot * S(0f, 5.0f, -1.2f, s), rot * Quaternion.Euler(-12f, 0f, 0f), S(24.4f, 0.25f, 3.6f, s), ctx.SceneryCtx.Mats.RivalSilver, "BungoCanopyRoofA", false);
            ctx.AddBox(platPos + rot * S(0f, 5.0f, 1.2f, s), rot * Quaternion.Euler(12f, 0f, 0f), S(24.4f, 0.25f, 3.6f, s), ctx.SceneryCtx.Mats.RivalSilver, "BungoCanopyRoofB", false);

            Vector3 trackStart = c + rot * S(0f, 0f, 3.8f, s);
            Vector3 eastDir = rot * Vector3.right;
            for (int track = 0; track < 2; track++)
            {
                float tz = track * 2.1f;
                for (float d = -10f; d <= 52f; d += 4.0f)
                {
                    Vector3 segPos = trackStart + eastDir * d + (rot * new Vector3(0f, 0f, tz));
                    if (ctx.SceneryCtx.SpatialIndex.ComputeNearestEdgeClearance(segPos.x, segPos.z) < 1.2f) continue;
                    segPos.y = ctx.SceneryCtx.SampleTerrainY(segPos.x, segPos.z);
                    ctx.AddBox(segPos + Vector3.up * 0.08f, rot, new Vector3(4.0f, 0.14f, 0.14f), ctx.SceneryCtx.Mats.PoleMetal, "BungoRail", false);
                    ctx.AddBox(segPos + rot * new Vector3(0f, 0.08f, 0.85f), rot, new Vector3(4.0f, 0.14f, 0.14f), ctx.SceneryCtx.Mats.PoleMetal, "BungoRail", false);
                    ctx.AddBox(segPos + rot * new Vector3(0f, 0.04f, 0.42f), rot, new Vector3(0.45f, 0.08f, 1.35f), ctx.SceneryCtx.Mats.TreeTrunk, "BungoSleeper", false);
                }
            }

            Vector3 trainCenter = trackStart + rot * new Vector3(0f, 0f, 0.42f);
            ctx.AddBox(trainCenter + rot * new Vector3(-7.0f, 1.85f, 0f), rot, new Vector3(8.0f, 2.9f, 1.85f), extra.CraneOrange, "BungoLoco", false);
            ctx.AddBox(trainCenter + rot * new Vector3(2.0f, 1.75f, 0f), rot, new Vector3(8.6f, 2.7f, 1.8f), ctx.SceneryCtx.Mats.CandongueiroBlue, "BungoCoach1", false);
            ctx.AddBox(trainCenter + rot * new Vector3(11.0f, 1.75f, 0f), rot, new Vector3(8.6f, 2.7f, 1.8f), ctx.SceneryCtx.Mats.BodyWhite, "BungoCoach2", false);
        }

        private static void BuildBancoNacionalAngola(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(23f, 0.8f, 15f, s), ctx.SceneryCtx.Mats.Sidewalk, "BnaPodium", true);
            ctx.AddGroundedBox(c, rot, S(21.5f, 10.2f, 11.2f, s), ctx.SceneryCtx.Mats.LandmarkTerracotta, "BnaPalaceBody", true);
            ctx.AddBox(c + Vector3.up * 5.2f, rot, S(17f, 1.2f, 11.6f, s), ctx.SceneryCtx.Mats.BodyWhite, "BnaEntablature", false);

            for (int p = -3; p <= 3; p++)
            {
                Vector3 colPos = c + rot * S(p * 2.4f, 5.2f, 6.1f, s);
                ctx.AddBox(colPos, rot, new Vector3(0.7f, 9.0f, 0.7f), ctx.SceneryCtx.Mats.BodyWhite, "BnaColonnade", true);
            }

            ctx.AddBox(c + rot * S(0f, 9.8f, 6.2f, s), rot, S(8.0f, 1.0f, 1.5f, s), ctx.SceneryCtx.Mats.BodyWhite, "BnaPorticoBeam", false);
            ctx.AddBox(c + Vector3.up * 11.2f, rot, S(22.2f, 1.8f, 12.0f, s), ctx.SceneryCtx.Mats.DarkTrim, "BnaDarkRoof", false);
            ctx.AddBox(c + Vector3.up * 12.6f, rot, S(17f, 1.2f, 7.8f, s), ctx.SceneryCtx.Mats.DarkTrim, "BnaRoofRidge", false);
            ctx.AddBox(c + Vector3.up * 14.6f, rot, S(4.4f, 3.0f, 4.4f, s), ctx.SceneryCtx.Mats.BodyWhite, "BnaCupola", false);
            ctx.AddBox(c + Vector3.up * 16.6f, rot, S(2.1f, 1.3f, 2.1f, s), ctx.SceneryCtx.Mats.DarkTrim, "BnaLantern", false);
        }

        private static void BuildCorreiosDeAngola(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(18f, 1.2f, 10f, s), ctx.SceneryCtx.Mats.BuildingConcrete, "CorreiosPlinth", true);
            ctx.AddGroundedBox(c, rot, S(17f, 10.5f, 9.0f, s), ctx.SceneryCtx.Mats.BuildingWarm, "CorreiosBody", true, true);
            for (int p = -3; p <= 3; p++)
            {
                ctx.AddBox(c + rot * S(p * 2.3f, 5.4f, 4.6f, s), rot, new Vector3(0.55f, 9.6f, 0.45f), ctx.SceneryCtx.Mats.BodyWhite, "CorreiosPilaster", false);
            }
            ctx.AddBox(c + rot * S(0f, 3.8f, 4.9f, s), rot, S(4.8f, 5.4f, 1.1f, s), ctx.SceneryCtx.Mats.BodyWhite, "CorreiosEntrance", false);
            ctx.AddBox(c + Vector3.up * 10.9f, rot, S(17.8f, 0.9f, 9.6f, s), ctx.SceneryCtx.Mats.LandmarkTerracotta, "CorreiosRoofCornice", false);
        }

        private static void BuildSoldadoDesconhecido(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(9.2f, 0.5f, 9.2f, s), ctx.SceneryCtx.Mats.Sidewalk, "SoldadoPlaza", true);
            ctx.AddBox(c + rot * S(0f, 0.7f, 3.0f, s), rot, S(4.8f, 0.6f, 1.9f, s), ctx.SceneryCtx.Mats.BodyWhite, "SoldadoSteps", false);
            ctx.AddGroundedBox(c, rot, S(4.2f, 2.6f, 4.2f, s), ctx.SceneryCtx.Mats.BodyWhite, "SoldadoPlinth", true);
            ctx.AddBox(c + Vector3.up * 7.8f, rot, S(1.7f, 10.4f, 1.7f, s), ctx.SceneryCtx.Mats.BodyWhite, "SoldadoPillar", true);
            ctx.AddBox(c + Vector3.up * 13.6f, rot * Quaternion.Euler(0f, 45f, 0f), S(1.1f, 2.0f, 1.1f, s), ctx.SceneryCtx.Mats.FoliageGold, "SoldadoGoldCrest", false);
        }

        private static void BuildComandoProvincial(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(16f, 0.8f, 10.8f, s), ctx.SceneryCtx.Mats.Sidewalk, "ComandoPlinth", true);
            ctx.AddGroundedBox(c, rot, S(15f, 9.2f, 9.6f, s), ctx.SceneryCtx.Mats.RivalSilver, "ComandoBody", true, true);
            ctx.AddBox(c + Vector3.up * 8.4f, rot, S(15.3f, 1.1f, 9.9f, s), ctx.SceneryCtx.Mats.CandongueiroBlue, "ComandoBlueBand", false);
            ctx.AddBox(c + rot * S(0f, 2.2f, 5.1f, s), rot, S(4.4f, 3.8f, 1.3f, s), ctx.SceneryCtx.Mats.BodyWhite, "ComandoGatehouse", false);
        }

        private static void BuildSonangolSede(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(15.2f, 4.5f, 13.4f, s), ctx.SceneryCtx.Mats.BuildingConcrete, "SonangolPodium", true);
            ctx.AddGroundedBox(c, rot, S(11.4f, 38.0f, 10.4f, s), ctx.SceneryCtx.Mats.GlassTower, "SonangolTowerGlass", true);
            for (float h = 8f; h <= 36f; h += 4.5f)
            {
                ctx.AddBox(c + Vector3.up * h, rot, S(11.8f, 0.45f, 10.8f, s), ctx.SceneryCtx.Mats.PoleMetal, "SonangolSpandrel", false);
            }
            ctx.AddBox(c + Vector3.up * 39.0f, rot, S(8.4f, 2.0f, 7.6f, s), ctx.SceneryCtx.Mats.PoleMetal, "SonangolCrown", false);
            ctx.AddBox(c + rot * S(0f, 39.2f, 5.3f, s), rot, S(4.0f, 1.0f, 0.3f, s), ctx.SceneryCtx.Mats.FoliageGold, "SonangolLogoBand", false);
        }

        private static void BuildPalacioDeFerro(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s, ExtraMaterials extra)
        {
            ctx.AddGroundedBox(c, rot, S(14.8f, 0.9f, 11.8f, s), ctx.SceneryCtx.Mats.Sidewalk, "PalacioFerroPlinth", true);
            ctx.AddGroundedBox(c, rot, S(11.4f, 8.5f, 8.8f, s), extra.PalacioOchre, "PalacioFerroCore", true);
            ctx.AddBox(c + Vector3.up * 4.4f, rot, S(14.0f, 0.45f, 11.2f, s), ctx.SceneryCtx.Mats.PoleMetal, "PalacioFerroVerandaDeck", false);
            ctx.AddBox(c + Vector3.up * 8.6f, rot, S(14.2f, 0.55f, 11.4f, s), ctx.SceneryCtx.Mats.PoleMetal, "PalacioFerroUpperEave", false);

            for (int px = -2; px <= 2; px++)
            {
                for (int pz = -1; pz <= 1; pz += 2)
                {
                    ctx.AddBox(c + rot * S(px * 3.2f, 4.4f, pz * 5.3f, s), rot, new Vector3(0.32f, 8.4f, 0.32f), ctx.SceneryCtx.Mats.PoleMetal, "PalacioFerroColumn", false);
                }
            }

            ctx.AddBox(c + Vector3.up * 9.8f, rot, S(12.6f, 1.8f, 9.8f, s), ctx.SceneryCtx.Mats.DarkTrim, "PalacioFerroRoof", false);
            ctx.AddBox(c + Vector3.up * 12.2f, rot, S(4.0f, 3.2f, 4.0f, s), extra.PalacioOchre, "PalacioFerroTurret", false);
            ctx.AddBox(c + Vector3.up * 14.5f, rot, S(2.1f, 1.8f, 2.1f, s), ctx.SceneryCtx.Mats.PoleMetal, "PalacioFerroSpire", false);
        }

        private static void BuildGovernoProvincial(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(20f, 0.9f, 13.5f, s), ctx.SceneryCtx.Mats.Sidewalk, "GplPodium", true);
            ctx.AddGroundedBox(c, rot, S(18.5f, 9.6f, 11.8f, s), ctx.SceneryCtx.Mats.LandmarkTerracotta, "GplBody", true);
            ctx.AddBox(c + Vector3.up * 4.8f, rot, S(19.0f, 0.65f, 12.2f, s), ctx.SceneryCtx.Mats.BodyWhite, "GplFrieze", false);
            ctx.AddBox(c + Vector3.up * 9.8f, rot, S(19.2f, 0.75f, 12.4f, s), ctx.SceneryCtx.Mats.BodyWhite, "GplCornice", false);
            ctx.AddBox(c + rot * S(0f, 5.2f, 6.4f, s), rot, S(7.0f, 0.8f, 1.4f, s), ctx.SceneryCtx.Mats.BodyWhite, "GplBalcony", false);
            ctx.AddBox(c + Vector3.up * 11.2f, rot, S(17.6f, 1.9f, 11.0f, s), ctx.SceneryCtx.Mats.DarkTrim, "GplDarkRoof", false);
        }

        private static void BuildEstadioCoqueiros(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(37f, 0.6f, 27f, s), ctx.SceneryCtx.Mats.Sidewalk, "CoqueirosPad", true);
            ctx.AddBox(c + Vector3.up * 0.7f, rot, S(26f, 0.3f, 17f, s), ctx.SceneryCtx.Mats.FoliageGreen, "CoqueirosPitch", false);
            ctx.AddBox(c + Vector3.up * 0.88f, rot, S(0.3f, 0.08f, 16.6f, s), ctx.SceneryCtx.Mats.BodyWhite, "CoqueirosHalfLine", false);
            ctx.AddGroundedBox(c + rot * S(0f, 0f, -10.8f, s), rot, S(30f, 4.8f, 4.0f, s), ctx.SceneryCtx.Mats.CandongueiroBlue, "CoqueirosStandN", true);
            ctx.AddGroundedBox(c + rot * S(0f, 0f, 10.8f, s), rot, S(30f, 4.8f, 4.0f, s), ctx.SceneryCtx.Mats.BodyWhite, "CoqueirosStandS", true);
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 tPos = c + rot * S(sx * 17f, 0f, sz * 11.8f, s);
                    ctx.AddBox(tPos + Vector3.up * 9.0f, rot, new Vector3(0.45f, 18f, 0.45f), ctx.SceneryCtx.Mats.PoleMetal, "CoqueirosFloodTower", false);
                    ctx.AddBox(tPos + Vector3.up * 18.2f, rot, new Vector3(2.2f, 1.1f, 0.55f), ctx.SceneryCtx.Mats.LampGlow, "CoqueirosFloodHead", false);
                }
            }
        }

        private static void BuildAssembleiaNacional(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(27.5f, 1.0f, 19.8f, s), ctx.SceneryCtx.Mats.Sidewalk, "AssembleiaPodium", true);
            ctx.AddBox(c + rot * S(0f, 0.6f, 10.0f, s), rot, S(11f, 0.8f, 2.2f, s), ctx.SceneryCtx.Mats.BodyWhite, "AssembleiaStairs", false);
            ctx.AddGroundedBox(c, rot, S(24f, 8.5f, 14.5f, s), ctx.SceneryCtx.Mats.BuildingWarm, "AssembleiaBody", true, true);
            ctx.AddBox(c + Vector3.up * 9.0f, rot, S(24.8f, 0.9f, 15.4f, s), ctx.SceneryCtx.Mats.BodyWhite, "AssembleiaCornice", false);

            for (int p = -4; p <= 4; p++)
            {
                ctx.AddBox(c + rot * S(p * 2.4f, 4.6f, 7.6f, s), rot, new Vector3(0.7f, 8.2f, 0.9f), ctx.SceneryCtx.Mats.BodyWhite, "AssembleiaPier", false);
            }

            ctx.AddBox(c + Vector3.up * 11.4f, rot, S(10.8f, 4.2f, 10.8f, s), ctx.SceneryCtx.Mats.RivalSilver, "AssembleiaDrum", true);
            ctx.AddBox(c + Vector3.up * 11.6f, rot, S(11.1f, 1.5f, 11.1f, s), ctx.SceneryCtx.Mats.GlassBlue, "AssembleiaDrumWindows", false);
            ctx.AddBox(c + Vector3.up * 14.8f, rot, S(8.8f, 2.8f, 8.8f, s), ctx.SceneryCtx.Mats.RivalSilver, "AssembleiaDomeLower", false);
            ctx.AddBox(c + Vector3.up * 17.0f, rot, S(5.8f, 2.0f, 5.8f, s), ctx.SceneryCtx.Mats.GlassBlue, "AssembleiaDomeUpper", false);
            ctx.AddBox(c + Vector3.up * 19.1f, rot, S(2.1f, 2.4f, 2.1f, s), ctx.SceneryCtx.Mats.FoliageGold, "AssembleiaLantern", false);
        }

        private static void BuildHospitalJosinaMachel(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s, ExtraMaterials extra)
        {
            ctx.AddGroundedBox(c, rot, S(28.5f, 0.8f, 19f, s), ctx.SceneryCtx.Mats.Sidewalk, "JosinaPlinth", true);
            ctx.AddGroundedBox(c + rot * S(0f, 0f, 5.2f, s), rot, S(24.5f, 8.0f, 6.2f, s), ctx.SceneryCtx.Mats.BodyWhite, "JosinaMainWing", true);
            ctx.AddBox(c + rot * S(0f, 8.5f, 5.2f, s), rot, S(25.2f, 1.2f, 6.8f, s), ctx.SceneryCtx.Mats.LandmarkTerracotta, "JosinaMainRoof", false);

            for (int w = -1; w <= 1; w++)
            {
                Vector3 wingOff = rot * S(w * 8.8f, 0f, -3.2f, s);
                ctx.AddGroundedBox(c + wingOff, rot, S(5.4f, 6.4f, 10.0f, s), ctx.SceneryCtx.Mats.BuildingWarm, "JosinaPavilion", true);
                ctx.AddBox(c + wingOff + Vector3.up * 6.9f, rot, S(5.8f, 1.0f, 10.5f, s), ctx.SceneryCtx.Mats.LandmarkTerracotta, "JosinaPavilionRoof", false);
            }

            Vector3 portPos = c + rot * S(0f, 3.6f, 8.7f, s);
            ctx.AddBox(portPos, rot, S(5.2f, 5.2f, 1.3f, s), ctx.SceneryCtx.Mats.BodyWhite, "JosinaPortico", false);
            ctx.AddBox(portPos + rot * S(0f, 1.4f, 0.72f, s), rot, new Vector3(0.45f, 1.5f, 0.16f), extra.RedAccent, "JosinaCrossV", false);
            ctx.AddBox(portPos + rot * S(0f, 1.4f, 0.72f, s), rot, new Vector3(1.5f, 0.45f, 0.16f), extra.RedAccent, "JosinaCrossH", false);
        }

        private static void BuildMausoleuAgostinhoNeto(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(23.5f, 1.4f, 23.5f, s), ctx.SceneryCtx.Mats.Sidewalk, "MausoleuStarA", true);
            ctx.AddGroundedBox(c, rot * Quaternion.Euler(0f, 45f, 0f), S(23.5f, 1.4f, 23.5f, s), ctx.SceneryCtx.Mats.Sidewalk, "MausoleuStarB", false);
            ctx.AddGroundedBox(c, rot, S(13.0f, 5.0f, 13.0f, s), ctx.SceneryCtx.Mats.BodyWhite, "MausoleuBaseHall", true);

            ctx.AddBox(c + Vector3.up * 18.0f, rot, S(5.8f, 26.0f, 5.8f, s), ctx.SceneryCtx.Mats.BodyWhite, "MausoleuShaftLower", true);
            ctx.AddBox(c + Vector3.up * 36.0f, rot * Quaternion.Euler(0f, 45f, 0f), S(4.0f, 16.0f, 4.0f, s), ctx.SceneryCtx.Mats.BodyWhite, "MausoleuShaftMid", false);
            ctx.AddBox(c + Vector3.up * 46.5f, rot, S(2.1f, 10.0f, 2.1f, s), ctx.SceneryCtx.Mats.BodyWhite, "MausoleuShaftTip", false);
            ctx.AddBox(c + Vector3.up * 52.2f, rot, S(0.9f, 2.5f, 0.9f, s), ctx.SceneryCtx.Mats.FoliageGold, "MausoleuSpire", false);

            for (int f = 0; f < 4; f++)
            {
                Quaternion fRot = rot * Quaternion.Euler(0f, f * 90f, 0f);
                ctx.AddBox(c + fRot * S(0f, 10.5f, 4.0f, s), fRot, S(0.9f, 12f, 3.0f, s), ctx.SceneryCtx.Mats.BodyWhite, "MausoleuFin", false);
            }
        }

        private static void BuildLargoKinaxixi(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(21.5f, 0.45f, 21.5f, s), ctx.SceneryCtx.Mats.Sidewalk, "KinaxixiPlazaBase", true);
            ctx.AddBox(c + Vector3.up * 0.52f, rot * Quaternion.Euler(0f, 45f, 0f), S(17.5f, 0.35f, 17.5f, s), ctx.SceneryCtx.Mats.FoliageGreen, "KinaxixiGarden", false);
            ctx.AddBox(c + Vector3.up * 0.56f, rot, S(20.5f, 0.36f, 3.2f, s), ctx.SceneryCtx.Mats.Sidewalk, "KinaxixiWalkX", false);
            ctx.AddBox(c + Vector3.up * 0.56f, rot, S(3.2f, 0.36f, 20.5f, s), ctx.SceneryCtx.Mats.Sidewalk, "KinaxixiWalkZ", false);
            ctx.AddBox(c + Vector3.up * 1.1f, rot, S(6.4f, 1.1f, 6.4f, s), ctx.SceneryCtx.Mats.GlassBlue, "KinaxixiFountainBasin", false);
            ctx.AddBox(c + Vector3.up * 3.0f, rot, S(2.3f, 3.8f, 2.3f, s), ctx.SceneryCtx.Mats.BodyWhite, "KinaxixiMonument", true);

            for (int i = 0; i < 4; i++)
            {
                float ang = (i * 90f + 45f) * Mathf.Deg2Rad;
                Vector3 p = new Vector3(c.x + Mathf.Cos(ang) * 7.6f * s, c.y + 0.5f, c.z + Mathf.Sin(ang) * 7.6f * s);
                ctx.AddGroundedPalmTree(p, Quaternion.Euler(0f, i * 35f, 0f), 7.5f);
            }
        }

        private static void BuildIgrejaSagradaFamilia(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(18.5f, 0.6f, 23f, s), ctx.SceneryCtx.Mats.Sidewalk, "IgrejaPlinth", true);
            ctx.AddGroundedBox(c + rot * S(-1.8f, 0f, 0f, s), rot, S(11.8f, 8.0f, 18f, s), ctx.SceneryCtx.Mats.BodyWhite, "IgrejaNave", true);
            ctx.AddBox(c + rot * S(-1.8f, 9.8f, 0f, s), rot, S(8.6f, 3.6f, 18.6f, s), ctx.SceneryCtx.Mats.BodyWhite, "IgrejaArchTier1", false);
            ctx.AddBox(c + rot * S(-1.8f, 13.0f, 0f, s), rot, S(5.0f, 3.2f, 18.8f, s), ctx.SceneryCtx.Mats.LandmarkTerracotta, "IgrejaArchTier2", false);
            ctx.AddBox(c + rot * S(-1.8f, 15.8f, 0f, s), rot, S(2.1f, 2.4f, 19.0f, s), ctx.SceneryCtx.Mats.BodyWhite, "IgrejaArchCrest", false);

            Vector3 towerPos = c + rot * S(6.4f, 0f, 5.6f, s);
            ctx.AddGroundedBox(towerPos, rot, S(3.4f, 22.0f, 3.4f, s), ctx.SceneryCtx.Mats.BodyWhite, "IgrejaBellTower", true);
            ctx.AddBox(towerPos + Vector3.up * 19.6f, rot, S(3.7f, 2.6f, 3.7f, s), ctx.SceneryCtx.Mats.PoleMetal, "IgrejaBelfry", false);
            ctx.AddBox(towerPos + Vector3.up * 24.4f, rot, new Vector3(0.45f, 4.6f, 0.45f), ctx.SceneryCtx.Mats.FoliageGold, "IgrejaCrossV", false);
            ctx.AddBox(towerPos + Vector3.up * 25.4f, rot, new Vector3(2.4f, 0.45f, 0.45f), ctx.SceneryCtx.Mats.FoliageGold, "IgrejaCrossH", false);
        }

        private static void BuildLargoHeroinas(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            ctx.AddGroundedBox(c, rot, S(14.5f, 0.55f, 14.5f, s), ctx.SceneryCtx.Mats.Sidewalk, "HeroinasPlaza", true);
            ctx.AddBox(c + Vector3.up * 0.7f, rot * Quaternion.Euler(0f, 45f, 0f), S(12.2f, 0.45f, 12.2f, s), ctx.SceneryCtx.Mats.FoliageGreen, "HeroinasGarden", false);
            ctx.AddGroundedBox(c, rot, S(4.5f, 3.2f, 4.5f, s), ctx.SceneryCtx.Mats.BodyWhite, "HeroinasPedestal", true);
            ctx.AddBox(c + Vector3.up * 8.6f, rot, S(1.9f, 10.8f, 1.9f, s), ctx.SceneryCtx.Mats.BodyWhite, "HeroinasSculpture", true);
            ctx.AddBox(c + Vector3.up * 14.5f, rot, S(1.05f, 2.2f, 1.05f, s), ctx.SceneryCtx.Mats.FoliageGold, "HeroinasCrest", false);
        }

        private static void BuildLargoPrimeiroDeMaio(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s)
        {
            float basePlinth = 11.0f * s;
            float pedW = Mathf.Max(2.0f, 4.4f * s);
            const float obeliskHeight = 24f;

            ctx.AddGroundedBox(c, Quaternion.identity, new Vector3(basePlinth, 0.7f, basePlinth), ctx.SceneryCtx.Mats.Sidewalk, "1MaioPlinth", true);
            ctx.AddBox(c + Vector3.up * 0.9f, Quaternion.Euler(0f, 45f, 0f), new Vector3(basePlinth * 0.78f, 0.5f, basePlinth * 0.78f), ctx.SceneryCtx.Mats.FoliageGreen, "1MaioLawn", false);
            ctx.AddGroundedBox(c, Quaternion.identity, new Vector3(pedW, 2.2f, pedW), ctx.SceneryCtx.Mats.LandmarkTerracotta, "1MaioPedestal", true);
            ctx.AddBox(c + Vector3.up * (3.2f + obeliskHeight * 0.5f), Quaternion.Euler(0f, 45f, 0f), new Vector3(pedW * 0.45f, obeliskHeight, pedW * 0.45f), ctx.SceneryCtx.Mats.BodyWhite, "1MaioObelisk", true);
            ctx.AddBox(c + Vector3.up * (3.4f + obeliskHeight), Quaternion.Euler(0f, 45f, 0f), new Vector3(pedW * 0.28f, 1.8f, pedW * 0.28f), ctx.SceneryCtx.Mats.FoliageGold, "1MaioCrown", false);

            for (int i = 0; i < 4; i++)
            {
                float ang = (i * 90f + 45f) * Mathf.Deg2Rad;
                Vector3 p = new Vector3(c.x + Mathf.Cos(ang) * (4.1f * s), c.y + 0.65f, c.z + Mathf.Sin(ang) * (4.1f * s));
                ctx.AddGroundedPalmTree(p, Quaternion.Euler(0f, i * 47f, 0f), 7.2f);
            }
        }

        private static void BuildCidadelaDesportiva(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s, ExtraMaterials extra)
        {
            Vector3 stadCenter = c + rot * S(-10f, 0f, 0f, s);
            ctx.AddGroundedBox(stadCenter, rot, S(28f, 0.6f, 24f, s), ctx.SceneryCtx.Mats.Sidewalk, "CidadelaBase", true);
            ctx.AddBox(stadCenter + Vector3.up * 0.7f, rot, S(18.5f, 0.3f, 14f, s), ctx.SceneryCtx.Mats.FoliageGreen, "CidadelaPitch", false);
            ctx.AddGroundedBox(stadCenter + rot * S(0f, 0f, -9.2f, s), rot, S(24f, 5.2f, 4.0f, s), ctx.SceneryCtx.Mats.BuildingConcrete, "CidadelaStandN", true);
            ctx.AddGroundedBox(stadCenter + rot * S(0f, 0f, 9.2f, s), rot, S(24f, 5.2f, 4.0f, s), ctx.SceneryCtx.Mats.BuildingConcrete, "CidadelaStandS", true);
            ctx.AddGroundedBox(stadCenter + rot * S(-11.6f, 0f, 0f, s), rot, S(4.0f, 5.2f, 16.5f, s), extra.RedAccent, "CidadelaStandW", true);
            ctx.AddGroundedBox(stadCenter + rot * S(11.6f, 0f, 0f, s), rot, S(4.0f, 5.2f, 16.5f, s), ctx.SceneryCtx.Mats.CandongueiroBlue, "CidadelaStandE", true);

            Vector3 pavCenter = c + rot * S(14f, 0f, 0f, s);
            ctx.AddGroundedBox(pavCenter, rot, S(17f, 6.2f, 19f, s), ctx.SceneryCtx.Mats.BodyWhite, "CidadelaPavilhaoBody", true);
            ctx.AddBox(pavCenter + Vector3.up * 7.6f, rot, S(15.5f, 2.8f, 17.5f, s), ctx.SceneryCtx.Mats.RivalSilver, "CidadelaPavilhaoDome", false);
            ctx.AddBox(pavCenter + Vector3.up * 9.5f, rot, S(10.5f, 1.4f, 12.5f, s), ctx.SceneryCtx.Mats.CandongueiroBlue, "CidadelaPavilhaoCrest", false);
        }

        private static void BuildAeroporto4DeFevereiro(
            LandmarkMeshCollector ctx, Vector3 c, Quaternion rot, float s, ExtraMaterials extra)
        {
            ctx.AddGroundedBox(c, rot, S(56f, 0.5f, 30f, s), ctx.SceneryCtx.Mats.BuildingConcrete, "AeroportoApron", true);

            Vector3 termPos = c + rot * S(0f, 0f, -8.0f, s);
            ctx.AddGroundedBox(termPos, rot, S(43f, 8.2f, 10.5f, s), ctx.SceneryCtx.Mats.BodyWhite, "AeroportoTerminalBody", true);
            ctx.AddBox(termPos + rot * S(0f, 4.6f, 5.4f, s), rot, S(40f, 5.8f, 0.45f, s), ctx.SceneryCtx.Mats.GlassBlue, "AeroportoGlassFront", false);
            ctx.AddBox(termPos + rot * S(0f, 8.8f, 0.8f, s), rot, S(46f, 0.9f, 13.8f, s), ctx.SceneryCtx.Mats.RivalSilver, "AeroportoCanopy", false);

            Vector3 towerPos = c + rot * S(-22.5f, 0f, -5.5f, s);
            ctx.AddGroundedBox(towerPos, rot, S(4.6f, 24.0f, 4.6f, s), ctx.SceneryCtx.Mats.BodyWhite, "AeroportoTowerShaft", true);
            ctx.AddBox(towerPos + Vector3.up * 25.5f, rot, S(7.0f, 3.2f, 7.0f, s), ctx.SceneryCtx.Mats.GlassTower, "AeroportoTowerCab", false);
            ctx.AddBox(towerPos + Vector3.up * 27.6f, rot, S(7.6f, 0.8f, 7.6f, s), ctx.SceneryCtx.Mats.RivalSilver, "AeroportoTowerRoof", false);
            ctx.AddBox(towerPos + Vector3.up * 30.2f, rot, new Vector3(0.3f, 4.5f, 0.3f), ctx.SceneryCtx.Mats.PoleMetal, "AeroportoRadarMast", false);

            for (int p = 0; p < 2; p++)
            {
                Vector3 planePos = c + rot * S(-7.5f + p * 20f, 0.5f, 6.2f, s);
                Quaternion planeRot = rot * Quaternion.Euler(0f, 18f - p * 12f, 0f);
                ctx.AddBox(planePos + Vector3.up * 1.9f, planeRot, new Vector3(2.3f, 2.2f, 15.5f), ctx.SceneryCtx.Mats.BodyWhite, "AeroportoPlaneFuselage", false);
                ctx.AddBox(planePos + Vector3.up * 1.6f, planeRot, new Vector3(13.8f, 0.32f, 3.0f), ctx.SceneryCtx.Mats.RivalSilver, "AeroportoPlaneWings", false);
                ctx.AddBox(planePos + planeRot * new Vector3(0f, 3.6f, -6.4f), planeRot, new Vector3(0.32f, 3.4f, 2.3f), extra.RedAccent, "AeroportoPlaneTail", false);
            }
        }

        private static ExtraMaterials LoadExtraMaterials()
        {
            return new ExtraMaterials
            {
                CraneOrange = EnsureMat(CraneOrangeMatPath, new Color(0.91f, 0.36f, 0.02f), 0.1f, 0.32f),
                PalacioOchre = EnsureMat(PalacioOchreMatPath, new Color(0.86f, 0.62f, 0.14f), 0.05f, 0.25f),
                RedAccent = EnsureMat(RedAccentMatPath, new Color(0.82f, 0.16f, 0.16f), 0.05f, 0.28f)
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
