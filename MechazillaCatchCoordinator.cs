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

        static readonly Dictionary<FlightComputer, TowerAnchorState> towers = new Dictionary<FlightComputer, TowerAnchorState>();
        static readonly Dictionary<Rocket, double> cachedStaticTowerTopAGL = new Dictionary<Rocket, double>();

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
            cachedStaticTowerTopAGL.Clear();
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

        public static double ComputeStaticTowerTopAGL(Rocket tower, SFS.WorldBase.Planet planet, double planetRadius)
        {
            double safeRadius = Math.Max(1.0, planetRadius);
            if (tower != null && (tower.physics == null || tower.physics.PhysicsMode) &&
                ComputeLoadedBoundsMinMaxRadius(tower, out double minR, out double maxR))
            {
                double towerSpan = maxR - minR;
                if (towerSpan >= 18.0)
                {
                    Double2 tPos = GetGlobalRocketPosition(tower);
                    double tAng = Math.Atan2(tPos.y, tPos.x);
                    double terrainH = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, tAng);
                    if (double.IsNaN(terrainH) || double.IsInfinity(terrainH))
                        terrainH = 0.0;

                    try
                    {
                        var spaceCenter = SFS.Base.planetLoader != null ? SFS.Base.planetLoader.spaceCenter : null;
                        if (spaceCenter != null && planet != null && spaceCenter.Planet == planet)
                        {
                            Location padLoc = spaceCenter.LaunchPadLocation;
                            if (padLoc.position.sqrMagnitude > 1.0)
                            {
                                double padAng = Math.Atan2(padLoc.position.y, padLoc.position.x);
                                double arcDist = Math.Abs(SfsReflectionHelper.WrapAngleRadians(tAng - padAng)) * safeRadius;
                                if (arcDist <= 500.0 && !double.IsNaN(padLoc.Height) && !double.IsInfinity(padLoc.Height))
                                    terrainH = Math.Max(terrainH, Math.Max(0.0, padLoc.Height));
                            }
                        }
                    }
                    catch { }

                    double baseAGL = minR - (safeRadius + terrainH);
                    if (double.IsNaN(baseAGL) || double.IsInfinity(baseAGL))
                        baseAGL = 0.0;
                    else if (baseAGL < 0.0 || baseAGL > 12.0)
                        baseAGL = Math.Max(0.0, Math.Min(10.0, baseAGL));

                    double topAgl = baseAGL + towerSpan;
                    cachedStaticTowerTopAGL[tower] = topAgl;
                    return topAgl;
                }
            }

            if (tower != null && cachedStaticTowerTopAGL.TryGetValue(tower, out double cachedTop) && cachedTop >= 18.0)
                return cachedTop;

            return 110.0;
        }

        public static bool TryFindNearbyStaticTower(
            Rocket catchingRocket,
            SFS.WorldBase.Planet planet,
            double targetAngleRad,
            double planetRadius,
            out Rocket towerRocket,
            out double towerTopAGL)
        {
            towerRocket = null;
            towerTopAGL = 110.0;

            if (planet == null || GameManager.main == null || GameManager.main.rockets == null)
                return false;

            double safeRadius = Math.Max(1.0, planetRadius);
            var rockets = GameManager.main.rockets;
            Rocket bestCandidate = null;
            double bestHorizDist = 350.0;

            for (int i = 0; i < rockets.Count; i++)
            {
                Rocket r = rockets[i];
                if (r == null || r == catchingRocket || r.location == null)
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
                if ((r.physics == null || r.physics.PhysicsMode) &&
                    ComputeLoadedBoundsMinMaxRadius(r, out double cMinR, out double cMaxR))
                {
                    worldSpan = Math.Max(0.0, cMaxR - cMinR);
                }

                double partSpan = EstimatePartsVerticalSpanMeters(r);
                double bestSpan = Math.Max(worldSpan, partSpan);

                if (massT < 300f && bestSpan < 22.0 && !hasNameMatch)
                    continue;

                if (horizDist <= bestHorizDist)
                {
                    bestHorizDist = horizDist;
                    bestCandidate = r;
                }
            }

            if (bestCandidate == null)
                return false;

            towerRocket = bestCandidate;
            towerTopAGL = ComputeStaticTowerTopAGL(bestCandidate, planet, safeRadius);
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

