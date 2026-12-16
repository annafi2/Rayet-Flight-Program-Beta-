using System;
using System.Collections.Generic;
using SFS.Parts;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public static class MechazillaCatchCoordinator
    {
        public const double TowerPhysicsKeepAliveRangeMeters = 12000.0;
        public const float StaleHeartbeatTimeoutSeconds = 2.0f;

        public class TowerAnchorState
        {
            public Rocket TowerRocket;
            public FlightComputer TowerComputer;
            public Part AnchorPart;
            public SFS.WorldBase.Planet Planet;
            public double TargetAngleRad;
            public double TerrainHeight;
            public double ArmAltAboveTerrain;
            public double ArmOffsetX;
            public double ArmOffsetY;
            public int TriggerAction;
            public float CatchBoxRadius;
            public bool CatchRequested;
            public bool ArmsTriggered;
            public float LastArmsTriggeredUnscaledTime;
            public float LastHeartbeatUnscaledTime;
        }

        struct StaticTowerGeometryCache
        {
            public bool HasLoadedGeometry;
            public double TowerTopAGL;
            public bool HasAutoArmAngle;
            public double AutoArmAngleRad;
            public bool HasAutoArmTop;
            public double AutoArmTopAGL;
            public double MastMinX;
            public double MastMaxX;
            public double ArmTipX;
            public string GeomSource;
        }

        static readonly Dictionary<FlightComputer, TowerAnchorState> towers = new Dictionary<FlightComputer, TowerAnchorState>();
        static readonly Dictionary<Rocket, StaticTowerGeometryCache> cachedStaticTowerGeom = new Dictionary<Rocket, StaticTowerGeometryCache>();

        public static void RegisterOrUpdateTower(
            FlightComputer towerComputer,
            Rocket towerRocket,
            Part anchorPart,
            SFS.WorldBase.Planet planet,
            double targetAngleRad,
            double terrainHeight,
            double armAltAboveTerrain,
            double armOffsetX,
            double armOffsetY,
            int triggerAction,
            float catchBoxRadius)
        {
            if (towerComputer == null || towerRocket == null || planet == null)
                return;

            if (!towers.TryGetValue(towerComputer, out TowerAnchorState state) || state == null)
            {
                state = new TowerAnchorState
                {
                    TowerComputer = towerComputer,
                    CatchRequested = false,
                    ArmsTriggered = false,
                    LastArmsTriggeredUnscaledTime = -999f
                };
                towers[towerComputer] = state;
            }

            state.TowerRocket = towerRocket;
            state.TowerComputer = towerComputer;
            state.AnchorPart = anchorPart;
            state.Planet = planet;
            state.TargetAngleRad = targetAngleRad;
            state.TerrainHeight = terrainHeight;
            state.ArmAltAboveTerrain = armAltAboveTerrain;
            state.ArmOffsetX = armOffsetX;
            state.ArmOffsetY = armOffsetY;
            state.TriggerAction = triggerAction;
            state.CatchBoxRadius = catchBoxRadius > 0.2f ? catchBoxRadius : 2.5f;
            state.LastHeartbeatUnscaledTime = Time.unscaledTime;
        }

        public static void UnregisterTower(FlightComputer fc)
        {
            if (fc == null) return;
            towers.Remove(fc);
        }

        public static void ClearAll()
        {
            towers.Clear();
            cachedStaticTowerGeom.Clear();
        }

        public static bool TryGetTowerState(FlightComputer fc, out TowerAnchorState state)
        {
            state = null;
            if (fc == null) return false;
            return towers.TryGetValue(fc, out state) && state != null;
        }

        static Double2 GetGlobalRocketPosition(Rocket rocket)
        {
            if (rocket == null || rocket.location == null)
                return Double2.zero;

            if (rocket.physics != null && rocket.physics.PhysicsMode && WorldView.main != null && rocket.rb2d != null)
                return WorldView.ToGlobalPosition(rocket.rb2d.worldCenterOfMass);

            return rocket.location.Value.position;
        }

        static bool IsTowerAlive(TowerAnchorState state)
        {
            if (state == null || state.TowerComputer == null || state.TowerRocket == null || state.Planet == null)
                return false;

            if (Time.unscaledTime - state.LastHeartbeatUnscaledTime > StaleHeartbeatTimeoutSeconds)
                return false;

            return true;
        }

        static bool ContainsTowerKeyword(string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return false;
            return rawName.IndexOf("mechazilla", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("chopstick", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("tower", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("catch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("olm", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static double EstimatePartsVerticalSpanMeters(Rocket candidate)
        {
            if (candidate == null || candidate.partHolder == null || candidate.partHolder.parts == null)
                return 0.0;

            float minY = float.MaxValue;
            float maxY = float.MinValue;
            var parts = candidate.partHolder.parts;
            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.transform == null) continue;
                Vector3 lp = p.transform.localPosition;
                if (lp.y < minY) minY = lp.y;
                if (lp.y > maxY) maxY = lp.y;
            }
            return (minY < float.MaxValue && maxY > float.MinValue) ? Math.Max(0.0, (double)(maxY - minY)) : 0.0;
        }

        static void AccumulateBandSegment(
            double xA,
            double hA,
            double xB,
            double hB,
            double bandMinH,
            double bandMaxH,
            ref bool hasData,
            ref int hitCount,
            ref double minX,
            ref double maxX)
        {
            if (hA >= bandMinH && hA <= bandMaxH)
            {
                hasData = true;
                hitCount++;
                if (xA < minX) minX = xA;
                if (xA > maxX) maxX = xA;
            }
            if (hB >= bandMinH && hB <= bandMaxH)
            {
                hasData = true;
                hitCount++;
                if (xB < minX) minX = xB;
                if (xB > maxX) maxX = xB;
            }

            double dh = hB - hA;
            if (Math.Abs(dh) > 1e-4)
            {
                if ((bandMinH > hA && bandMinH < hB) || (bandMinH > hB && bandMinH < hA))
                {
                    double t = (bandMinH - hA) / dh;
                    double xInt = xA + t * (xB - xA);
                    hasData = true;
                    hitCount++;
                    if (xInt < minX) minX = xInt;
                    if (xInt > maxX) maxX = xInt;
                }
                if ((bandMaxH > hA && bandMaxH < hB) || (bandMaxH > hB && bandMaxH < hA))
                {
                    double t = (bandMaxH - hA) / dh;
                    double xInt = xA + t * (xB - xA);
                    hasData = true;
                    hitCount++;
                    if (xInt < minX) minX = xInt;
                    if (xInt > maxX) maxX = xInt;
                }
            }
        }

        static void AccumulateArmRailSegment(
            double xA,
            double hA,
            double xB,
            double hB,
            double minH,
            double maxH,
            double xThreshold,
            bool isRight,
            ref int hitCount,
            ref double maxArmH)
        {
            if (hA >= minH && hA <= maxH && (isRight ? xA >= xThreshold : xA <= xThreshold))
            {
                hitCount++;
                if (hA > maxArmH) maxArmH = hA;
            }
            if (hB >= minH && hB <= maxH && (isRight ? xB >= xThreshold : xB <= xThreshold))
            {
                hitCount++;
                if (hB > maxArmH) maxArmH = hB;
            }

            double dx = xB - xA;
            if (Math.Abs(dx) > 1e-4 && ((xThreshold > xA && xThreshold < xB) || (xThreshold > xB && xThreshold < xA)))
            {
                double t = (xThreshold - xA) / dx;
                double hInt = hA + t * (hB - hA);
                if (hInt >= minH && hInt <= maxH)
                {
                    hitCount++;
                    if (hInt > maxArmH) maxArmH = hInt;
                }
            }
        }

        static bool ShouldIgnoreVisualRendererName(string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return false;
            return rawName.IndexOf("flame", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("exhaust", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("smoke", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("particle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("plume", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("glow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("shadow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("effect", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("trail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("icon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawName.IndexOf("trigger", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        struct ProjectedSubGeometry
        {
            public string ObjectName;
            public string TypeLabel;
            public List<Double2> Points;
            public bool IsClosedLoop;
            public double MinX;
            public double MaxX;
            public double MinR;
            public double MaxR;
            public double MinH;
            public double MaxH;
            public double Width;
            public double Height;
        }

        static ProjectedSubGeometry BuildSubGeometry(
            string objName,
            string typeLabel,
            List<Double2> projPts,
            bool isClosedLoop)
        {
            double minX = double.MaxValue;
            double maxX = double.MinValue;
            double minR = double.MaxValue;
            double maxR = double.MinValue;
            if (projPts != null)
            {
                for (int i = 0; i < projPts.Count; i++)
                {
                    Double2 p = projPts[i];
                    if (p.x < minX) minX = p.x;
                    if (p.x > maxX) maxX = p.x;
                    if (p.y < minR) minR = p.y;
                    if (p.y > maxR) maxR = p.y;
                }
            }
            if (minX == double.MaxValue)
            {
                minX = 0.0;
                maxX = 0.0;
                minR = 0.0;
                maxR = 0.0;
            }
            return new ProjectedSubGeometry
            {
                ObjectName = string.IsNullOrEmpty(objName) ? "unnamed" : objName,
                TypeLabel = string.IsNullOrEmpty(typeLabel) ? "Unknown" : typeLabel,
                Points = projPts ?? new List<Double2>(),
                IsClosedLoop = isClosedLoop,
                MinX = minX,
                MaxX = maxX,
                MinR = minR,
                MaxR = maxR,
                MinH = 0.0,
                MaxH = 0.0,
                Width = Math.Max(0.0, maxX - minX),
                Height = Math.Max(0.0, maxR - minR)
            };
        }

        static void FinalizeSubGeometryHeights(List<ProjectedSubGeometry> items, double minR)
        {
            if (items == null) return;
            for (int i = 0; i < items.Count; i++)
            {
                ProjectedSubGeometry item = items[i];
                item.MinH = item.MinR - minR;
                item.MaxH = item.MaxR - minR;
                item.Height = Math.Max(0.0, item.MaxH - item.MinH);
                items[i] = item;
            }
        }

        static bool TryDetectMastFromItems(
            List<ProjectedSubGeometry> items,
            double minR,
            double towerSpan,
            bool requireWidthLe35,
            out double mastMinX,
            out double mastMaxX,
            out double bestMastWidth)
        {
            mastMinX = 0.0;
            mastMaxX = 0.0;
            bestMastWidth = double.MaxValue;
            if (items == null || items.Count == 0)
                return false;

            const int MastSliceCount = 8;
            double mastZoneMinH = towerSpan * 0.30;
            double mastZoneMaxH = towerSpan * 0.74;
            double mastSliceStep = (mastZoneMaxH - mastZoneMinH) / MastSliceCount;
            if (mastSliceStep <= 1e-4)
                return false;

            bool[] sliceHas = new bool[MastSliceCount];
            int[] sliceHits = new int[MastSliceCount];
            double[] sliceMinX = new double[MastSliceCount];
            double[] sliceMaxX = new double[MastSliceCount];
            for (int s = 0; s < MastSliceCount; s++)
            {
                sliceMinX[s] = double.MaxValue;
                sliceMaxX[s] = double.MinValue;
            }

            for (int i = 0; i < items.Count; i++)
            {
                ProjectedSubGeometry item = items[i];
                if (item.Points == null || item.Points.Count == 0)
                    continue;
                if (item.Width > 35.0 && item.Height > 35.0)
                    continue;
                if (item.MaxH < towerSpan * 0.35 && item.Width > 30.0)
                    continue;
                if (requireWidthLe35 && item.Width > 35.0)
                    continue;
                if (item.MaxH < mastZoneMinH || item.MinH > mastZoneMaxH)
                    continue;

                List<Double2> pts = item.Points;
                for (int k = 0; k < pts.Count; k++)
                {
                    Double2 pt = pts[k];
                    double h = pt.y - minR;
                    if (h < mastZoneMinH || h > mastZoneMaxH) continue;
                    int s = (int)((h - mastZoneMinH) / mastSliceStep);
                    if (s < 0) s = 0;
                    if (s >= MastSliceCount) s = MastSliceCount - 1;
                    sliceHas[s] = true;
                    sliceHits[s]++;
                    if (pt.x < sliceMinX[s]) sliceMinX[s] = pt.x;
                    if (pt.x > sliceMaxX[s]) sliceMaxX[s] = pt.x;
                }

                if (item.IsClosedLoop && pts.Count >= 2)
                {
                    int n = pts.Count;
                    for (int k = 0; k < n; k++)
                    {
                        Double2 a = pts[k];
                        Double2 b = pts[(k + 1) % n];
                        double hA = a.y - minR;
                        double hB = b.y - minR;
                        for (int s = 0; s < MastSliceCount; s++)
                        {
                            double sMinH = mastZoneMinH + s * mastSliceStep;
                            double sMaxH = sMinH + mastSliceStep;
                            AccumulateBandSegment(a.x, hA, b.x, hB, sMinH, sMaxH, ref sliceHas[s], ref sliceHits[s], ref sliceMinX[s], ref sliceMaxX[s]);
                        }
                    }
                }
                else if (item.Width <= 28.0 && item.MinH <= mastZoneMaxH && item.MaxH >= mastZoneMinH)
                {
                    for (int s = 0; s < MastSliceCount; s++)
                    {
                        double sMinH = mastZoneMinH + s * mastSliceStep;
                        double sMaxH = sMinH + mastSliceStep;
                        AccumulateBandSegment(item.MinX, item.MinH, item.MinX, item.MaxH, sMinH, sMaxH, ref sliceHas[s], ref sliceHits[s], ref sliceMinX[s], ref sliceMaxX[s]);
                        AccumulateBandSegment(item.MaxX, item.MinH, item.MaxX, item.MaxH, sMinH, sMaxH, ref sliceHas[s], ref sliceHits[s], ref sliceMinX[s], ref sliceMaxX[s]);
                    }
                }
            }

            bool mastHasData = false;
            for (int s = 0; s < MastSliceCount; s++)
            {
                if (!sliceHas[s] || sliceHits[s] < 2)
                    continue;
                double w = sliceMaxX[s] - sliceMinX[s];
                if (w >= 3.0 && w < bestMastWidth)
                {
                    bestMastWidth = w;
                    mastMinX = sliceMinX[s];
                    mastMaxX = sliceMaxX[s];
                    mastHasData = true;
                }
            }

            if (!mastHasData)
            {
                for (int s = 0; s < MastSliceCount; s++)
                {
                    if (!sliceHas[s] || sliceHits[s] < 2)
                        continue;
                    double w = sliceMaxX[s] - sliceMinX[s];
                    if (w >= 2.2 && w < bestMastWidth)
                    {
                        bestMastWidth = w;
                        mastMinX = sliceMinX[s];
                        mastMaxX = sliceMaxX[s];
                        mastHasData = true;
                    }
                }
            }

            return mastHasData;
        }

        static void CollectClusterXsFromItems(
            List<ProjectedSubGeometry> items,
            double minR,
            double cMinH,
            double cMaxH,
            bool skipGiant4VertBoxes,
            List<double> xs)
        {
            if (items == null) return;
            const int CutCount = 8;
            for (int i = 0; i < items.Count; i++)
            {
                ProjectedSubGeometry item = items[i];
                if (item.Points == null || item.Points.Count == 0)
                    continue;
                if (item.MaxH < cMinH || item.MinH > cMaxH)
                    continue;
                if (skipGiant4VertBoxes && item.Points.Count <= 4 && item.Width > 45.0 && item.Height > 45.0)
                    continue;
                if (!skipGiant4VertBoxes && item.Width > 45.0)
                    continue;

                List<Double2> pts = item.Points;
                for (int k = 0; k < pts.Count; k++)
                {
                    double h = pts[k].y - minR;
                    if (h >= cMinH && h <= cMaxH)
                        xs.Add(pts[k].x);
                }

                if (item.IsClosedLoop && pts.Count >= 2 && (pts.Count > 4 || item.Width <= 45.0))
                {
                    int n = pts.Count;
                    for (int k = 0; k < n; k++)
                    {
                        Double2 a = pts[k];
                        Double2 b = pts[(k + 1) % n];
                        double hA = a.y - minR;
                        double hB = b.y - minR;
                        double dh = hB - hA;
                        if (Math.Abs(dh) > 1e-4)
                        {
                            for (int c = 0; c < CutCount; c++)
                            {
                                double ch = cMinH + (cMaxH - cMinH) * (c / (double)(CutCount - 1));
                                if ((ch > hA && ch < hB) || (ch > hB && ch < hA))
                                {
                                    double t = (ch - hA) / dh;
                                    xs.Add(a.x + t * (b.x - a.x));
                                }
                            }
                        }
                    }
                }
            }
        }

        static bool TryDetectMastByDenseColumnCluster(
            List<ProjectedSubGeometry> colliderItems,
            List<ProjectedSubGeometry> meshItems,
            double minR,
            double towerSpan,
            out double mastMinX,
            out double mastMaxX)
        {
            mastMinX = 0.0;
            mastMaxX = 0.0;
            double cMinH = towerSpan * 0.35;
            double cMaxH = towerSpan * 0.72;
            List<double> xs = new List<double>(128);

            CollectClusterXsFromItems(meshItems, minR, cMinH, cMaxH, true, xs);
            CollectClusterXsFromItems(colliderItems, minR, cMinH, cMaxH, true, xs);
            if (xs.Count < 2)
            {
                xs.Clear();
                CollectClusterXsFromItems(meshItems, minR, cMinH, cMaxH, false, xs);
                CollectClusterXsFromItems(colliderItems, minR, cMinH, cMaxH, false, xs);
            }
            if (xs.Count < 2)
                return false;

            xs.Sort();
            double medianX = 0.5 * (xs[(xs.Count - 1) / 2] + xs[xs.Count / 2]);
            List<double> inRange = new List<double>(xs.Count);
            for (int i = 0; i < xs.Count; i++)
            {
                if (xs[i] >= medianX - 18.0 && xs[i] <= medianX + 18.0)
                    inRange.Add(xs[i]);
            }
            if (inRange.Count < 2)
                return false;

            double cMinX = inRange[0];
            double cMaxX = inRange[inRange.Count - 1];
            if (cMaxX - cMinX > 24.0)
            {
                int bestCount = 0;
                double bestWidth = double.MaxValue;
                int rightIdx = 0;
                for (int leftIdx = 0; leftIdx < inRange.Count; leftIdx++)
                {
                    while (rightIdx + 1 < inRange.Count && (inRange[rightIdx + 1] - inRange[leftIdx]) <= 22.0)
                        rightIdx++;
                    int cnt = rightIdx - leftIdx + 1;
                    double w = inRange[rightIdx] - inRange[leftIdx];
                    if (cnt > bestCount || (cnt == bestCount && w < bestWidth))
                    {
                        bestCount = cnt;
                        bestWidth = w;
                        cMinX = inRange[leftIdx];
                        cMaxX = inRange[rightIdx];
                    }
                }
            }

            double finalW = cMaxX - cMinX;
            if (finalW >= 2.0 && finalW <= 28.0)
            {
                mastMinX = cMinX;
                mastMaxX = cMaxX;
                return true;
            }
            return false;
        }

        static void ExtractArmCandidatesFromSource(
            List<ProjectedSubGeometry> items,
            double minR,
            double upperMinH,
            double upperMaxH,
            double mastMinX,
            double mastMaxX,
            out double rightTipX,
            out double rightOverhang,
            out double leftTipX,
            out double leftOverhang)
        {
            rightTipX = 0.0;
            rightOverhang = 0.0;
            leftTipX = 0.0;
            leftOverhang = 0.0;
            if (items == null || items.Count == 0)
                return;

            List<double> rightXs = new List<double>(64);
            List<double> leftXs = new List<double>(64);
            double upperSpan = upperMaxH - upperMinH;
            double[] cuts = new double[]
            {
                upperMinH,
                upperMinH + upperSpan * 0.25,
                upperMinH + upperSpan * 0.50,
                upperMinH + upperSpan * 0.75,
                upperMaxH
            };

            for (int i = 0; i < items.Count; i++)
            {
                ProjectedSubGeometry item = items[i];
                if (item.Points == null || item.Points.Count == 0)
                    continue;
                if (item.Width > 45.0 && item.Height > 45.0)
                    continue;
                if (item.MaxH < upperMinH || item.MinH > upperMaxH)
                    continue;

                List<Double2> pts = item.Points;
                for (int k = 0; k < pts.Count; k++)
                {
                    Double2 pt = pts[k];
                    double h = pt.y - minR;
                    if (h < upperMinH || h > upperMaxH) continue;
                    if (pt.x > mastMaxX + 2.0) rightXs.Add(pt.x);
                    else if (pt.x < mastMinX - 2.0) leftXs.Add(pt.x);
                }

                if (item.IsClosedLoop && pts.Count >= 2)
                {
                    int n = pts.Count;
                    for (int k = 0; k < n; k++)
                    {
                        Double2 a = pts[k];
                        Double2 b = pts[(k + 1) % n];
                        double hA = a.y - minR;
                        double hB = b.y - minR;
                        double dh = hB - hA;
                        if (Math.Abs(dh) > 1e-4)
                        {
                            for (int c = 0; c < cuts.Length; c++)
                            {
                                double ch = cuts[c];
                                if ((ch > hA && ch < hB) || (ch > hB && ch < hA))
                                {
                                    double t = (ch - hA) / dh;
                                    double xInt = a.x + t * (b.x - a.x);
                                    if (xInt > mastMaxX + 2.0) rightXs.Add(xInt);
                                    else if (xInt < mastMinX - 2.0) leftXs.Add(xInt);
                                }
                            }
                        }
                    }
                }
            }

            if (rightXs.Count > 0)
            {
                rightXs.Sort();
                rightTipX = rightXs[(int)Math.Floor((rightXs.Count - 1) * 0.95)];
                rightOverhang = rightTipX - mastMaxX;
            }

            if (leftXs.Count > 0)
            {
                leftXs.Sort();
                leftTipX = leftXs[(int)Math.Floor((leftXs.Count - 1) * 0.05)];
                leftOverhang = mastMinX - leftTipX;
            }
        }

        static bool ComputeArmTopHeight98(
            List<ProjectedSubGeometry> items,
            double minR,
            double towerSpan,
            double minH,
            double maxH,
            double xThresh,
            bool isRight,
            out double armTopH)
        {
            armTopH = 0.0;
            if (items == null || items.Count == 0)
                return false;

            List<double> armTopHs = new List<double>(64);
            int hits = 0;
            double loopMaxH = 0.0;

            for (int i = 0; i < items.Count; i++)
            {
                ProjectedSubGeometry item = items[i];
                if (item.Points == null || item.Points.Count == 0)
                    continue;
                if (item.Width > 45.0 && item.Height > 45.0)
                    continue;
                if (item.MaxH < minH || item.MinH > maxH)
                    continue;

                List<Double2> pts = item.Points;
                for (int k = 0; k < pts.Count; k++)
                {
                    Double2 pt = pts[k];
                    double h = pt.y - minR;
                    if (h >= minH && h <= maxH && (isRight ? pt.x >= xThresh : pt.x <= xThresh))
                        armTopHs.Add(h);
                }

                if (item.IsClosedLoop && pts.Count >= 2)
                {
                    int n = pts.Count;
                    for (int k = 0; k < n; k++)
                    {
                        Double2 a = pts[k];
                        Double2 b = pts[(k + 1) % n];
                        AccumulateArmRailSegment(a.x, a.y - minR, b.x, b.y - minR, minH, maxH, xThresh, isRight, ref hits, ref loopMaxH);
                    }
                }
            }

            if (armTopHs.Count >= 2)
            {
                armTopHs.Sort();
                double p98H = armTopHs[(int)Math.Floor((armTopHs.Count - 1) * 0.98)];
                if (p98H >= towerSpan * 0.65)
                {
                    armTopH = p98H;
                    return true;
                }
            }

            if (hits >= 2 && loopMaxH >= towerSpan * 0.65)
            {
                armTopH = loopMaxH;
                return true;
            }

            return false;
        }

        static string BuildAutoArmFailureDiagSummary(
            List<ProjectedSubGeometry> colliderItems,
            List<ProjectedSubGeometry> meshItems)
        {
            List<ProjectedSubGeometry> all = new List<ProjectedSubGeometry>(
                (colliderItems != null ? colliderItems.Count : 0) +
                (meshItems != null ? meshItems.Count : 0));
            if (colliderItems != null) all.AddRange(colliderItems);
            if (meshItems != null) all.AddRange(meshItems);
            if (all.Count == 0) return "";

            all.Sort(delegate (ProjectedSubGeometry a, ProjectedSubGeometry b)
            {
                double areaA = Math.Max(1.0, a.Width) * Math.Max(1.0, a.Height);
                double areaB = Math.Max(1.0, b.Width) * Math.Max(1.0, b.Height);
                int cmp = areaB.CompareTo(areaA);
                if (cmp != 0) return cmp;
                return b.MaxH.CompareTo(a.MaxH);
            });

            int count = Math.Min(6, all.Count);
            List<string> parts = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                ProjectedSubGeometry it = all[i];
                string safeName = string.IsNullOrEmpty(it.ObjectName)
                    ? "unnamed"
                    : it.ObjectName.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
                if (safeName.Length > 28) safeName = safeName.Substring(0, 28);
                parts.Add($"{i + 1}:{safeName}({it.TypeLabel}) x=[{it.MinX:F1}..{it.MaxX:F1}] h=[{it.MinH:F1}..{it.MaxH:F1}]");
            }
            return string.Join(" ; ", parts.ToArray());
        }

        static bool AnalyzeLoadedStaticTowerGeometry(
            Rocket tower,
            double refAngleRad,
            double safeRadius,
            out double towerSpan,
            out bool hasAutoArmAngle,
            out double autoArmAngleRad,
            out bool hasAutoArmTop,
            out double autoArmTopAGL,
            out double mastMinXOut,
            out double mastMaxXOut,
            out double armTipXOut,
            out string geomSourceOut,
            out string diagSummaryOut)
        {
            towerSpan = 0.0;
            hasAutoArmAngle = false;
            autoArmAngleRad = refAngleRad;
            hasAutoArmTop = false;
            autoArmTopAGL = 0.0;
            mastMinXOut = 0.0;
            mastMaxXOut = 0.0;
            armTipXOut = 0.0;
            geomSourceOut = "Hybrid";
            diagSummaryOut = "";
            if (tower == null || WorldView.main == null)
                return false;

            Double2 refUp = new Double2(Math.Cos(refAngleRad), Math.Sin(refAngleRad));
            Double2 refRight = new Double2(refUp.y, -refUp.x);

            double colMinR = double.MaxValue;
            double colMaxR = -1.0;
            List<ProjectedSubGeometry> colliderItems = new List<ProjectedSubGeometry>();
            Collider2D[] cols = tower.GetComponentsInChildren<Collider2D>(false);
            if (cols != null && cols.Length > 0)
            {
                for (int i = 0; i < cols.Length; i++)
                {
                    Collider2D col = cols[i];
                    if (col == null || !col.enabled || col.isTrigger || !col.gameObject.activeInHierarchy)
                        continue;

                    string colObjName = col.gameObject.name;
                    if (col is PolygonCollider2D poly)
                    {
                        int pathCount = poly.pathCount;
                        Vector2 off = poly.offset;
                        for (int p = 0; p < pathCount; p++)
                        {
                            Vector2[] pts = poly.GetPath(p);
                            if (pts == null || pts.Length < 2) continue;
                            List<Double2> proj = new List<Double2>(pts.Length);
                            for (int k = 0; k < pts.Length; k++)
                            {
                                Vector3 wp = poly.transform.TransformPoint(new Vector3(pts[k].x + off.x, pts[k].y + off.y, 0f));
                                Double2 gPos = WorldView.ToGlobalPosition(new Vector2(wp.x, wp.y));
                                double r = gPos.magnitude;
                                double x = Double2.Dot(gPos, refRight);
                                if (r < colMinR) colMinR = r;
                                if (r > colMaxR) colMaxR = r;
                                proj.Add(new Double2(x, r));
                            }
                            colliderItems.Add(BuildSubGeometry(colObjName, "PolyCol", proj, true));
                        }
                    }
                    else if (col is BoxCollider2D box)
                    {
                        Vector2 half = box.size * 0.5f;
                        Vector2 off = box.offset;
                        Vector3[] worldCorners = new Vector3[]
                        {
                            box.transform.TransformPoint(new Vector3(off.x - half.x, off.y - half.y, 0f)),
                            box.transform.TransformPoint(new Vector3(off.x + half.x, off.y - half.y, 0f)),
                            box.transform.TransformPoint(new Vector3(off.x + half.x, off.y + half.y, 0f)),
                            box.transform.TransformPoint(new Vector3(off.x - half.x, off.y + half.y, 0f))
                        };
                        List<Double2> proj = new List<Double2>(4);
                        for (int k = 0; k < worldCorners.Length; k++)
                        {
                            Double2 gPos = WorldView.ToGlobalPosition(new Vector2(worldCorners[k].x, worldCorners[k].y));
                            double r = gPos.magnitude;
                            double x = Double2.Dot(gPos, refRight);
                            if (r < colMinR) colMinR = r;
                            if (r > colMaxR) colMaxR = r;
                            proj.Add(new Double2(x, r));
                        }
                        colliderItems.Add(BuildSubGeometry(colObjName, "BoxCol", proj, true));
                    }
                    else
                    {
                        Bounds b = col.bounds;
                        Vector2[] corners = new Vector2[]
                        {
                            new Vector2(b.min.x, b.min.y),
                            new Vector2(b.max.x, b.min.y),
                            new Vector2(b.max.x, b.max.y),
                            new Vector2(b.min.x, b.max.y)
                        };
                        List<Double2> proj = new List<Double2>(4);
                        for (int k = 0; k < corners.Length; k++)
                        {
                            Double2 gPos = WorldView.ToGlobalPosition(corners[k]);
                            double r = gPos.magnitude;
                            double x = Double2.Dot(gPos, refRight);
                            if (r < colMinR) colMinR = r;
                            if (r > colMaxR) colMaxR = r;
                            proj.Add(new Double2(x, r));
                        }
                        colliderItems.Add(BuildSubGeometry(colObjName, col.GetType().Name, proj, true));
                    }
                }
            }
            double colSpan = (colMaxR > 0.0 && colMinR < double.MaxValue) ? (colMaxR - colMinR) : 0.0;

            double meshMinR = double.MaxValue;
            double meshMaxR = -1.0;
            List<ProjectedSubGeometry> meshItems = new List<ProjectedSubGeometry>();
            int totalMeshPts = 0;

            MeshRenderer[] meshRenderers = tower.GetComponentsInChildren<MeshRenderer>(false);
            if (meshRenderers != null && meshRenderers.Length > 0)
            {
                for (int i = 0; i < meshRenderers.Length; i++)
                {
                    MeshRenderer mr = meshRenderers[i];
                    if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy)
                        continue;
                    if (ShouldIgnoreVisualRendererName(mr.gameObject.name))
                        continue;

                    try
                    {
                        Material mat = mr.sharedMaterial;
                        if (mat != null && mat.HasProperty("_Color") && mat.color.a < 0.05f)
                            continue;
                    }
                    catch { }

                    string mrObjName = mr.gameObject.name;
                    MeshFilter mf = mr.GetComponent<MeshFilter>();
                    Mesh mesh = (mf != null) ? mf.sharedMesh : null;
                    if (mesh != null && mesh.isReadable && mesh.vertexCount > 0)
                    {
                        Vector3[] verts = mesh.vertices;
                        int step = Math.Max(1, verts.Length / 256);
                        Transform xf = mf.transform;
                        List<Double2> proj = new List<Double2>(Math.Min(256, verts.Length));
                        for (int v = 0; v < verts.Length; v += step)
                        {
                            Vector3 wp = xf.TransformPoint(verts[v]);
                            Double2 gPos = WorldView.ToGlobalPosition(new Vector2(wp.x, wp.y));
                            double r = gPos.magnitude;
                            double x = Double2.Dot(gPos, refRight);
                            if (r < meshMinR) meshMinR = r;
                            if (r > meshMaxR) meshMaxR = r;
                            proj.Add(new Double2(x, r));
                        }
                        totalMeshPts += proj.Count;
                        if (proj.Count >= 2)
                            meshItems.Add(BuildSubGeometry(mrObjName, "MeshVerts", proj, false));
                    }
                    else
                    {
                        Bounds b = mr.bounds;
                        Vector2[] corners = new Vector2[]
                        {
                            new Vector2(b.min.x, b.min.y),
                            new Vector2(b.max.x, b.min.y),
                            new Vector2(b.max.x, b.max.y),
                            new Vector2(b.min.x, b.max.y)
                        };
                        List<Double2> proj = new List<Double2>(4);
                        for (int k = 0; k < corners.Length; k++)
                        {
                            Double2 gPos = WorldView.ToGlobalPosition(corners[k]);
                            double r = gPos.magnitude;
                            double x = Double2.Dot(gPos, refRight);
                            if (r < meshMinR) meshMinR = r;
                            if (r > meshMaxR) meshMaxR = r;
                            proj.Add(new Double2(x, r));
                        }
                        totalMeshPts += proj.Count;
                        meshItems.Add(BuildSubGeometry(mrObjName, "MeshBounds", proj, true));
                    }
                }
            }

            SpriteRenderer[] spriteRenderers = tower.GetComponentsInChildren<SpriteRenderer>(false);
            if (spriteRenderers != null && spriteRenderers.Length > 0)
            {
                for (int i = 0; i < spriteRenderers.Length; i++)
                {
                    SpriteRenderer sr = spriteRenderers[i];
                    if (sr == null || !sr.enabled || !sr.gameObject.activeInHierarchy)
                        continue;
                    if (sr.color.a < 0.05f)
                        continue;
                    if (ShouldIgnoreVisualRendererName(sr.gameObject.name))
                        continue;

                    Bounds b = sr.bounds;
                    Vector2[] corners = new Vector2[]
                    {
                        new Vector2(b.min.x, b.min.y),
                        new Vector2(b.max.x, b.min.y),
                        new Vector2(b.max.x, b.max.y),
                        new Vector2(b.min.x, b.max.y)
                    };
                    List<Double2> proj = new List<Double2>(4);
                    for (int k = 0; k < corners.Length; k++)
                    {
                        Double2 gPos = WorldView.ToGlobalPosition(corners[k]);
                        double r = gPos.magnitude;
                        double x = Double2.Dot(gPos, refRight);
                        if (r < meshMinR) meshMinR = r;
                        if (r > meshMaxR) meshMaxR = r;
                        proj.Add(new Double2(x, r));
                    }
                    totalMeshPts += proj.Count;
                    meshItems.Add(BuildSubGeometry(sr.gameObject.name, "Sprite", proj, true));
                }
            }

            double meshSpan = (meshMaxR > 0.0 && meshMinR < double.MaxValue) ? (meshMaxR - meshMinR) : 0.0;

            double minR;
            if (colliderItems.Count > 0 && colSpan >= 18.0)
            {
                minR = colMinR;
                towerSpan = colSpan;
            }
            else if (totalMeshPts >= 4 && meshItems.Count > 0 && meshSpan >= 18.0)
            {
                minR = meshMinR;
                towerSpan = meshSpan;
            }
            else
            {
                return false;
            }

            FinalizeSubGeometryHeights(colliderItems, minR);
            FinalizeSubGeometryHeights(meshItems, minR);

            bool mastHasData = false;
            double mastMinX = 0.0;
            double mastMaxX = 0.0;
            double bestMastWidth = double.MaxValue;

            if (colliderItems.Count > 0 && colSpan >= 18.0)
            {
                mastHasData = TryDetectMastFromItems(
                    colliderItems, minR, towerSpan, false,
                    out mastMinX, out mastMaxX, out bestMastWidth);
            }

            if ((!mastHasData || bestMastWidth > 28.0) && meshItems.Count > 0)
            {
                if (TryDetectMastFromItems(
                        meshItems, minR, towerSpan, true,
                        out double meshMastMinX, out double meshMastMaxX, out double meshMastWidth) &&
                    (!mastHasData || meshMastWidth < bestMastWidth))
                {
                    mastHasData = true;
                    mastMinX = meshMastMinX;
                    mastMaxX = meshMastMaxX;
                    bestMastWidth = meshMastWidth;
                    geomSourceOut = "MeshMast";
                }
            }

            if (!mastHasData || bestMastWidth > 28.0)
            {
                if (TryDetectMastByDenseColumnCluster(
                        colliderItems, meshItems, minR, towerSpan,
                        out double clusterMinX, out double clusterMaxX))
                {
                    double clusterW = clusterMaxX - clusterMinX;
                    if (!mastHasData || clusterW < bestMastWidth)
                    {
                        mastHasData = true;
                        mastMinX = clusterMinX;
                        mastMaxX = clusterMaxX;
                        bestMastWidth = clusterW;
                        geomSourceOut = "ClusterMast";
                    }
                }
            }

            mastMinXOut = mastHasData ? mastMinX : 0.0;
            mastMaxXOut = mastHasData ? mastMaxX : 0.0;

            if (mastHasData)
            {
                double upperMinH = towerSpan * 0.76;
                double upperMaxH = towerSpan * 0.96;

                ExtractArmCandidatesFromSource(
                    meshItems, minR, upperMinH, upperMaxH, mastMinX, mastMaxX,
                    out double rightTipX, out double rightOverhang, out double leftTipX, out double leftOverhang);

                bool usedMeshArm = Math.Max(rightOverhang, leftOverhang) >= 6.0;
                if (!usedMeshArm && colliderItems.Count > 0)
                {
                    ExtractArmCandidatesFromSource(
                        colliderItems, minR, upperMinH, upperMaxH, mastMinX, mastMaxX,
                        out rightTipX, out rightOverhang, out leftTipX, out leftOverhang);
                }

                double safeR = Math.Max(1.0, safeRadius);
                double armRailMinH = towerSpan * 0.72;
                double armRailMaxH = towerSpan * 0.96;

                if (rightOverhang >= 6.0 && rightOverhang >= leftOverhang)
                {
                    double armLocalX = mastMaxX + rightOverhang * 0.48;
                    autoArmAngleRad = refAngleRad - (armLocalX / safeR);
                    hasAutoArmAngle = true;
                    armTipXOut = rightTipX;

                    double xThresh = mastMaxX + Math.Max(4.0, rightOverhang * 0.25);
                    if (ComputeArmTopHeight98(meshItems, minR, towerSpan, armRailMinH, armRailMaxH, xThresh, true, out double armH) ||
                        ComputeArmTopHeight98(colliderItems, minR, towerSpan, armRailMinH, armRailMaxH, xThresh, true, out armH))
                    {
                        autoArmTopAGL = armH;
                        hasAutoArmTop = true;
                    }
                }
                else if (leftOverhang >= 6.0 && leftOverhang > rightOverhang)
                {
                    double armLocalX = mastMinX - leftOverhang * 0.48;
                    autoArmAngleRad = refAngleRad - (armLocalX / safeR);
                    hasAutoArmAngle = true;
                    armTipXOut = leftTipX;

                    double xThresh = mastMinX - Math.Max(4.0, leftOverhang * 0.25);
                    if (ComputeArmTopHeight98(meshItems, minR, towerSpan, armRailMinH, armRailMaxH, xThresh, false, out double armH) ||
                        ComputeArmTopHeight98(colliderItems, minR, towerSpan, armRailMinH, armRailMaxH, xThresh, false, out armH))
                    {
                        autoArmTopAGL = armH;
                        hasAutoArmTop = true;
                    }
                }
            }

            if (!hasAutoArmAngle)
            {
                diagSummaryOut = BuildAutoArmFailureDiagSummary(colliderItems, meshItems);
            }

            return true;
        }

        static bool ComputeLoadedBoundsMinMaxRadius(Rocket candidate, out double minR, out double maxR)
        {
            minR = double.MaxValue;
            maxR = -1.0;
            if (candidate == null || WorldView.main == null)
                return false;

            Collider2D[] cols = candidate.GetComponentsInChildren<Collider2D>(true);
            if (cols != null && cols.Length > 0)
            {
                for (int i = 0; i < cols.Length; i++)
                {
                    Collider2D col = cols[i];
                    if (col == null || !col.enabled || col.isTrigger) continue;
                    Bounds b = col.bounds;
                    for (int cx = 0; cx < 2; cx++)
                    {
                        float px = cx == 0 ? b.min.x : b.max.x;
                        for (int cy = 0; cy < 2; cy++)
                        {
                            float py = cy == 0 ? b.min.y : b.max.y;
                            Double2 gPos = WorldView.ToGlobalPosition(new Vector2(px, py));
                            double rPt = gPos.magnitude;
                            if (rPt > maxR) maxR = rPt;
                            if (rPt < minR) minR = rPt;
                        }
                    }
                }
            }

            if (maxR < 0.0)
            {
                Renderer[] rends = candidate.GetComponentsInChildren<Renderer>(true);
                if (rends != null && rends.Length > 0)
                {
                    for (int i = 0; i < rends.Length; i++)
                    {
                        Renderer rend = rends[i];
                        if (rend == null || !rend.enabled) continue;
                        Bounds b = rend.bounds;
                        for (int cx = 0; cx < 2; cx++)
                        {
                            float px = cx == 0 ? b.min.x : b.max.x;
                            for (int cy = 0; cy < 2; cy++)
                            {
                                float py = cy == 0 ? b.min.y : b.max.y;
                                Double2 gPos = WorldView.ToGlobalPosition(new Vector2(px, py));
                                double rPt = gPos.magnitude;
                                if (rPt > maxR) maxR = rPt;
                                if (rPt < minR) minR = rPt;
                            }
                        }
                    }
                }
            }

            return maxR > 0.0 && minR < double.MaxValue && maxR > minR;
        }

        public static void ComputeStaticTowerGeometry(
            Rocket tower,
            SFS.WorldBase.Planet planet,
            double refAngleRad,
            double planetRadius,
            out double towerTopAGL,
            out bool hasAutoArmAngle,
            out double autoArmAngleRad)
        {
            ComputeStaticTowerGeometry(
                tower,
                planet,
                refAngleRad,
                planetRadius,
                out towerTopAGL,
                out hasAutoArmAngle,
                out autoArmAngleRad,
                out _,
                out _);
        }

        public static void ComputeStaticTowerGeometry(
            Rocket tower,
            SFS.WorldBase.Planet planet,
            double refAngleRad,
            double planetRadius,
            out double towerTopAGL,
            out bool hasAutoArmAngle,
            out double autoArmAngleRad,
            out bool hasAutoArmTop,
            out double autoArmTopAGL)
        {
            towerTopAGL = 125.0;
            hasAutoArmAngle = false;
            autoArmAngleRad = refAngleRad;
            hasAutoArmTop = false;
            autoArmTopAGL = 0.0;
            if (tower == null)
                return;

            if (cachedStaticTowerGeom.TryGetValue(tower, out StaticTowerGeometryCache cached) && cached.HasLoadedGeometry)
            {
                towerTopAGL = cached.TowerTopAGL;
                hasAutoArmAngle = cached.HasAutoArmAngle;
                autoArmAngleRad = cached.AutoArmAngleRad;
                hasAutoArmTop = cached.HasAutoArmTop;
                autoArmTopAGL = cached.AutoArmTopAGL;
                return;
            }

            if (tower.physics == null || tower.physics.PhysicsMode)
            {
                double safeRadius = Math.Max(1.0, planetRadius);
                if (AnalyzeLoadedStaticTowerGeometry(
                    tower,
                    refAngleRad,
                    safeRadius,
                    out double towerSpan,
                    out bool detectedArm,
                    out double detectedArmAngle,
                    out bool detectedArmTop,
                    out double detectedArmTopAGL,
                    out double mastMinX,
                    out double mastMaxX,
                    out double armTipX,
                    out string geomSource,
                    out string diagSummary))
                {
                    towerTopAGL = towerSpan;
                    hasAutoArmAngle = detectedArm;
                    autoArmAngleRad = detectedArmAngle;
                    hasAutoArmTop = detectedArmTop;
                    autoArmTopAGL = detectedArmTopAGL;

                    cachedStaticTowerGeom[tower] = new StaticTowerGeometryCache
                    {
                        HasLoadedGeometry = true,
                        TowerTopAGL = towerTopAGL,
                        HasAutoArmAngle = hasAutoArmAngle,
                        AutoArmAngleRad = autoArmAngleRad,
                        HasAutoArmTop = hasAutoArmTop,
                        AutoArmTopAGL = autoArmTopAGL,
                        MastMinX = mastMinX,
                        MastMaxX = mastMaxX,
                        ArmTipX = armTipX,
                        GeomSource = geomSource
                    };

                    double armOffM = hasAutoArmAngle
                        ? -SfsReflectionHelper.WrapAngleRadians(autoArmAngleRad - refAngleRad) * safeRadius
                        : 0.0;
                    double armTopForLog = hasAutoArmTop ? autoArmTopAGL : (towerTopAGL * 0.935);
                    string tName = !string.IsNullOrEmpty(tower.rocketName) ? tower.rocketName : tower.name;
                    Debug.Log($"[SFSFlightProgram][Mechazilla] Static tower '{tName}' cached ({geomSource}): TowerTop={towerTopAGL:F1}m | ArmTop={armTopForLog:F1}m | Mast=[{mastMinX:F1},{mastMaxX:F1}] | ArmTip={armTipX:F1}m | AutoArm={hasAutoArmAngle} (ArmX={armOffM:F1}m)");
                    if (!hasAutoArmAngle && !string.IsNullOrEmpty(diagSummary))
                    {
                        Debug.LogWarning($"[SFSFlightProgram][Mechazilla] Static tower '{tName}' AutoArm=False diag top6: {diagSummary}");
                    }
                }
            }
        }

        public static double ComputeStaticTowerTopAGL(Rocket tower, SFS.WorldBase.Planet planet, double planetRadius)
        {
            ComputeStaticTowerGeometry(tower, planet, Math.PI * 0.5, planetRadius, out double towerTopAGL, out _, out _, out _, out _);
            return towerTopAGL;
        }

        public static bool TryGetCachedStaticTowerGeometry(
            Rocket tower,
            double refAngleRad,
            double planetRadius,
            out double towerTopAGL,
            out double armTopAGL,
            out double armOffsetX,
            out double mastMinX,
            out double mastMaxX,
            out double armTipX,
            out bool hasAutoArmAngle)
        {
            towerTopAGL = 0.0;
            armTopAGL = 0.0;
            armOffsetX = 0.0;
            mastMinX = 0.0;
            mastMaxX = 0.0;
            armTipX = 0.0;
            hasAutoArmAngle = false;
            if (tower == null)
                return false;

            if (!cachedStaticTowerGeom.TryGetValue(tower, out StaticTowerGeometryCache cached) || !cached.HasLoadedGeometry)
                return false;

            double safeRadius = Math.Max(1.0, planetRadius);
            towerTopAGL = cached.TowerTopAGL;
            armTopAGL = cached.HasAutoArmTop ? cached.AutoArmTopAGL : (cached.TowerTopAGL * 0.935);
            hasAutoArmAngle = cached.HasAutoArmAngle;
            armOffsetX = cached.HasAutoArmAngle
                ? -SfsReflectionHelper.WrapAngleRadians(cached.AutoArmAngleRad - refAngleRad) * safeRadius
                : 0.0;
            mastMinX = cached.MastMinX;
            mastMaxX = cached.MastMaxX;
            armTipX = cached.ArmTipX;
            return true;
        }

        public static bool TryFindNearbyStaticTower(
            Rocket catchingRocket,
            SFS.WorldBase.Planet planet,
            double targetAngleRad,
            double planetRadius,
            out Rocket towerRocket,
            out double towerTopAGL)
        {
            return TryFindNearbyStaticTower(
                catchingRocket,
                planet,
                targetAngleRad,
                planetRadius,
                out towerRocket,
                out towerTopAGL,
                out _,
                out _,
                out _,
                out _);
        }

        public static bool TryFindNearbyStaticTower(
            Rocket catchingRocket,
            SFS.WorldBase.Planet planet,
            double targetAngleRad,
            double planetRadius,
            out Rocket towerRocket,
            out double towerTopAGL,
            out bool hasAutoArmAngle,
            out double autoArmAngleRad)
        {
            return TryFindNearbyStaticTower(
                catchingRocket,
                planet,
                targetAngleRad,
                planetRadius,
                out towerRocket,
                out towerTopAGL,
                out hasAutoArmAngle,
                out autoArmAngleRad,
                out _,
                out _);
        }

        static bool IsRocketControlledByNonTowerFlightComputer(Rocket candidate)
        {
            if (candidate == null)
                return false;

            var computers = FlightComputerManager.ActiveComputers;
            for (int i = 0; i < computers.Count; i++)
            {
                FlightComputer fc = computers[i];
                if (fc == null || fc.IsMechazillaTowerActive)
                    continue;
                if (!(fc.IsRunning || fc.IsArmedWaiting || fc.IsCatchModeActive || fc.IsAutoLandCompleted || fc.HasFinishedProgram))
                    continue;
                if (fc.GetControlledRocket() == candidate)
                    return true;
            }
            return false;
        }

        public static bool TryFindNearbyStaticTower(
            Rocket catchingRocket,
            SFS.WorldBase.Planet planet,
            double targetAngleRad,
            double planetRadius,
            out Rocket towerRocket,
            out double towerTopAGL,
            out bool hasAutoArmAngle,
            out double autoArmAngleRad,
            out bool hasAutoArmTop,
            out double autoArmTopAGL)
        {
            towerRocket = null;
            towerTopAGL = 125.0;
            hasAutoArmAngle = false;
            autoArmAngleRad = targetAngleRad;
            hasAutoArmTop = false;
            autoArmTopAGL = 0.0;

            if (planet == null || GameManager.main == null || GameManager.main.rockets == null)
                return false;

            double safeRadius = Math.Max(1.0, planetRadius);
            var rockets = GameManager.main.rockets;
            Rocket bestCandidate = null;
            double bestHorizDist = 350.0;
            double bestCandidateSpan = -1.0;

            for (int i = 0; i < rockets.Count; i++)
            {
                Rocket r = rockets[i];
                if (r == null || r == catchingRocket || r.location == null)
                    continue;
                if (MechazillaCatchClamp.TryGetActiveClamp(r, out _))
                    continue;
                if (IsRocketControlledByNonTowerFlightComputer(r))
                    continue;

                Location loc = r.location.Value;
                if (loc.planet != planet)
                    continue;

                Double2 rVel = (r.physics != null && r.physics.PhysicsMode && WorldView.main != null && r.rb2d != null)
                    ? WorldView.ToGlobalVelocity(r.rb2d.linearVelocity)
                    : loc.velocity;
                if (rVel.magnitude >= 12.0)
                    continue;

                Double2 rPos = GetGlobalRocketPosition(r);
                double rMag = rPos.magnitude;
                if (rMag < 1.0) continue;

                double rAngleRad = Math.Atan2(rPos.y, rPos.x);
                double dAngle = SfsReflectionHelper.WrapAngleRadians(rAngleRad - targetAngleRad);
                double horizDist = Math.Abs(dAngle) * safeRadius;
                if (horizDist > 350.0)
                    continue;

                bool hasNameMatch = ContainsTowerKeyword(r.rocketName) || ContainsTowerKeyword(r.name);
                if (!hasNameMatch && r.partHolder != null && r.partHolder.parts != null)
                {
                    var parts = r.partHolder.parts;
                    for (int pIdx = 0; pIdx < parts.Count; pIdx++)
                    {
                        Part part = parts[pIdx];
                        if (part != null && ContainsTowerKeyword(part.name))
                        {
                            hasNameMatch = true;
                            break;
                        }
                    }
                }

                float massT = 0f;
                try
                {
                    if (r.mass != null)
                        massT = r.mass.GetMass();
                }
                catch { }

                double worldSpan = 0.0;
                if (cachedStaticTowerGeom.TryGetValue(r, out StaticTowerGeometryCache rCached) && rCached.HasLoadedGeometry)
                {
                    worldSpan = rCached.TowerTopAGL;
                }
                else if ((r.physics == null || r.physics.PhysicsMode) &&
                         ComputeLoadedBoundsMinMaxRadius(r, out double cMinR, out double cMaxR))
                {
                    worldSpan = Math.Max(0.0, cMaxR - cMinR);
                }

                double partSpan = EstimatePartsVerticalSpanMeters(r);
                double bestSpan = Math.Max(worldSpan, partSpan);

                if (massT < 300f && bestSpan < 22.0 && !hasNameMatch)
                    continue;

                if (bestCandidate == null ||
                    bestSpan > bestCandidateSpan + 2.0 ||
                    (Math.Abs(bestSpan - bestCandidateSpan) <= 2.0 && horizDist < bestHorizDist))
                {
                    bestCandidateSpan = bestSpan;
                    bestHorizDist = horizDist;
                    bestCandidate = r;
                }
            }

            if (bestCandidate == null)
                return false;

            towerRocket = bestCandidate;
            ComputeStaticTowerGeometry(
                bestCandidate,
                planet,
                targetAngleRad,
                safeRadius,
                out towerTopAGL,
                out hasAutoArmAngle,
                out autoArmAngleRad,
                out hasAutoArmTop,
                out autoArmTopAGL);
            return true;
        }

        public static bool TryGetCatchAnchor(SFS.WorldBase.Planet planet, Double2 rocketPos, out TowerAnchorState anchor)
        {
            anchor = null;
            if (planet == null || towers.Count == 0)
                return false;

            double bestDistSqr = double.MaxValue;
            foreach (var kvp in towers)
            {
                TowerAnchorState state = kvp.Value;
                if (!IsTowerAlive(state)) continue;
                if (state.Planet != planet) continue;

                Double2 towerPos = GetGlobalRocketPosition(state.TowerRocket);
                double dx = towerPos.x - rocketPos.x;
                double dy = towerPos.y - rocketPos.y;
                double d2 = dx * dx + dy * dy;
                if (d2 < bestDistSqr)
                {
                    bestDistSqr = d2;
                    anchor = state;
                }
            }

            return anchor != null;
        }

        public static void RequestCatchClose(Rocket towerRocket)
        {
            if (towerRocket == null) return;
            foreach (var kvp in towers)
            {
                TowerAnchorState state = kvp.Value;
                if (!IsTowerAlive(state) || state.TowerRocket != towerRocket) continue;
                if (!state.ArmsTriggered)
                    state.CatchRequested = true;
            }
        }

        public static void MarkArmsTriggered(Rocket towerRocket)
        {
            if (towerRocket == null) return;
            foreach (var kvp in towers)
            {
                TowerAnchorState state = kvp.Value;
                if (state == null || state.TowerRocket != towerRocket) continue;
                state.CatchRequested = false;
                state.ArmsTriggered = true;
                state.LastArmsTriggeredUnscaledTime = Time.unscaledTime;
            }
        }

        public static void ResetTriggerForNextVehicle(Rocket towerRocket)
        {
            if (towerRocket == null) return;
            foreach (var kvp in towers)
            {
                TowerAnchorState state = kvp.Value;
                if (state == null || state.TowerRocket != towerRocket) continue;
                state.CatchRequested = false;
                state.ArmsTriggered = false;
            }
        }

        public static bool IsTowerNeededInPhysics(Rocket candidateRocket)
        {
            if (candidateRocket == null)
                return false;

            if (MechazillaCatchClamp.IsTowerReferencedByActiveClamp(candidateRocket, TowerPhysicsKeepAliveRangeMeters))
                return true;

            TowerAnchorState matchedTower = null;
            foreach (var kvp in towers)
            {
                TowerAnchorState state = kvp.Value;
                if (IsTowerAlive(state) && state.TowerRocket == candidateRocket)
                {
                    matchedTower = state;
                    break;
                }
            }

            Double2 towerPos = GetGlobalRocketPosition(candidateRocket);
            double rangeSqr = TowerPhysicsKeepAliveRangeMeters * TowerPhysicsKeepAliveRangeMeters;

            for (int i = 0; i < FlightComputerManager.ActiveComputers.Count; i++)
            {
                FlightComputer fc = FlightComputerManager.ActiveComputers[i];
                if (fc == null || !fc.IsCatchModeActive || fc.IsAutoLandCompleted)
                    continue;

                Rocket catcher = fc.GetControlledRocket();
                if (catcher == null || catcher == candidateRocket || catcher.location == null)
                    continue;

                bool isMatchedLinkedTower = matchedTower != null && catcher.location.Value.planet == matchedTower.Planet;
                bool isTargetedStaticTower = fc.LinkedCatchTowerRocket == candidateRocket &&
                                             candidateRocket.location != null &&
                                             catcher.location.Value.planet == candidateRocket.location.Value.planet;
                if (!isMatchedLinkedTower && !isTargetedStaticTower)
                    continue;

                Double2 catcherPos = GetGlobalRocketPosition(catcher);
                double dx = catcherPos.x - towerPos.x;
                double dy = catcherPos.y - towerPos.y;
                if ((dx * dx + dy * dy) <= rangeSqr)
                    return true;
            }

            return false;
        }

        internal static bool TryGetNeededTowerForLoader(WorldLoader loader, out Rocket towerRocket)
        {
            towerRocket = null;
            if (loader == null)
                return false;

            foreach (var kvp in towers)
            {
                TowerAnchorState state = kvp.Value;
                if (!IsTowerAlive(state) || state.TowerRocket == null) continue;
                Rocket r = state.TowerRocket;
                if (r.physics != null && r.physics.loader == loader && IsTowerNeededInPhysics(r))
                {
                    towerRocket = r;
                    return true;
                }
            }

            for (int i = 0; i < FlightComputerManager.ActiveComputers.Count; i++)
            {
                FlightComputer fc = FlightComputerManager.ActiveComputers[i];
                if (fc == null || !fc.IsCatchModeActive || fc.IsAutoLandCompleted)
                    continue;
                Rocket tr = fc.LinkedCatchTowerRocket;
                if (tr != null && tr.physics != null && tr.physics.loader == loader && IsTowerNeededInPhysics(tr))
                {
                    towerRocket = tr;
                    return true;
                }
            }

            for (int i = 0; i < MechazillaCatchClamp.ActiveClamps.Count; i++)
            {
                MechazillaCatchClamp clamp = MechazillaCatchClamp.ActiveClamps[i];
                if (clamp == null) continue;
                Rocket tr = clamp.ClampedTower != null ? clamp.ClampedTower : clamp.PassThroughTower;
                if (tr != null && tr.physics != null && tr.physics.loader == loader && IsTowerNeededInPhysics(tr))
                {
                    towerRocket = tr;
                    return true;
                }
            }

            return false;
        }

        internal static void CollectNeededPhysicsTowers(List<Rocket> output)
        {
            if (output == null)
                return;

            foreach (var kvp in towers)
            {
                TowerAnchorState state = kvp.Value;
                if (!IsTowerAlive(state) || state.TowerRocket == null) continue;
                if (IsTowerNeededInPhysics(state.TowerRocket) && !output.Contains(state.TowerRocket))
                    output.Add(state.TowerRocket);
            }

            for (int i = 0; i < FlightComputerManager.ActiveComputers.Count; i++)
            {
                FlightComputer fc = FlightComputerManager.ActiveComputers[i];
                if (fc == null || !fc.IsCatchModeActive || fc.IsAutoLandCompleted)
                    continue;
                Rocket tr = fc.LinkedCatchTowerRocket;
                if (tr != null && IsTowerNeededInPhysics(tr) && !output.Contains(tr))
                    output.Add(tr);
            }

            MechazillaCatchClamp.CollectReferencedTowers(output, TowerPhysicsKeepAliveRangeMeters);
        }
    }
}

