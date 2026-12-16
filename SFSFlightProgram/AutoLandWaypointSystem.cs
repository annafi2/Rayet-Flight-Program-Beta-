using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using SFS;
using SFS.Parts.Modules;
using SFS.UI.ModGUI;
using ModType = SFS.UI.ModGUI.Type;
using Button = SFS.UI.ModGUI.Button;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public enum LandingWaypointKind
    {
        Launchpad,
        PlanetLandmark,
        SurfaceObjectPad,
        CustomAngle
    }

    public enum WaypointFeasibilityLevel
    {
        Clear = 0,
        Warning = 1,
        Blocked = 2
    }

    public class LandingWaypoint
    {
        public string Id = "";
        public string DisplayName = "";
        public LandingWaypointKind Kind = LandingWaypointKind.Launchpad;
        public string PlanetName = "";
        public double TargetAngleRad = Math.PI * 0.5;
        public double TargetSurfaceHeight = 0.0;
        public Rocket TargetPadRocket = null;
        public double PadHalfWidthMeters = 12.0;
        public double PadDeckTiltDeg = 0.0;
        public bool PadGeometryMeasuredLive = false;
        public double LastKnownDeckOffsetAboveCoM = 0.0;
        public Double2 PadGlobalVel = Double2.zero;
    }

    public struct WaypointFeasibilityReport
    {
        public WaypointFeasibilityLevel Level;
        public string ShortCode;
        public string ReasonId;
        public string ReasonEn;
        public double DistanceMeters;
        public double PredictedMissMeters;
        public double RequiredDvMs;
        public double AvailableDvMs;
        public double LiveTwr;
        public double PadWidthMeters;
        public double SurfaceSlopeOrTiltDeg;

        public string LocalizedReason => Localization.T(ReasonId ?? "", ReasonEn ?? "");
    }

    public static class AutoLandWaypointScanner
    {
        static readonly Dictionary<int, double> LastDeckOffsetByRocketId = new Dictionary<int, double>();
        static readonly List<Vector2> tempPolyPts = new List<Vector2>(32);
        static readonly List<Vector2> tempProjPts = new List<Vector2>(128);
        static int padFlameTriggerLayer = int.MinValue;
        static int padFlameHeatLegacyLayer = int.MinValue;

        public static void ClearCaches()
        {
            LastDeckOffsetByRocketId.Clear();
            tempPolyPts.Clear();
            tempProjPts.Clear();
        }

        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        static bool IsFinite(Vector2 v) => IsFinite(v.x) && IsFinite(v.y);

        static void EnsureFlameLayersInitialized()
        {
            if (padFlameTriggerLayer == int.MinValue)
            {
                try { padFlameTriggerLayer = LayerMask.NameToLayer("Flame Trigger"); }
                catch { padFlameTriggerLayer = -1; }
            }
            if (padFlameHeatLegacyLayer == int.MinValue)
            {
                try { padFlameHeatLegacyLayer = LayerMask.NameToLayer("Heat Trigger"); }
                catch { padFlameHeatLegacyLayer = -1; }
            }
        }

        static bool IsPadHeatCollider(Collider2D col, EngineModule[] padEngines)
        {
            if (col == null || col.gameObject == null || col.transform == null)
                return false;

            try
            {
                EnsureFlameLayersInitialized();
                int layer = col.gameObject.layer;
                if ((padFlameTriggerLayer >= 0 && layer == padFlameTriggerLayer) ||
                    (padFlameHeatLegacyLayer >= 0 && layer == padFlameHeatLegacyLayer))
                {
                    return true;
                }

                if (padEngines != null)
                {
                    for (int i = 0; i < padEngines.Length; i++)
                    {
                        EngineModule em = padEngines[i];
                        if (em != null && em.heatHolder != null &&
                            (col.gameObject == em.heatHolder || col.transform.IsChildOf(em.heatHolder.transform)))
                        {
                            return true;
                        }
                    }
                }

                string goName = col.gameObject.name;
                return !string.IsNullOrEmpty(goName) &&
                       (goName.IndexOf("Flame", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        goName.IndexOf("Heat", StringComparison.OrdinalIgnoreCase) >= 0);
            }
            catch
            {
                return false;
            }
        }

        static void AddProjectedWorldPoint(Vector2 worldPt, Vector2 comWorld, Vector2 localRight, Vector2 localUp)
        {
            if (!IsFinite(worldPt)) return;
            Vector2 rel = worldPt - comWorld;
            float pr = Vector2.Dot(rel, localRight);
            float pu = Vector2.Dot(rel, localUp);
            if (IsFinite(pr) && IsFinite(pu))
                tempProjPts.Add(new Vector2(pr, pu));
        }

        static string ResolveRocketDisplayName(Rocket r, string fallback)
        {
            if (r == null) return fallback;
            if (!string.IsNullOrEmpty(r.rocketName)) return r.rocketName.Trim();
            if (!string.IsNullOrEmpty(r.name)) return r.name.Trim();
            return fallback;
        }

        public static bool RefreshObjectPadGeometry(LandingWaypoint wp, SFS.WorldBase.Planet expectedPlanet)
        {
            if (wp == null || wp.Kind != LandingWaypointKind.SurfaceObjectPad)
                return false;

            Rocket pad = wp.TargetPadRocket;
            if (pad == null || pad.location == null || object.ReferenceEquals(pad.location.planet, null))
                return false;

            SFS.WorldBase.Planet padPlanet = pad.location.planet.Value;
            if (padPlanet == null)
                return false;
            if (expectedPlanet != null && padPlanet != expectedPlanet)
                return false;
            if (pad.partHolder != null && pad.partHolder.parts != null && pad.partHolder.parts.Count == 0)
                return false;

            double planetRadius = Math.Max(1.0, padPlanet.Radius);
            bool isLoaded = pad.physics != null && pad.physics.PhysicsMode && pad.rb2d != null && pad.partHolder != null && WorldView.main != null;

            if (isLoaded)
            {
                try
                {
                    Vector2 comWorld = pad.rb2d.worldCenterOfMass;
                    Double2 comGlobal = WorldView.ToGlobalPosition(comWorld);
                    double rCom = comGlobal.magnitude;
                    if (IsFinite(comWorld) && IsFinite(rCom) && rCom > 1.0)
                    {
                        Double2 upD = comGlobal / rCom;
                        Double2 rightD = new Double2(upD.y, -upD.x);
                        Vector2 localUp = upD.ToVector2;
                        Vector2 localRight = rightD.ToVector2;

                        Collider2D[] colliders = pad.partHolder.GetComponentsInChildren<Collider2D>(false);
                        EngineModule[] padEngines = null;
                        try { padEngines = pad.partHolder.GetModules<EngineModule>(); } catch { padEngines = null; }

                        tempProjPts.Clear();
                        if (colliders != null)
                        {
                            for (int c = 0; c < colliders.Length; c++)
                            {
                                Collider2D col = colliders[c];
                                if (col == null || col.gameObject == null || col.transform == null ||
                                    !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger)
                                {
                                    continue;
                                }
                                if (IsPadHeatCollider(col, padEngines))
                                    continue;

                                if (col is PolygonCollider2D poly)
                                {
                                    int pathCount = poly.pathCount;
                                    for (int p = 0; p < pathCount; p++)
                                    {
                                        tempPolyPts.Clear();
                                        poly.GetPath(p, tempPolyPts);
                                        for (int i = 0; i < tempPolyPts.Count; i++)
                                            AddProjectedWorldPoint((Vector2)poly.transform.TransformPoint(tempPolyPts[i]), comWorld, localRight, localUp);
                                    }
                                }
                                else if (col is BoxCollider2D box)
                                {
                                    Vector2 off = box.offset;
                                    Vector2 half = box.size * 0.5f;
                                    AddProjectedWorldPoint((Vector2)box.transform.TransformPoint(new Vector2(off.x - half.x, off.y - half.y)), comWorld, localRight, localUp);
                                    AddProjectedWorldPoint((Vector2)box.transform.TransformPoint(new Vector2(off.x + half.x, off.y - half.y)), comWorld, localRight, localUp);
                                    AddProjectedWorldPoint((Vector2)box.transform.TransformPoint(new Vector2(off.x - half.x, off.y + half.y)), comWorld, localRight, localUp);
                                    AddProjectedWorldPoint((Vector2)box.transform.TransformPoint(new Vector2(off.x + half.x, off.y + half.y)), comWorld, localRight, localUp);
                                }
                                else if (col is CircleCollider2D circle)
                                {
                                    Vector2 center = (Vector2)circle.transform.TransformPoint(circle.offset);
                                    Vector3 lossy = circle.transform.lossyScale;
                                    float sr = circle.radius * Mathf.Max(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y));
                                    AddProjectedWorldPoint(center + localRight * sr, comWorld, localRight, localUp);
                                    AddProjectedWorldPoint(center - localRight * sr, comWorld, localRight, localUp);
                                    AddProjectedWorldPoint(center + localUp * sr, comWorld, localRight, localUp);
                                    AddProjectedWorldPoint(center - localUp * sr, comWorld, localRight, localUp);
                                }
                                else
                                {
                                    Bounds b = col.bounds;
                                    AddProjectedWorldPoint(new Vector2(b.min.x, b.min.y), comWorld, localRight, localUp);
                                    AddProjectedWorldPoint(new Vector2(b.max.x, b.min.y), comWorld, localRight, localUp);
                                    AddProjectedWorldPoint(new Vector2(b.min.x, b.max.y), comWorld, localRight, localUp);
                                    AddProjectedWorldPoint(new Vector2(b.max.x, b.max.y), comWorld, localRight, localUp);
                                }
                            }
                        }

                        if (tempProjPts.Count > 0)
                        {
                            float maxUp = float.NegativeInfinity;
                            float allMinR = float.PositiveInfinity;
                            float allMaxR = float.NegativeInfinity;
                            for (int i = 0; i < tempProjPts.Count; i++)
                            {
                                Vector2 pt = tempProjPts[i];
                                if (pt.y > maxUp) maxUp = pt.y;
                                if (pt.x < allMinR) allMinR = pt.x;
                                if (pt.x > allMaxR) allMaxR = pt.x;
                            }

                            float topMinR = float.PositiveInfinity;
                            float topMaxR = float.NegativeInfinity;
                            float topBand = maxUp - 1.5f;
                            for (int i = 0; i < tempProjPts.Count; i++)
                            {
                                Vector2 pt = tempProjPts[i];
                                if (pt.y >= topBand)
                                {
                                    if (pt.x < topMinR) topMinR = pt.x;
                                    if (pt.x > topMaxR) topMaxR = pt.x;
                                }
                            }

                            bool useTopBand = IsFinite(topMinR) && IsFinite(topMaxR) && (topMaxR - topMinR) >= 2.5f;
                            float deckMinR = useTopBand ? topMinR : allMinR;
                            float deckMaxR = useTopBand ? topMaxR : allMaxR;
                            double deckWidth = Math.Max(1.0, (double)(deckMaxR - deckMinR));
                            double deckOffsetAboveCoM = Math.Max(0.0, (double)maxUp);
                            double deckCenterRight = 0.5 * (deckMinR + deckMaxR);

                            wp.LastKnownDeckOffsetAboveCoM = deckOffsetAboveCoM;
                            LastDeckOffsetByRocketId[pad.GetInstanceID()] = deckOffsetAboveCoM;

                            Double2 deckCenterGlobal = comGlobal + upD * deckOffsetAboveCoM + rightD * deckCenterRight;
                            double targetAngle = Math.Atan2(deckCenterGlobal.y, deckCenterGlobal.x);
                            double terrH = SfsReflectionHelper.GetTerrainHeightAtAngle(padPlanet, targetAngle);
                            double comAlt = rCom - planetRadius;

                            wp.TargetAngleRad = targetAngle;
                            wp.TargetSurfaceHeight = Math.Max(terrH, comAlt + deckOffsetAboveCoM);
                            wp.PadHalfWidthMeters = Math.Max(1.0, deckWidth * 0.5);

                            double transformTilt = Vector2.Angle((Vector2)pad.partHolder.transform.up, localUp);
                            double deckTilt = transformTilt;
                            if (transformTilt > 45.0 && transformTilt <= 135.0 && deckWidth >= 5.0)
                            {
                                float leftTopU = float.NegativeInfinity;
                                float rightTopU = float.NegativeInfinity;
                                float leftBand = deckMinR + (float)(deckWidth * 0.35);
                                float rightBand = deckMaxR - (float)(deckWidth * 0.35);
                                for (int i = 0; i < tempProjPts.Count; i++)
                                {
                                    Vector2 pt = tempProjPts[i];
                                    if (pt.y < maxUp - 4.0f) continue;
                                    if (pt.x <= leftBand && pt.y > leftTopU) leftTopU = pt.y;
                                    if (pt.x >= rightBand && pt.y > rightTopU) rightTopU = pt.y;
                                }
                                if (IsFinite(leftTopU) && IsFinite(rightTopU))
                                {
                                    double span = Math.Max(2.0, deckWidth * 0.65);
                                    double slopeDeg = Math.Atan2(Math.Abs((double)(rightTopU - leftTopU)), span) * (180.0 / Math.PI);
                                    if (IsFinite(slopeDeg))
                                        deckTilt = Math.Min(transformTilt, slopeDeg);
                                }
                            }

                            Double2 livePadVel = WorldView.ToGlobalVelocity(pad.rb2d.linearVelocity);
                            wp.PadGlobalVel = (IsFinite(livePadVel.x) && IsFinite(livePadVel.y)) ? livePadVel : Double2.zero;
                            wp.PadDeckTiltDeg = Math.Max(0.0, Math.Min(180.0, deckTilt));
                            wp.PadGeometryMeasuredLive = true;
                            wp.DisplayName = ResolveRocketDisplayName(pad, wp.DisplayName);
                            wp.PlanetName = SfsReflectionHelper.GetPlanetName(padPlanet);
                            tempProjPts.Clear();
                            return true;
                        }
                        tempProjPts.Clear();
                    }
                }
                catch (Exception ex)
                {
                    tempProjPts.Clear();
                    CompatLog.ErrorThrottled("WaypointPadGeom", "RefreshObjectPadGeometry loaded error", ex);
                }
            }

            try
            {
                Location loc = pad.location.Value;
                Double2 pos = loc.position;
                double rMag = pos.magnitude;
                if (!IsFinite(rMag) || rMag <= 1.0)
                    return false;

                wp.PadGlobalVel = (IsFinite(loc.velocity.x) && IsFinite(loc.velocity.y)) ? loc.velocity : Double2.zero;
                double targetAngle = Math.Atan2(pos.y, pos.x);
                double cachedOffset = wp.LastKnownDeckOffsetAboveCoM;
                if (cachedOffset <= 0.0 && LastDeckOffsetByRocketId.TryGetValue(pad.GetInstanceID(), out double storedOff) && storedOff > 0.0)
                {
                    cachedOffset = storedOff;
                    wp.LastKnownDeckOffsetAboveCoM = storedOff;
                }

                double terrH = SfsReflectionHelper.GetTerrainHeightAtAngle(padPlanet, targetAngle);
                wp.TargetAngleRad = targetAngle;
                wp.TargetSurfaceHeight = Math.Max(terrH, (rMag - planetRadius) + Math.Max(0.0, cachedOffset));

                if (!wp.PadGeometryMeasuredLive)
                {
                    double estHalfW = 6.0;
                    try
                    {
                        float sr = pad.GetSizeRadius();
                        if (IsFinite(sr) && sr > 1.0f)
                            estHalfW = Math.Max(2.0, Math.Min(40.0, sr * 0.75));
                    }
                    catch { }
                    wp.PadHalfWidthMeters = estHalfW;
                    wp.PadDeckTiltDeg = 0.0;
                }

                wp.DisplayName = ResolveRocketDisplayName(pad, wp.DisplayName);
                wp.PlanetName = SfsReflectionHelper.GetPlanetName(padPlanet);
                return true;
            }
            catch
            {
                return false;
            }
        }

        static double EstimateSurfaceArcDist(double angleA, double angleB, double planetRadius)
        {
            return Math.Abs(SfsReflectionHelper.WrapAngleRadians(angleA - angleB)) * Math.Max(1.0, planetRadius);
        }

        public static List<LandingWaypoint> DiscoverWaypointsOnPlanet(
            Rocket controlledRocket,
            double savedLaunchpadAngleRad,
            string savedLaunchPlanetName,
            bool launchpadCaptured)
        {
            List<LandingWaypoint> results = new List<LandingWaypoint>();
            if (controlledRocket == null || controlledRocket.location == null || object.ReferenceEquals(controlledRocket.location.planet, null))
                return results;

            SFS.WorldBase.Planet planet;
            Double2 selfPos;
            try
            {
                Location loc = controlledRocket.location.Value;
                planet = loc.planet;
                selfPos = (controlledRocket.physics != null && controlledRocket.physics.PhysicsMode && controlledRocket.rb2d != null && WorldView.main != null)
                    ? WorldView.ToGlobalPosition(controlledRocket.rb2d.worldCenterOfMass)
                    : loc.position;
            }
            catch
            {
                return results;
            }

            if (planet == null)
                return results;

            string planetName = SfsReflectionHelper.GetPlanetName(planet);
            double planetRadius = Math.Max(1.0, planet.Radius);
            double selfAngleRad = (IsFinite(selfPos.x) && IsFinite(selfPos.y) && selfPos.sqrMagnitude > 1.0)
                ? Math.Atan2(selfPos.y, selfPos.x)
                : Math.PI * 0.5;

            List<LandingWaypoint> padCandidates = new List<LandingWaypoint>();
            try
            {
                if (GameManager.main != null && GameManager.main.rockets != null)
                {
                    var rockets = GameManager.main.rockets;
                    for (int i = 0; i < rockets.Count; i++)
                    {
                        Rocket r = rockets[i];
                        if (r == null || r == controlledRocket || r.location == null || object.ReferenceEquals(r.location.planet, null))
                            continue;

                        try
                        {
                            if (r.location.planet.Value != planet)
                                continue;
                            if (r.partHolder != null && r.partHolder.parts != null && r.partHolder.parts.Count == 0)
                                continue;

                            bool rLoaded = r.physics != null && r.physics.PhysicsMode && r.rb2d != null && WorldView.main != null;
                            Double2 rPos = rLoaded ? WorldView.ToGlobalPosition(r.rb2d.worldCenterOfMass) : r.location.Value.position;
                            Double2 rVel = rLoaded ? WorldView.ToGlobalVelocity(r.rb2d.linearVelocity) : r.location.Value.velocity;
                            double speed = rVel.magnitude;
                            double rMag = rPos.magnitude;
                            if (!IsFinite(speed) || !IsFinite(rMag) || rMag <= 1.0)
                                continue;

                            if (r.floating)
                            {
                                Double2 padUp = rPos / rMag;
                                Double2 padRight = new Double2(padUp.y, -padUp.x);
                                double padVh = Math.Abs(Double2.Dot(rVel, padRight));
                                double padVv = Math.Abs(Double2.Dot(rVel, padUp));
                                if (padVh > 6.5 || padVv > 4.5)
                                    continue;
                            }
                            else if (speed > 5.0)
                            {
                                continue;
                            }

                            double rAng = Math.Atan2(rPos.y, rPos.x);
                            double terrH = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, rAng);
                            double altAboveTerrainOrSea = (rMag - planetRadius) - Math.Max(0.0, terrH);
                            if (!IsFinite(altAboveTerrainOrSea) || altAboveTerrainOrSea > 180.0 || altAboveTerrainOrSea < -50.0)
                                continue;

                            LandingWaypoint wp = new LandingWaypoint
                            {
                                Id = "OBJ:" + r.GetInstanceID(),
                                DisplayName = ResolveRocketDisplayName(r, "Custom Pad"),
                                Kind = LandingWaypointKind.SurfaceObjectPad,
                                PlanetName = planetName,
                                TargetAngleRad = rAng,
                                TargetSurfaceHeight = Math.Max(terrH, rMag - planetRadius),
                                TargetPadRocket = r,
                                PadHalfWidthMeters = 6.0,
                                PadDeckTiltDeg = 0.0,
                                PadGeometryMeasuredLive = false
                            };
                            if (LastDeckOffsetByRocketId.TryGetValue(r.GetInstanceID(), out double savedOff) && savedOff > 0.0)
                                wp.LastKnownDeckOffsetAboveCoM = savedOff;

                            RefreshObjectPadGeometry(wp, planet);
                            padCandidates.Add(wp);
                        }
                        catch { continue; }
                    }
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("DiscoverPads", "DiscoverWaypointsOnPlanet pad scan error", ex);
            }

            padCandidates.Sort((a, b) => EstimateSurfaceArcDist(selfAngleRad, a.TargetAngleRad, planetRadius)
                .CompareTo(EstimateSurfaceArcDist(selfAngleRad, b.TargetAngleRad, planetRadius)));
            results.AddRange(padCandidates);

            double? launchpadAngleAdded = null;
            try
            {
                bool planetHasSpaceCenter = false;
                var spaceCenter = SFS.Base.planetLoader != null ? SFS.Base.planetLoader.spaceCenter : null;
                if (spaceCenter != null && spaceCenter.Planet == planet)
                    planetHasSpaceCenter = true;
                else if (launchpadCaptured && !string.IsNullOrEmpty(savedLaunchPlanetName) &&
                         string.Equals(savedLaunchPlanetName, planetName, StringComparison.OrdinalIgnoreCase))
                    planetHasSpaceCenter = true;

                if (planetHasSpaceCenter &&
                    SfsReflectionHelper.TryResolveLandmark(
                        controlledRocket,
                        "Launchpad",
                        savedLaunchpadAngleRad,
                        savedLaunchPlanetName,
                        launchpadCaptured,
                        out string lpName,
                        out double lpAngle,
                        out double lpHeight))
                {
                    results.Add(new LandingWaypoint
                    {
                        Id = "LAUNCHPAD:" + planetName,
                        DisplayName = string.IsNullOrEmpty(lpName) ? "Launchpad" : lpName,
                        Kind = LandingWaypointKind.Launchpad,
                        PlanetName = planetName,
                        TargetAngleRad = lpAngle,
                        TargetSurfaceHeight = lpHeight,
                        TargetPadRocket = null,
                        PadHalfWidthMeters = 12.0,
                        PadDeckTiltDeg = 0.0,
                        PadGeometryMeasuredLive = false
                    });
                    launchpadAngleAdded = lpAngle;
                }
            }
            catch { }

            List<LandingWaypoint> landmarkCandidates = new List<LandingWaypoint>();
            try
            {
                List<SfsReflectionHelper.LandmarkInfo> landmarks = SfsReflectionHelper.GetPlanetLandmarks(planet);
                if (landmarks != null)
                {
                    for (int i = 0; i < landmarks.Count; i++)
                    {
                        SfsReflectionHelper.LandmarkInfo lm = landmarks[i];
                        if (string.IsNullOrEmpty(lm.Name))
                            continue;
                        if (lm.Name.Equals("Launchpad", StringComparison.OrdinalIgnoreCase) ||
                            lm.Name.Equals("Space Center", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (launchpadAngleAdded.HasValue &&
                            EstimateSurfaceArcDist(lm.AngleRadians, launchpadAngleAdded.Value, planetRadius) < 80.0)
                            continue;

                        landmarkCandidates.Add(new LandingWaypoint
                        {
                            Id = "LM:" + planetName + ":" + lm.Name,
                            DisplayName = lm.Name,
                            Kind = LandingWaypointKind.PlanetLandmark,
                            PlanetName = planetName,
                            TargetAngleRad = lm.AngleRadians,
                            TargetSurfaceHeight = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, lm.AngleRadians),
                            TargetPadRocket = null,
                            PadHalfWidthMeters = 12.0,
                            PadDeckTiltDeg = 0.0,
                            PadGeometryMeasuredLive = false
                        });
                    }
                }
            }
            catch { }

            landmarkCandidates.Sort((a, b) => EstimateSurfaceArcDist(selfAngleRad, a.TargetAngleRad, planetRadius)
                .CompareTo(EstimateSurfaceArcDist(selfAngleRad, b.TargetAngleRad, planetRadius)));
            results.AddRange(landmarkCandidates);

            return results;
        }

        public static LandingWaypoint FindSurfaceObjectPadByName(
            Rocket controlledRocket,
            string queryName,
            double savedLaunchpadAngleRad,
            string savedLaunchPlanetName,
            bool launchpadCaptured)
        {
            if (controlledRocket == null || string.IsNullOrEmpty(queryName))
                return null;

            string q = queryName.Trim();
            if (q.StartsWith("Object:", StringComparison.OrdinalIgnoreCase))
                q = q.Substring("Object:".Length).Trim();
            if (string.IsNullOrEmpty(q))
                return null;

            List<LandingWaypoint> list = DiscoverWaypointsOnPlanet(
                controlledRocket, savedLaunchpadAngleRad, savedLaunchPlanetName, launchpadCaptured);
            for (int i = 0; i < list.Count; i++)
            {
                LandingWaypoint wp = list[i];
                if (wp != null && wp.Kind == LandingWaypointKind.SurfaceObjectPad &&
                    wp.DisplayName.Equals(q, StringComparison.OrdinalIgnoreCase))
                {
                    return wp;
                }
            }
            for (int i = 0; i < list.Count; i++)
            {
                LandingWaypoint wp = list[i];
                if (wp != null && wp.Kind == LandingWaypointKind.SurfaceObjectPad &&
                    wp.DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return wp;
                }
            }
            return null;
        }
    }

    public partial class FlightComputer
    {
        internal LandingWaypoint activeLandingWaypoint;
        internal WaypointFeasibilityReport activeWaypointFeasibility;
        internal bool activeWaypointAlarmActive = false;
        internal string activeWaypointAlarmText = "";
        float nextWaypointWatchdogTime = -999f;
        float nextWaypointAlarmMsgTime = -999f;
        WaypointFeasibilityLevel lastLoggedWatchdogLevel = WaypointFeasibilityLevel.Clear;
        string lastLoggedWatchdogReason = "";
        AutoLandMode preferredUiAutoLandMode = AutoLandMode.Normal;
        readonly ContactPoint2D[] _landContactBuf = new ContactPoint2D[32];
        float landPhysicalRestTimer = 0f;

        internal void ResetPhysicalContactTracking()
        {
            landPhysicalRestTimer = 0f;
        }

        bool HasPhysicalLandingContact(
            Rocket rocket,
            bool isSurfaceObjectPad,
            Rocket targetPadRocket,
            double trueAGL,
            double relVertSpeed,
            float fdt,
            out bool touchedTargetPad)
        {
            touchedTargetPad = false;
            if (rocket == null || rocket.rb2d == null)
            {
                landPhysicalRestTimer = 0f;
                return false;
            }

            try
            {
                int count = rocket.rb2d.GetContacts(_landContactBuf);
                int maxIdx = Math.Min(count, _landContactBuf.Length);
                for (int i = 0; i < maxIdx; i++)
                {
                    ContactPoint2D cp = _landContactBuf[i];
                    if (!cp.enabled)
                        continue;

                    Collider2D cA = cp.collider;
                    Collider2D cB = cp.otherCollider;
                    if (cA == null || cB == null || cA.isTrigger || cB.isTrigger)
                        continue;
                    if (IsEngineHeatCollider(cA) || IsEngineHeatCollider(cB))
                        continue;

                    bool aSelf = cA.attachedRigidbody == rocket.rb2d || cA.GetComponentInParent<Rocket>() == rocket;
                    bool bSelf = cB.attachedRigidbody == rocket.rb2d || cB.GetComponentInParent<Rocket>() == rocket;
                    if (aSelf == bSelf)
                        continue;

                    Collider2D otherCol = aSelf ? cB : cA;
                    Rocket otherRocket = otherCol.GetComponentInParent<Rocket>();
                    if (isSurfaceObjectPad && targetPadRocket != null && otherRocket == targetPadRocket)
                    {
                        touchedTargetPad = true;
                        return true;
                    }

                    if (otherRocket == null)
                        return true;
                }
            }
            catch { }

            if (IsRocketOnSurface(rocket) && trueAGL <= 3.5)
                return true;

            if (trueAGL <= 0.22 && Math.Abs(relVertSpeed) <= 0.35)
            {
                landPhysicalRestTimer += fdt;
                if (landPhysicalRestTimer >= 0.12f)
                {
                    if (isSurfaceObjectPad && targetPadRocket != null)
                        touchedTargetPad = true;
                    return true;
                }
            }
            else if (trueAGL > 0.30 || relVertSpeed < -0.45)
            {
                landPhysicalRestTimer = 0f;
            }

            return false;
        }

        public LandingWaypoint ActiveLandingWaypoint => activeLandingWaypoint;
        public WaypointFeasibilityReport ActiveWaypointFeasibility => activeWaypointFeasibility;
        public bool ActiveWaypointAlarmActive => activeWaypointAlarmActive;
        public string ActiveWaypointAlarmText => activeWaypointAlarmText ?? "";
        public AutoLandMode PreferredUiAutoLandMode
        {
            get => autoLandActive ? landEffectiveMode : preferredUiAutoLandMode;
            set => preferredUiAutoLandMode = value;
        }

        public string ActiveLandingTargetDisplayName
        {
            get
            {
                if (activeLandingWaypoint != null)
                    return activeLandingWaypoint.DisplayName ?? "";
                if (autoLandActive)
                    return landResolvedName ?? "";
                return "";
            }
        }

        internal double GetSavedLaunchpadAngleRad() => launchpadAngleRad;
        internal string GetSavedLaunchPlanetName() => launchPlanetName;
        internal bool IsLaunchpadCaptured() => launchpadCaptured;

        internal void InitializeAdHocForRocket(Rocket rocket)
        {
            isManagedInitialized = true;
            IsPrimaryComputer = true;
            primaryComputer = null;
            masterProbePart = null;
            boundRocket = rocket;
            initialRootRocket = rocket;
            initialPartCount = (rocket != null && rocket.partHolder != null && rocket.partHolder.parts != null)
                ? rocket.partHolder.parts.Count
                : 0;
            instanceProgramGroups = new List<CommandGroup>();
            LinkedProgramName = "Waypoint";
            IsProbeLinked = false;
            IsArmedWaiting = false;
            IsRunning = false;
            HasFinishedProgram = false;
            StatusState = MonitorStatusState.Standby;
            StatusBadge = "STANDBY";
            CurrentPhaseName = "STANDBY";
            CurrentRunningText = Localization.T("Target Waypoint Manual Siap", "Manual Waypoint Ready");
            CurrentDetailText = "";
            UpcomingQueue.Clear();
            lastObservedWorldTime = GetCurrentWorldTime();
            lastObservedPlayerRocket = rocket;
            if (rocket != null)
            {
                hasCompletedInitialLaunchObservation = true;
                if (!launchpadCaptured && IsRocketRestingNearLaunchpad(rocket))
                {
                    if (TryGetLivePlanetaryKinematics(rocket, out SFS.WorldBase.Planet p, out Double2 pos, out _, out _, out _))
                    {
                        double rMag = pos.magnitude;
                        double pRad = p != null ? Math.Max(1.0, p.Radius) : 314970.0;
                        launchpadAngleRad = Math.Atan2(pos.y, pos.x);
                        launchpadSurfaceHeight = p != null ? SfsReflectionHelper.GetTerrainHeightAtAngle(p, launchpadAngleRad) : (rMag - pRad);
                        launchPlanetName = SfsReflectionHelper.GetPlanetName(p);
                        launchpadCaptured = true;
                    }
                }
            }
        }

        internal struct FeasibilitySnapshot
        {
            public bool Valid;
            public SFS.WorldBase.Planet Planet;
            public string PlanetName;
            public double PlanetRadius;
            public Double2 Pos;
            public Double2 Vel;
            public double RMag;
            public double AltSeaLevel;
            public double TrueAGL;
            public double RocketAngleRad;
            public double SurfaceHeight;
            public double GNow;
            public double GSurf;
            public double VV;
            public double VH;
            public double VDown;
            public double TotalSpeed;
            public bool OnSurface;
            public bool HasAtmo;
            public double AtmoHeight;
            public double Pe;
            public double Ap;
            public double LiveMass;
            public double DryMass;
            public double AvailableFuelMass;
            public double ActiveThrustForce;
            public double ProbeThrustForce;
            public double EffectiveMaxThrust;
            public double EffectiveMaxAccel;
            public double EffectiveMaxMdot;
            public double EffectiveVe;
            public int ActiveEngineCount;
            public int ProbeEngineCount;
            public bool IsInfiniteFuel;
            public float CurrentFuelPct;
            public double EffectiveDragFactor;
            public float MinHeatVel;
            public double RequiredBaseWidth;
            public bool ImpactHitsSurface;
            public double ImpactAngleRad;
            public double PredictedTimeToImpact;
        }

        void ProbeIntactFueledEngines(
            Rocket rocket,
            Vector2 thrustAxis,
            out double probeThrustForce,
            out double probeMdot,
            out double probeVe,
            out double probeFuelMass,
            out int probeEngineCount)
        {
            probeThrustForce = 0.0;
            probeMdot = 0.0;
            probeVe = 0.0;
            probeFuelMass = 0.0;
            probeEngineCount = 0;

            if (rocket == null || rocket.partHolder == null)
                return;

            bool infiniteFuel = false;
            double ispMult = 1.0;
            try
            {
                if (SandboxSettings.main != null && SandboxSettings.main.settings != null)
                    infiniteFuel = SandboxSettings.main.settings.infiniteFuel;
                if (Base.worldBase != null && Base.worldBase.settings != null && Base.worldBase.settings.difficulty != null)
                {
                    double rawIspMult = Base.worldBase.settings.difficulty.IspMultiplier;
                    if (IsFinite(rawIspMult) && rawIspMult > 0.05)
                        ispMult = rawIspMult;
                }
            }
            catch { }

            EngineModule[] engines = cachedEngines;
            if (engines == null)
            {
                try { engines = rocket.partHolder.GetModules<EngineModule>(); }
                catch { engines = null; }
            }
            if (engines == null || engines.Length == 0)
                return;

            tempSeenResourceModules.Clear();
            double totalForce = 0.0;
            double totalFlow = 0.0;
            bool anyWithoutFlow = false;

            for (int i = 0; i < engines.Length; i++)
            {
                try
                {
                    EngineModule m = engines[i];
                    if (m == null || m.gameObject == null || m.transform == null || !m.gameObject.activeInHierarchy)
                        continue;

                    bool canFlow = true;
                    try
                    {
                        if (m.source != null)
                            canFlow = m.source.CanFlow(silentRcsLogger);
                    }
                    catch { canFlow = false; }
                    if (!canFlow) continue;

                    Vector2 worldForce = ComputeEngineWorldForce(m, 1f);
                    if (!IsFinite(worldForce)) continue;
                    double alignedForce = Vector2.Dot(worldForce, thrustAxis);
                    if (!IsFinite(alignedForce) || alignedForce <= 0.0)
                        alignedForce = worldForce.magnitude;
                    if (!IsFinite(alignedForce) || alignedForce <= 0.0) continue;

                    totalForce += alignedForce;
                    probeEngineCount++;

                    if (!infiniteFuel)
                    {
                        float thrustVal = m.thrust != null ? m.thrust.Value : 0f;
                        Vector2 localDir = m.thrustNormal != null ? m.thrustNormal.Value : Vector2.up;
                        float scaleMag = (IsFinite(localDir) && localDir.sqrMagnitude > 1e-6f)
                            ? m.transform.TransformVector(localDir).magnitude
                            : 1f;
                        float ispVal = m.ISP != null ? m.ISP.Value : 0f;
                        if (IsFinite(thrustVal) && thrustVal > 0f && IsFinite(scaleMag) && scaleMag > 0f && IsFinite(ispVal) && ispVal > 0f)
                        {
                            double rawFlow = (thrustVal * scaleMag) / Math.Max(1.0, ispVal * ispMult);
                            if (IsFinite(rawFlow) && rawFlow > 0.0)
                                totalFlow += rawFlow;
                        }

                        if (m.source != null && m.source.sources != null && m.source.sources.Length > 0)
                        {
                            for (int f = 0; f < m.source.sources.Length; f++)
                            {
                                var flow = m.source.sources[f];
                                if (flow == null || flow.flowType != FlowModule.FlowType.Negative || flow.sources == null)
                                    continue;
                                for (int s = 0; s < flow.sources.Length; s++)
                                {
                                    var rm = flow.sources[s];
                                    if (rm == null) continue;
                                    var targetRm = rm.parent != null ? rm.parent : rm;
                                    if (targetRm != null && tempSeenResourceModules.Add(targetRm))
                                    {
                                        double resMass = (targetRm.resourceType != null && IsFinite(targetRm.resourceType.resourceMass) && targetRm.resourceType.resourceMass > 0.0)
                                            ? targetRm.resourceType.resourceMass
                                            : 1.0;
                                        double amt = targetRm.ResourceAmount;
                                        if (IsFinite(amt) && amt > 0.0)
                                            probeFuelMass += amt * resMass;
                                    }
                                }
                            }
                        }
                        else
                        {
                            anyWithoutFlow = true;
                        }
                    }
                }
                catch { continue; }
            }

            if (!infiniteFuel && anyWithoutFlow && probeFuelMass <= 0.0 && rocket.resources != null)
            {
                try
                {
                    var groups = rocket.resources.globalGroups != null && rocket.resources.globalGroups.Length > 0
                        ? rocket.resources.globalGroups
                        : rocket.resources.localGroups;
                    if (groups != null)
                    {
                        for (int i = 0; i < groups.Length; i++)
                        {
                            var rm = groups[i];
                            if (rm == null) continue;
                            var targetRm = rm.parent != null ? rm.parent : rm;
                            if (targetRm != null && tempSeenResourceModules.Add(targetRm))
                            {
                                double resMass = (targetRm.resourceType != null && IsFinite(targetRm.resourceType.resourceMass) && targetRm.resourceType.resourceMass > 0.0)
                                    ? targetRm.resourceType.resourceMass
                                    : 1.0;
                                double amt = targetRm.ResourceAmount;
                                if (IsFinite(amt) && amt > 0.0)
                                    probeFuelMass += amt * resMass;
                            }
                        }
                    }
                }
                catch { }
            }

            probeThrustForce = IsFinite(totalForce) ? totalForce : 0.0;
            probeMdot = IsFinite(totalFlow) ? totalFlow : 0.0;
            probeVe = (probeMdot > 1e-6 && probeThrustForce > 1e-4) ? (probeThrustForce / probeMdot) : 0.0;
        }

        internal bool BuildFeasibilitySnapshot(Rocket rocket, AutoLandMode mode, out FeasibilitySnapshot snap)
        {
            snap = default(FeasibilitySnapshot);
            if (rocket == null || rocket.location == null || object.ReferenceEquals(rocket.location.planet, null))
                return false;

            SFS.WorldBase.Planet planet;
            Double2 pos;
            Double2 vel;
            Double2 upD;
            Double2 rightD;

            if (!TryGetLivePlanetaryKinematics(rocket, out planet, out pos, out vel, out upD, out rightD))
            {
                try
                {
                    Location loc = rocket.location.Value;
                    planet = loc.planet;
                    pos = loc.position;
                    vel = loc.velocity;
                    double rL = pos.magnitude;
                    if (planet == null || !IsFinite(rL) || rL <= 1.0)
                        return false;
                    upD = pos / rL;
                    rightD = new Double2(upD.y, -upD.x);
                }
                catch
                {
                    return false;
                }
            }

            if (planet == null) return false;
            double r = pos.magnitude;
            if (!IsFinite(r) || r <= 1.0) return false;

            double planetRadius = Math.Max(1.0, planet.Radius);
            double gNow = planet.GetGravity(r);
            if (!IsFinite(gNow) || gNow <= 0.01) gNow = 9.8;
            double gSurf = planet.GetGravity(planetRadius);
            if (!IsFinite(gSurf) || gSurf <= 0.01) gSurf = gNow;

            double rocketAngleRad = Math.Atan2(pos.y, pos.x);
            double surfaceHeight = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, rocketAngleRad);
            double altSeaLevel = r - planetRadius;

            bool isLoaded = rocket.physics != null && rocket.physics.PhysicsMode && rocket.rb2d != null && rocket.partHolder != null;
            if (isLoaded)
                RefreshLandingComponentCache(rocket);

            Vector2 localUp = upD.ToVector2;
            Vector2 thrustAxis = isLoaded ? GetRocketThrustAxis(rocket) : localUp;
            double lowestOffset = isLoaded
                ? ComputeLowestPointOffset(rocket, localUp, Math.Max(0.0, altSeaLevel - surfaceHeight))
                : 3.0;
            double trueAGL = Math.Max(0.0, (altSeaLevel - surfaceHeight) - lowestOffset);

            double vV = Double2.Dot(vel, upD);
            double vH = Double2.Dot(vel, rightD);
            double vDown = Math.Max(0.0, -vV);
            double totalSpeed = vel.magnitude;
            bool onSurface = (isLoaded && IsRocketOnSurface(rocket)) || trueAGL <= 1.5;

            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);
            SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, r, planetRadius, gNow, out double ap, out double pe);

            double activeThrust = 0.0;
            double activeAccel = 0.0;
            double activeMdot = 0.0;
            double activeVe = 0.0;
            double liveMass = 10.0;
            double activeFuelMass = 0.0;
            int activeEngCount = 0;

            if (isLoaded)
            {
                ComputeActiveEnginePhysics(
                    rocket, thrustAxis,
                    out activeThrust, out activeAccel, out activeMdot, out activeVe,
                    out liveMass, out activeFuelMass, out activeEngCount, out _);
            }
            else
            {
                try
                {
                    if (rocket.mass != null)
                        liveMass = Math.Max(0.05, rocket.mass.GetMass());
                }
                catch { liveMass = 10.0; }
            }

            double probeThrust = 0.0;
            double probeMdot = 0.0;
            double probeVe = 0.0;
            double probeFuelMass = 0.0;
            int probeEngCount = 0;
            if (activeEngCount == 0)
            {
                ProbeIntactFueledEngines(
                    rocket, thrustAxis,
                    out probeThrust, out probeMdot, out probeVe, out probeFuelMass, out probeEngCount);
            }

            bool isInfiniteFuel = false;
            try
            {
                if (SandboxSettings.main != null && SandboxSettings.main.settings != null)
                    isInfiniteFuel = SandboxSettings.main.settings.infiniteFuel;
            }
            catch { }

            double effThrust = activeEngCount > 0 ? activeThrust : probeThrust;
            double effMdot = activeEngCount > 0 ? activeMdot : probeMdot;
            double effVe = activeEngCount > 0 ? activeVe : probeVe;
            double effFuel = activeEngCount > 0 ? activeFuelMass : probeFuelMass;
            double dryMass = isInfiniteFuel ? liveMass * 0.5 : Math.Max(0.05, liveMass - Math.Max(0.0, effFuel));
            double effAccel = (effThrust > 0.0 && liveMass > 0.05) ? Math.Min(250.0, effThrust / liveMass) : 0.0;
            float fuelPct = activeEngCount > 0 ? GetRocketFuelPercent(rocket, true) : GetRocketFuelPercent(rocket, false);

            double dragFactor = 0.0;
            if (IsAtmosphericDragEnabled())
            {
                dragFactor = (mode == AutoLandMode.StarshipBellyflop)
                    ? 1.5 * Math.Max(0.25, IsFinite(cachedBellyDragArea) ? cachedBellyDragArea : 6.0)
                    : 1.5 * Math.Max(0.25, IsFinite(cachedTailDragArea) ? cachedTailDragArea : 2.2);
            }

            float minHeatVel = 250f;
            if (hasAtmo && planet != null && planet.data != null && planet.data.atmospherePhysics != null)
            {
                double mult = planet.data.atmospherePhysics.minHeatingVelocityMultiplier;
                if (IsFinite(mult) && mult > 0.05)
                    minHeatVel = (float)(250.0 * mult);
            }

            bool impactHits = false;
            double impactAngle = rocketAngleRad;
            double tti = 30.0;
            if (!onSurface)
            {
                double minSimMass = isInfiniteFuel ? liveMass : dryMass;
                impactHits = PredictBallisticImpact(
                    planet, pos, vel, planetRadius, surfaceHeight, liveMass, minSimMass,
                    dragFactor, hasAtmo, atmoHeight, minHeatVel,
                    includeEntryBraking: false,
                    activeMaxThrustForce: effThrust,
                    activeMaxMassFlow: effMdot,
                    estHoverslamAlt: 200.0,
                    postFlipDragFactor: -1.0,
                    out impactAngle, out tti, out _, out _, evaluateHeat: false);
            }

            snap.Valid = true;
            snap.Planet = planet;
            snap.PlanetName = SfsReflectionHelper.GetPlanetName(planet);
            snap.PlanetRadius = planetRadius;
            snap.Pos = pos;
            snap.Vel = vel;
            snap.RMag = r;
            snap.AltSeaLevel = altSeaLevel;
            snap.TrueAGL = trueAGL;
            snap.RocketAngleRad = rocketAngleRad;
            snap.SurfaceHeight = surfaceHeight;
            snap.GNow = gNow;
            snap.GSurf = gSurf;
            snap.VV = vV;
            snap.VH = vH;
            snap.VDown = vDown;
            snap.TotalSpeed = totalSpeed;
            snap.OnSurface = onSurface;
            snap.HasAtmo = hasAtmo;
            snap.AtmoHeight = atmoHeight;
            snap.Pe = pe;
            snap.Ap = ap;
            snap.LiveMass = liveMass;
            snap.DryMass = dryMass;
            snap.AvailableFuelMass = effFuel;
            snap.ActiveThrustForce = activeThrust;
            snap.ProbeThrustForce = probeThrust;
            snap.EffectiveMaxThrust = effThrust;
            snap.EffectiveMaxAccel = effAccel;
            snap.EffectiveMaxMdot = effMdot;
            snap.EffectiveVe = effVe;
            snap.ActiveEngineCount = activeEngCount;
            snap.ProbeEngineCount = probeEngCount;
            snap.IsInfiniteFuel = isInfiniteFuel;
            snap.CurrentFuelPct = fuelPct;
            snap.EffectiveDragFactor = dragFactor;
            snap.MinHeatVel = minHeatVel;
            snap.RequiredBaseWidth = Math.Max(3.5, (IsFinite(cachedBaseWidth) ? cachedBaseWidth : 4.0) * 1.15);
            snap.ImpactHitsSurface = impactHits;
            snap.ImpactAngleRad = impactAngle;
            snap.PredictedTimeToImpact = IsFinite(tti) ? tti : 30.0;
            return true;
        }

        public WaypointFeasibilityReport EvaluateWaypointFeasibility(Rocket rocket, LandingWaypoint wp, AutoLandMode mode)
        {
            if (!BuildFeasibilitySnapshot(rocket, mode, out FeasibilitySnapshot snap))
            {
                return new WaypointFeasibilityReport
                {
                    Level = WaypointFeasibilityLevel.Blocked,
                    ShortCode = "BLOCKED",
                    ReasonId = "Telemetri roket tidak tersedia",
                    ReasonEn = "Rocket telemetry unavailable"
                };
            }
            return EvaluateWaypointFeasibilityWithSnapshot(rocket, wp, mode, in snap);
        }

        static bool IsAngleInsidePlanetFlatZone(SFS.WorldBase.Planet planet, double angleRad)
        {
            if (planet == null || planet.data == null || !planet.data.hasTerrain || planet.data.terrain == null)
                return false;

            try
            {
                SFS.World.PlanetModules.TerrainModule terrain = planet.data.terrain;
                SFS.World.PlanetModules.TerrainModule.FlatZone[] zones = terrain.flatZones;

                if (terrain.flatZonesDifficulties != null &&
                    SFS.Base.worldBase != null &&
                    SFS.Base.worldBase.settings != null &&
                    SFS.Base.worldBase.settings.difficulty != null &&
                    terrain.flatZonesDifficulties.TryGetValue(SFS.Base.worldBase.settings.difficulty.difficulty, out var diffZones) &&
                    diffZones != null &&
                    diffZones.Length > 0)
                {
                    zones = diffZones;
                }

                if (zones == null || zones.Length == 0)
                    return false;

                double radius = Math.Max(1.0, planet.Radius);
                for (int i = 0; i < zones.Length; i++)
                {
                    var fz = zones[i];
                    if (fz == null || !IsFinite(fz.angle) || !IsFinite(fz.width) || fz.width <= 0.0)
                        continue;

                    double halfWidthRad = fz.width / (2.0 * radius);
                    if (Math.Abs(SfsReflectionHelper.WrapAngleRadians(angleRad - fz.angle)) <= halfWidthRad)
                        return true;
                }
            }
            catch
            {
            }

            return false;
        }

        static double ComputeWaypointTerrainSlopeDegrees(
            SFS.WorldBase.Planet planet,
            LandingWaypoint wp,
            double angleRad,
            double centerHeight)
        {
            if (planet == null || planet.data == null || !planet.data.hasTerrain || planet.data.terrain == null)
                return 0.0;

            if (wp != null && (wp.Kind == LandingWaypointKind.Launchpad || wp.Kind == LandingWaypointKind.SurfaceObjectPad))
                return 0.0;

            if (IsAngleInsidePlanetFlatZone(planet, angleRad))
                return 0.0;

            try
            {
                const double sampleHalfSpanMeters = 20.0;
                double safeCenterHeight = IsFinite(centerHeight) ? Math.Max(0.0, centerHeight) : 0.0;
                double surfaceRadius = Math.Max(1.0, planet.Radius + safeCenterHeight);
                double dTheta = sampleHalfSpanMeters / surfaceRadius;
                if (!IsFinite(dTheta) || dTheta <= 1e-12)
                    return 0.0;

                double hMinus = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, angleRad - dTheta);
                double hPlus = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, angleRad + dTheta);
                if (!IsFinite(hMinus) || !IsFinite(hPlus))
                    return 0.0;

                double dh = Math.Abs(hPlus - hMinus);
                double ds = 2.0 * surfaceRadius * dTheta;
                if (!IsFinite(ds) || ds <= 1e-6)
                    return 0.0;

                double slopeDeg = Math.Atan2(dh, ds) * (180.0 / Math.PI);
                if (!IsFinite(slopeDeg))
                    return 0.0;

                return Math.Max(0.0, Math.Min(89.0, slopeDeg));
            }
            catch
            {
                return 0.0;
            }
        }

        internal WaypointFeasibilityReport EvaluateWaypointFeasibilityWithSnapshot(
            Rocket rocket,
            LandingWaypoint wp,
            AutoLandMode mode,
            in FeasibilitySnapshot s)
        {
            WaypointFeasibilityReport report = new WaypointFeasibilityReport
            {
                Level = WaypointFeasibilityLevel.Clear,
                ShortCode = "OK",
                ReasonId = "Jalur & bahan bakar aman",
                ReasonEn = "Trajectory & fuel clear"
            };

            if (!s.Valid || wp == null || rocket == null)
            {
                report.Level = WaypointFeasibilityLevel.Blocked;
                report.ShortCode = "BLOCKED";
                report.ReasonId = "Target waypoint tidak valid";
                report.ReasonEn = "Invalid target waypoint";
                return report;
            }

            if (wp.Kind == LandingWaypointKind.SurfaceObjectPad)
                AutoLandWaypointScanner.RefreshObjectPadGeometry(wp, s.Planet);

            double padDistNow = Math.Abs(SfsReflectionHelper.WrapAngleRadians(s.RocketAngleRad - wp.TargetAngleRad)) * s.PlanetRadius;
            report.DistanceMeters = padDistNow;
            report.PadWidthMeters = Math.Max(0.0, wp.PadHalfWidthMeters * 2.0);

            bool hasWarning = false;
            string warnId = "";
            string warnEn = "";

            void RecordWarning(string rId, string rEn)
            {
                if (!hasWarning)
                {
                    hasWarning = true;
                    warnId = rId;
                    warnEn = rEn;
                }
            }

            WaypointFeasibilityReport MakeBlocked(string rId, string rEn)
            {
                report.Level = WaypointFeasibilityLevel.Blocked;
                report.ShortCode = "BLOCKED";
                report.ReasonId = rId;
                report.ReasonEn = rEn;
                return report;
            }

            if (wp.Kind == LandingWaypointKind.SurfaceObjectPad)
            {
                Rocket pad = wp.TargetPadRocket;
                if (pad == null || pad.location == null || object.ReferenceEquals(pad.location.planet, null) ||
                    pad.location.planet.Value != s.Planet ||
                    (pad.partHolder != null && pad.partHolder.parts != null && pad.partHolder.parts.Count == 0))
                {
                    return MakeBlocked("Objek pad hilang / beda planet", "Pad object lost / different planet");
                }

                bool padLoaded = pad.physics != null && pad.physics.PhysicsMode && pad.rb2d != null && WorldView.main != null;
                Double2 padPos = padLoaded ? WorldView.ToGlobalPosition(pad.rb2d.worldCenterOfMass) : pad.location.Value.position;
                Double2 padVel = padLoaded ? WorldView.ToGlobalVelocity(pad.rb2d.linearVelocity) : pad.location.Value.velocity;
                double padSpd = padVel.magnitude;
                double padR = padPos.magnitude;
                double padTerrH = SfsReflectionHelper.GetTerrainHeightAtAngle(s.Planet, Math.Atan2(padPos.y, padPos.x));
                double padAgl = (padR - s.PlanetRadius) - Math.Max(0.0, padTerrH);
                if (!IsFinite(padSpd) || !IsFinite(padR) || padR <= 1.0)
                    return MakeBlocked("Target pad sedang bergerak", "Target pad is moving/airborne");

                if (pad.floating)
                {
                    Double2 padUp = padPos / padR;
                    Double2 padRight = new Double2(padUp.y, -padUp.x);
                    double padVh = Math.Abs(Double2.Dot(padVel, padRight));
                    double padVv = Math.Abs(Double2.Dot(padVel, padUp));
                    if (padVh > 5.5 || padVv > 4.0)
                        return MakeBlocked("Target pad sedang bergerak", "Target pad is moving/airborne");
                }
                else if (padSpd > 3.0 || padAgl > 50.0)
                {
                    return MakeBlocked("Target pad sedang bergerak", "Target pad is moving/airborne");
                }

                report.SurfaceSlopeOrTiltDeg = wp.PadDeckTiltDeg;
                if (wp.PadGeometryMeasuredLive)
                {
                    if (wp.PadDeckTiltDeg > 12.0)
                    {
                        return MakeBlocked(
                            string.Format(CultureInfo.InvariantCulture, "Dek pad terlalu miring ({0:0.#}°)", wp.PadDeckTiltDeg),
                            string.Format(CultureInfo.InvariantCulture, "Pad deck too tilted ({0:0.#}°)", wp.PadDeckTiltDeg));
                    }
                    if (wp.PadDeckTiltDeg > 6.0)
                    {
                        RecordWarning(
                            string.Format(CultureInfo.InvariantCulture, "Dek pad agak miring ({0:0.#}°)", wp.PadDeckTiltDeg),
                            string.Format(CultureInfo.InvariantCulture, "Pad deck slightly tilted ({0:0.#}°)", wp.PadDeckTiltDeg));
                    }

                    double padWidth = wp.PadHalfWidthMeters * 2.0;
                    double reqWidth = s.RequiredBaseWidth;
                    if (padWidth < reqWidth)
                    {
                        return MakeBlocked(
                            string.Format(CultureInfo.InvariantCulture, "Pad terlalu sempit ({0:0.#}m < {1:0.#}m)", padWidth, reqWidth),
                            string.Format(CultureInfo.InvariantCulture, "Pad too narrow ({0:0.#}m < {1:0.#}m)", padWidth, reqWidth));
                    }
                    if (padWidth < reqWidth * 1.45)
                    {
                        RecordWarning(
                            string.Format(CultureInfo.InvariantCulture, "Dek pad sempit ({0:0.#}m)", padWidth),
                            string.Format(CultureInfo.InvariantCulture, "Tight pad deck ({0:0.#}m)", padWidth));
                    }
                }
            }
            else
            {
                double slopeDeg = ComputeWaypointTerrainSlopeDegrees(s.Planet, wp, wp.TargetAngleRad, wp.TargetSurfaceHeight);
                report.SurfaceSlopeOrTiltDeg = slopeDeg;
                if (slopeDeg > 18.0)
                {
                    return MakeBlocked(
                        string.Format(CultureInfo.InvariantCulture, "Medan terlalu curam ({0:0.#}°)", slopeDeg),
                        string.Format(CultureInfo.InvariantCulture, "Terrain too steep ({0:0.#}°)", slopeDeg));
                }
                if (slopeDeg > 10.0)
                {
                    RecordWarning(
                        string.Format(CultureInfo.InvariantCulture, "Medan miring ({0:0.#}°)", slopeDeg),
                        string.Format(CultureInfo.InvariantCulture, "Sloped terrain ({0:0.#}°)", slopeDeg));
                }
            }

            double twr = s.GSurf > 0.01 ? (s.EffectiveMaxThrust / (s.LiveMass * s.GSurf)) : 0.0;
            report.LiveTwr = twr;

            if (s.ActiveEngineCount == 0 && s.ProbeEngineCount > 0)
            {
                RecordWarning("Nyalakan mesin landing", "Enable landing engines");
            }
            if (twr <= 1.05)
            {
                return MakeBlocked(
                    string.Format(CultureInfo.InvariantCulture, "TWR tidak cukup ({0:0.00} <= 1.05)", twr),
                    string.Format(CultureInfo.InvariantCulture, "Insufficient TWR ({0:0.00} <= 1.05)", twr));
            }
            if (twr < 1.25)
            {
                RecordWarning(
                    string.Format(CultureInfo.InvariantCulture, "TWR rendah ({0:0.00})", twr),
                    string.Format(CultureInfo.InvariantCulture, "Low TWR ({0:0.00})", twr));
            }

            double dvAvail = s.IsInfiniteFuel
                ? double.PositiveInfinity
                : ((s.EffectiveVe > 10.0 && s.DryMass > 0.04 && s.LiveMass > s.DryMass)
                    ? s.EffectiveVe * Math.Log(s.LiveMass / s.DryMass)
                    : 0.0);
            report.AvailableDvMs = dvAvail;

            double nominalThr = twr < 1.55 ? AutoLandTuning.LowTwrMaxNominalThrottle : AutoLandTuning.NominalBurnThrottle;
            ComputePhysicsLandingFuelReserve(
                s.Planet, s.HasAtmo, s.AtmoHeight, wp.TargetSurfaceHeight, s.TrueAGL, s.TotalSpeed, s.GNow, s.MinHeatVel,
                s.EffectiveDragFactor, s.LiveMass, s.AvailableFuelMass, s.EffectiveMaxThrust, s.EffectiveMaxMdot,
                s.EffectiveVe, nominalThr, s.CurrentFuelPct,
                out double reqLandFuelMass, out _, out bool hasValidMassIsp, out _);

            double dvLanding;
            if (s.IsInfiniteFuel)
            {
                dvLanding = 0.0;
            }
            else if (hasValidMassIsp && s.EffectiveVe > 10.0 && reqLandFuelMass > 0.0)
            {
                dvLanding = s.EffectiveVe * Math.Log((s.DryMass + reqLandFuelMass) / Math.Max(0.05, s.DryMass));
            }
            else
            {
                double vEst = Math.Sqrt(Math.Max(0.0, s.TotalSpeed * s.TotalSpeed + 2.0 * s.GNow * Math.Max(0.0, s.TrueAGL)));
                if (s.HasAtmo) vEst = Math.Min(vEst, 320.0);
                dvLanding = Math.Max(60.0, vEst * 1.15);
            }

            double missM = padDistNow;
            double dvReach = 0.0;
            bool inStableOrbit = !s.OnSurface && !s.ImpactHitsSurface && s.Pe > (s.HasAtmo ? s.AtmoHeight * 0.5 : 500.0);

            if (s.OnSurface && s.TrueAGL < 25.0 && s.TotalSpeed < 3.0 && !autoLandActive)
            {
                missM = padDistNow;
                dvReach = padDistNow > 40.0
                    ? Math.Sqrt(s.GSurf * padDistNow) * (s.HasAtmo ? 1.25 : 1.05)
                    : 0.0;
            }
            else if (inStableOrbit)
            {
                double mu = s.GNow * s.RMag * s.RMag;
                double aNow = Math.Max(s.RMag * 0.6, s.PlanetRadius + 0.5 * (s.Ap + s.Pe));
                double vOrb = Math.Sqrt(Math.Max(0.0, mu * (2.0 / s.RMag - 1.0 / aNow)));
                double rPeTarget = s.HasAtmo
                    ? Math.Max(s.PlanetRadius * 0.75, s.PlanetRadius + Math.Max(-4000.0, s.AtmoHeight * 0.25))
                    : (s.PlanetRadius + wp.TargetSurfaceHeight);
                double rApoForDeorbit = Math.Max(s.RMag, s.PlanetRadius + s.Ap);
                double aDeorbit = 0.5 * (rApoForDeorbit + rPeTarget);
                double vDeorbit = Math.Sqrt(Math.Max(0.0, mu * (2.0 / s.RMag - 1.0 / Math.Max(1.0, aDeorbit))));
                dvReach = Math.Max(12.0, Math.Abs(vOrb - vDeorbit));
                missM = 0.0;
            }
            else
            {
                missM = SfsReflectionHelper.WrapAngleRadians(s.ImpactAngleRad - wp.TargetAngleRad) * s.PlanetRadius;
                double tRem = Math.Max(6.0, s.PredictedTimeToImpact);
                dvReach = (Math.Abs(missM) / tRem) * (s.HasAtmo ? 1.28 : 1.05);
            }

            report.PredictedMissMeters = missM;
            double dvTotal = dvReach + dvLanding;
            report.RequiredDvMs = dvTotal;

            if (!s.IsInfiniteFuel)
            {
                if (dvAvail < dvTotal * 1.03)
                {
                    return MakeBlocked(
                        string.Format(CultureInfo.InvariantCulture, "Fuel tidak cukup (butuh {0:0} m/s, ada {1:0} m/s)", dvTotal, dvAvail),
                        string.Format(CultureInfo.InvariantCulture, "Insufficient dV (need {0:0} m/s, have {1:0} m/s)", dvTotal, dvAvail));
                }
                if (dvAvail < dvTotal * 1.18)
                {
                    RecordWarning(
                        string.Format(CultureInfo.InvariantCulture, "Margin fuel tipis (sisa {0:0} m/s dV)", Math.Max(0.0, dvAvail - dvTotal)),
                        string.Format(CultureInfo.InvariantCulture, "Tight fuel margin (+{0:0} m/s dV)", Math.Max(0.0, dvAvail - dvTotal)));
                }
            }

            if (!s.OnSurface && s.TrueAGL < 3000.0 && s.VV <= 5.0)
            {
                double tRemLow = Math.Max(1.0, (2.0 * s.TrueAGL) / Math.Max(s.VDown + 2.0, 6.0));
                double aLatSafe = Math.Min(s.EffectiveMaxAccel * 0.30, s.GNow * 0.42);
                double maxDivertM = 0.28 * aLatSafe * tRemLow * tRemLow + Math.Abs(s.VH) * tRemLow * 0.25 + 15.0;

                if (((autoLandActive && landPhase == LandingPhase.TerminalAlignment) || s.TrueAGL < 120.0) &&
                    padDistNow > 30.0)
                {
                    return MakeBlocked(
                        "Sudah fase Terminal, terlalu dekat untuk pindah pad",
                        "In terminal phase, too close to divert");
                }

                if (Math.Abs(missM) > maxDivertM && s.TrueAGL < 2200.0)
                {
                    return MakeBlocked(
                        string.Format(CultureInfo.InvariantCulture, "Jangkauan belok tidak cukup ({0:0}m > {1:0}m)", Math.Abs(missM), maxDivertM),
                        string.Format(CultureInfo.InvariantCulture, "Beyond lateral divert envelope ({0:0}m > {1:0}m)", Math.Abs(missM), maxDivertM));
                }

                if (Math.Abs(missM) > maxDivertM * 0.78 && s.TrueAGL < 2200.0)
                {
                    RecordWarning(
                        "Manuver belok tajam menuju pad",
                        "Aggressive lateral divert required");
                }
            }

            if (hasWarning)
            {
                report.Level = WaypointFeasibilityLevel.Warning;
                report.ShortCode = "WARN";
                report.ReasonId = warnId;
                report.ReasonEn = warnEn;
                return report;
            }

            return report;
        }

        public bool TrySetLandingWaypoint(LandingWaypoint wp, out WaypointFeasibilityReport report)
        {
            AutoLandMode mode = autoLandActive ? landEffectiveMode : preferredUiAutoLandMode;
            return TrySetLandingWaypoint(wp, mode, out report);
        }

        public bool TrySetLandingWaypoint(LandingWaypoint wp, AutoLandMode mode, out WaypointFeasibilityReport report)
        {
            Rocket rocket = GetControlledRocket() ?? GetActivePlayerRocket();
            report = EvaluateWaypointFeasibility(rocket, wp, mode);

            if (report.Level == WaypointFeasibilityLevel.Blocked)
            {
                string wpName = wp?.DisplayName ?? "Waypoint";
                string msg = Localization.T(
                    $"Diblokir: {wpName} · {report.LocalizedReason}",
                    $"Blocked: {wpName} · {report.LocalizedReason}");
                SafeMsgLog(msg);
                AutoLandWaypointUI.RecordBlockedAttempt(msg);
                FlightMonitorUI.RefreshDisplay();
                return false;
            }

            bool targetChanged = activeLandingWaypoint == null ||
                                 !string.Equals(activeLandingWaypoint.Id, wp.Id, StringComparison.Ordinal) ||
                                 Math.Abs(SfsReflectionHelper.WrapAngleRadians(activeLandingWaypoint.TargetAngleRad - wp.TargetAngleRad)) >= 1e-7 ||
                                 Math.Abs(activeLandingWaypoint.TargetSurfaceHeight - wp.TargetSurfaceHeight) >= 0.1 ||
                                 !ReferenceEquals(activeLandingWaypoint.TargetPadRocket, wp.TargetPadRocket);

            activeLandingWaypoint = wp;
            activeWaypointFeasibility = report;
            activeWaypointAlarmActive = (report.Level != WaypointFeasibilityLevel.Clear);
            activeWaypointAlarmText = report.LocalizedReason;
            nextWaypointWatchdogTime = Time.unscaledTime + 0.5f;
            lastLoggedWatchdogLevel = report.Level;
            lastLoggedWatchdogReason = report.LocalizedReason;

            landResolvedName = wp.DisplayName ?? "Surface";
            landTargetAngleRad = wp.TargetAngleRad;
            landTargetTerrainHeight = wp.TargetSurfaceHeight;

            if (targetChanged)
            {
                landBallisticCacheValid = false;
                landBbSolveCacheValid = false;
                landBoostbackHasSolvedVh = false;
                landStarshipProbeValid = false;
                nextDetailTextTime = 0f;

                if (report.Level == WaypointFeasibilityLevel.Warning)
                {
                    SafeMsgLog(Localization.T(
                        $"Peringatan: {landResolvedName} · {report.LocalizedReason}",
                        $"Warn: {landResolvedName} · {report.LocalizedReason}"));
                }
                else
                {
                    SafeMsgLog(Localization.T(
                        $"Waypoint Auto-Land -> {landResolvedName}",
                        $"Auto-Land Waypoint -> {landResolvedName}"));
                }
            }

            AutoLandWaypointUI.ClearBlockedAttempt();
            FlightMonitorUI.RefreshDisplay();
            return true;
        }

        public bool TryEngageManualWaypointAutoLand(LandingWaypoint wp, AutoLandMode mode, out WaypointFeasibilityReport report)
        {
            LandingWaypoint targetWp = wp ?? activeLandingWaypoint;
            if (targetWp == null)
            {
                report = new WaypointFeasibilityReport
                {
                    Level = WaypointFeasibilityLevel.Blocked,
                    ShortCode = "BLOCKED",
                    ReasonId = "Pilih waypoint terlebih dahulu",
                    ReasonEn = "Select a waypoint first"
                };
                string emptyMsg = Localization.T("Pilih waypoint terlebih dahulu", "Select a waypoint first");
                SafeMsgLog(emptyMsg);
                AutoLandWaypointUI.RecordBlockedAttempt(emptyMsg);
                FlightMonitorUI.RefreshDisplay();
                return false;
            }

            if (!TrySetLandingWaypoint(targetWp, mode, out report))
                return false;

            preferredUiAutoLandMode = mode;
            Rocket rocket = GetControlledRocket() ?? GetActivePlayerRocket();
            if (rocket == null)
            {
                report.Level = WaypointFeasibilityLevel.Blocked;
                report.ShortCode = "BLOCKED";
                report.ReasonId = "Roket aktif tidak ditemukan";
                report.ReasonEn = "Active rocket not found";
                return false;
            }

            for (int i = FlightComputerManager.ActiveComputers.Count - 1; i >= 0; i--)
            {
                FlightComputer other = FlightComputerManager.ActiveComputers[i];
                if (other != null &&
                    other != this &&
                    other.IsRunning &&
                    !other.IsArmedWaiting &&
                    other.GetControlledRocket() == rocket)
                {
                    other.AbortProgram();
                }
            }

            if (autoLandActive && !landCompleted && !landIsCatchMode && (landRequestedMode == mode || landEffectiveMode == mode))
            {
                CurrentRunningText = Localization.T($"Auto-Land -> {targetWp.DisplayName}", $"Auto-Land -> {targetWp.DisplayName}");
                FlightMonitorUI.RefreshDisplay();
                return true;
            }

            ResetAllFlightState(rocket, resetLaunchpadCapture: false, zeroThrottleAndRcs: false);
            boundRocket = rocket;
            IsArmedWaiting = false;
            IsRunning = true;
            HasFinishedProgram = false;
            StatusState = MonitorStatusState.Running;
            StatusBadge = "AUTO-LAND";
            CurrentPhaseName = mode == AutoLandMode.StarshipBellyflop ? "Starship Auto-Land" : "Booster Auto-Land";
            CurrentRunningText = $"Auto-Land -> {targetWp.DisplayName}";
            CurrentDetailText = "";
            UpcomingQueue.Clear();
            FlightMonitorUI.RefreshDisplay();

            programRoutine = StartCoroutine(RunManualWaypointAutoLandCoroutine(targetWp, mode));
            return true;
        }

        IEnumerator RunManualWaypointAutoLandCoroutine(LandingWaypoint wp, AutoLandMode mode)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            yield return StartCoroutine(ExecuteAutoLand(wp != null ? wp.DisplayName : "Launchpad", AutoLandTuning.DefaultTouchdownSpeed, mode));
            if (HasRunBeenInvalidated(runGen, ref lastWt))
                yield break;

            IsRunning = false;
            HasFinishedProgram = true;
            if (landAbortedByFailure)
            {
                StatusState = MonitorStatusState.Aborted;
                StatusBadge = "ABORTED";
            }
            else
            {
                StatusState = MonitorStatusState.Completed;
                StatusBadge = "LANDED";
                CurrentRunningText = Localization.T(
                    $"Mendarat di {landResolvedName}",
                    $"Landed at {landResolvedName}");
            }
            FlightMonitorUI.RefreshDisplay();
        }

        public void ClearLandingWaypointOverride()
        {
            activeLandingWaypoint = null;
            activeWaypointFeasibility = default(WaypointFeasibilityReport);
            activeWaypointAlarmActive = false;
            activeWaypointAlarmText = "";
            lastLoggedWatchdogLevel = WaypointFeasibilityLevel.Clear;
            lastLoggedWatchdogReason = "";

            if (autoLandActive && !landCompleted)
            {
                Rocket rocket = GetControlledRocket();
                if (rocket != null)
                {
                    SfsReflectionHelper.TryResolveLandmark(
                        rocket,
                        "Launchpad",
                        launchpadAngleRad,
                        launchPlanetName,
                        launchpadCaptured,
                        out landResolvedName,
                        out landTargetAngleRad,
                        out landTargetTerrainHeight);
                    landBallisticCacheValid = false;
                    landBbSolveCacheValid = false;
                    landBoostbackHasSolvedVh = false;
                    landStarshipProbeValid = false;
                }
            }

            AutoLandWaypointUI.ClearBlockedAttempt();
            FlightMonitorUI.RefreshDisplay();
        }

        internal bool TryApplyPreselectedOrObjectWaypointOnExecuteAutoLand(Rocket rocket, string landmarkQuery)
        {
            if (rocket == null || rocket.location == null || object.ReferenceEquals(rocket.location.planet, null))
                return false;

            SFS.WorldBase.Planet planet = rocket.location.planet.Value;
            if (planet == null)
                return false;
            string planetName = SfsReflectionHelper.GetPlanetName(planet);

            if (activeLandingWaypoint != null)
            {
                bool samePlanet = string.IsNullOrEmpty(activeLandingWaypoint.PlanetName) ||
                                  string.Equals(activeLandingWaypoint.PlanetName, planetName, StringComparison.OrdinalIgnoreCase);
                if (activeLandingWaypoint.Kind == LandingWaypointKind.SurfaceObjectPad)
                {
                    if (AutoLandWaypointScanner.RefreshObjectPadGeometry(activeLandingWaypoint, planet))
                    {
                        landResolvedName = activeLandingWaypoint.DisplayName ?? "Custom Pad";
                        landTargetAngleRad = activeLandingWaypoint.TargetAngleRad;
                        landTargetTerrainHeight = activeLandingWaypoint.TargetSurfaceHeight;
                        return true;
                    }
                    activeLandingWaypoint = null;
                    activeWaypointAlarmActive = true;
                    activeWaypointAlarmText = Localization.T("Pad target hilang -> kembali ke default", "Target pad lost -> reverted to default");
                }
                else if (samePlanet)
                {
                    landResolvedName = activeLandingWaypoint.DisplayName ?? "Surface";
                    landTargetAngleRad = activeLandingWaypoint.TargetAngleRad;
                    landTargetTerrainHeight = activeLandingWaypoint.TargetSurfaceHeight;
                    return true;
                }
            }

            if (!string.IsNullOrEmpty(landmarkQuery))
            {
                LandingWaypoint matchedPad = AutoLandWaypointScanner.FindSurfaceObjectPadByName(
                    rocket, landmarkQuery, launchpadAngleRad, launchPlanetName, launchpadCaptured);
                if (matchedPad != null)
                {
                    activeLandingWaypoint = matchedPad;
                    AutoLandWaypointScanner.RefreshObjectPadGeometry(matchedPad, planet);
                    landResolvedName = matchedPad.DisplayName ?? "Custom Pad";
                    landTargetAngleRad = matchedPad.TargetAngleRad;
                    landTargetTerrainHeight = matchedPad.TargetSurfaceHeight;
                    return true;
                }
            }

            return false;
        }

        internal void RefreshActiveWaypointTargetAndWatchdog(Rocket rocket)
        {
            if (activeLandingWaypoint == null || rocket == null || landCompleted)
                return;

            SFS.WorldBase.Planet planet = (rocket.location != null && !object.ReferenceEquals(rocket.location.planet, null))
                ? rocket.location.planet.Value
                : null;
            if (planet == null)
                return;

            if (activeLandingWaypoint.Kind == LandingWaypointKind.SurfaceObjectPad)
            {
                if (AutoLandWaypointScanner.RefreshObjectPadGeometry(activeLandingWaypoint, planet))
                {
                    landTargetAngleRad = activeLandingWaypoint.TargetAngleRad;
                    landTargetTerrainHeight = activeLandingWaypoint.TargetSurfaceHeight;
                    landResolvedName = activeLandingWaypoint.DisplayName ?? landResolvedName;
                }
            }

            if (Time.unscaledTime < nextWaypointWatchdogTime)
                return;
            nextWaypointWatchdogTime = Time.unscaledTime + 0.50f;

            AutoLandMode evalMode = autoLandActive ? landEffectiveMode : preferredUiAutoLandMode;
            WaypointFeasibilityReport rep = EvaluateWaypointFeasibility(rocket, activeLandingWaypoint, evalMode);
            activeWaypointFeasibility = rep;
            activeWaypointAlarmActive = (rep.Level != WaypointFeasibilityLevel.Clear);
            activeWaypointAlarmText = rep.LocalizedReason;

            if (rep.Level != WaypointFeasibilityLevel.Clear)
            {
                string reason = rep.LocalizedReason;
                bool escalated = rep.Level > lastLoggedWatchdogLevel || !string.Equals(reason, lastLoggedWatchdogReason, StringComparison.Ordinal);
                if (escalated || Time.unscaledTime >= nextWaypointAlarmMsgTime)
                {
                    nextWaypointAlarmMsgTime = Time.unscaledTime + 6.0f;
                    lastLoggedWatchdogLevel = rep.Level;
                    lastLoggedWatchdogReason = reason;
                    string tag = rep.Level == WaypointFeasibilityLevel.Blocked ? "Alert:" : "Warn:";
                    SafeMsgLog($"{tag} {activeLandingWaypoint.DisplayName} · {reason}");
                    FlightMonitorUI.RefreshDisplay();
                }
            }
            else if (lastLoggedWatchdogLevel != WaypointFeasibilityLevel.Clear)
            {
                lastLoggedWatchdogLevel = WaypointFeasibilityLevel.Clear;
                lastLoggedWatchdogReason = "";
                FlightMonitorUI.RefreshDisplay();
            }
        }

        public Rocket GetNeededLandingPadRocket()
        {
            if (!autoLandActive || landCompleted || activeLandingWaypoint == null ||
                activeLandingWaypoint.Kind != LandingWaypointKind.SurfaceObjectPad ||
                activeLandingWaypoint.TargetPadRocket == null)
            {
                return null;
            }

            Rocket self = GetControlledRocket();
            Rocket pad = activeLandingWaypoint.TargetPadRocket;
            if (self == null || pad == null || pad == self ||
                self.location == null || pad.location == null ||
                object.ReferenceEquals(self.location.planet, null) ||
                object.ReferenceEquals(pad.location.planet, null))
            {
                return null;
            }

            try
            {
                SFS.WorldBase.Planet pSelf = self.location.planet.Value;
                SFS.WorldBase.Planet pPad = pad.location.planet.Value;
                if (pSelf == null || pPad != pSelf)
                    return null;

                Double2 selfPos = (self.physics != null && self.physics.PhysicsMode && self.rb2d != null && WorldView.main != null)
                    ? WorldView.ToGlobalPosition(self.rb2d.worldCenterOfMass)
                    : self.location.Value.position;
                Double2 padPos = (pad.physics != null && pad.physics.PhysicsMode && pad.rb2d != null && WorldView.main != null)
                    ? WorldView.ToGlobalPosition(pad.rb2d.worldCenterOfMass)
                    : pad.location.Value.position;

                return (padPos - selfPos).sqrMagnitude < (4500.0 * 4500.0) ? pad : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public static class AutoLandWaypointUI
    {
        sealed class Refresher : MonoBehaviour
        {
            float timer = 0f;
            void Update()
            {
                timer += Time.unscaledDeltaTime;
                if (timer >= 0.28f)
                {
                    timer = 0f;
                    RefreshContents(forceRescan: false);
                }
            }
        }

        struct WaypointEntry
        {
            public LandingWaypoint Waypoint;
            public WaypointFeasibilityReport Report;
        }

        const int RowsPerPage = 6;
        static GameObject holder;
        static readonly int WinID = Builder.GetRandomID();

        static Button modeToggleButton;
        static Label alarmBannerLabel;
        static Button[] rowButtons = new Button[RowsPerPage];
        static Label pageLabel;
        static Button engageButton;

        static readonly List<WaypointEntry> cachedEntries = new List<WaypointEntry>();
        static int scrollOffset = 0;
        static AutoLandMode selectedMode = AutoLandMode.Normal;
        static float lastScanTime = -999f;
        static bool modeSyncedFromComputer = false;

        static string transientBlockBannerText = "";
        static float transientBlockExpireTime = -999f;

        static readonly Color ColorTextPrimary = Color.white;
        static readonly Color ColorTextSoft = new Color(0.88f, 0.90f, 0.94f, 1f);
        static readonly Color ColorTextMuted = new Color(0.66f, 0.69f, 0.74f, 1f);
        static readonly Color ColorTextBlockedHover = new Color(0.76f, 0.80f, 0.85f, 1f);
        static readonly Color HoverBgNormal = new Color(0.24f, 0.27f, 0.32f, 1f);
        static readonly Color HoverBgSelected = new Color(0.28f, 0.32f, 0.38f, 1f);
        static readonly Color HoverBgBlocked = new Color(0.17f, 0.19f, 0.23f, 1f);

        static bool buttonPcInitialized = false;
        static System.Type buttonPcType;
        static FieldInfo buttonPcColorField;
        static FieldInfo buttonPcOverColorField;
        static FieldInfo buttonPcBackOverField;
        static FieldInfo buttonPcOverField;
        static MethodInfo buttonPcSetSelectedMethod;

        public static bool IsOpen => holder != null && holder.activeSelf;

        static void EnsureButtonPcReflection()
        {
            if (buttonPcInitialized) return;
            buttonPcInitialized = true;
            try
            {
                buttonPcType = AccessTools.TypeByName("SFS.UI.ButtonPC");
                if (buttonPcType != null)
                {
                    buttonPcColorField = AccessTools.Field(buttonPcType, "Color");
                    buttonPcOverColorField = AccessTools.Field(buttonPcType, "OverColor");
                    buttonPcBackOverField = AccessTools.Field(buttonPcType, "ButtonBackOver");
                    buttonPcOverField = AccessTools.Field(buttonPcType, "over");
                    buttonPcSetSelectedMethod = AccessTools.Method(buttonPcType, "SetSelected", new System.Type[] { typeof(bool) });
                }
            }
            catch
            {
            }
        }

        static void ApplyButtonVisual(Button btn, Color textColor, Color hoverTextColor, Color hoverBgRgb, float alpha)
        {
            if (btn == null || (Transform)btn == null) return;
            EnsureButtonPcReflection();

            bool isOver = false;
            try
            {
                Component bpc = buttonPcType != null ? ((Transform)btn).GetComponent(buttonPcType) : null;
                if (bpc != null)
                {
                    buttonPcColorField?.SetValue(bpc, textColor);
                    buttonPcOverColorField?.SetValue(bpc, hoverTextColor);

                    if (buttonPcBackOverField != null)
                    {
                        UnityEngine.UI.Image backOver = buttonPcBackOverField.GetValue(bpc) as UnityEngine.UI.Image;
                        if (backOver != null)
                        {
                            float curA = backOver.color.a;
                            backOver.color = new Color(hoverBgRgb.r, hoverBgRgb.g, hoverBgRgb.b, curA);
                        }
                    }

                    if (buttonPcOverField != null)
                    {
                        object overObj = buttonPcOverField.GetValue(bpc);
                        if (overObj is bool b)
                            isOver = b;
                    }
                }
            }
            catch
            {
            }

            btn.TextColor = isOver ? hoverTextColor : textColor;
            GameObject go = ((Transform)btn).gameObject;
            CanvasGroup cg = go.GetComponent<CanvasGroup>();
            if (cg == null) cg = go.AddComponent<CanvasGroup>();
            cg.alpha = Mathf.Clamp(alpha, 0.25f, 1f);
        }

        static void ClearButtonSelection(Button btn)
        {
            try
            {
                if (btn != null && (Transform)btn != null)
                {
                    EnsureButtonPcReflection();
                    Component bpc = buttonPcType != null ? ((Transform)btn).GetComponent(buttonPcType) : null;
                    if (bpc != null)
                        buttonPcSetSelectedMethod?.Invoke(bpc, new object[] { false });
                }
            }
            catch
            {
            }

            try
            {
                if (UnityEngine.EventSystems.EventSystem.current != null)
                    UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
            }
            catch
            {
            }
        }

        static string GetShortBlockTag(in WaypointFeasibilityReport rep)
        {
            string r = rep.ReasonEn ?? "";
            if (r.IndexOf("Terrain too steep", StringComparison.OrdinalIgnoreCase) >= 0)
                return Localization.T("Terlalu curam", "Too steep");
            if (r.IndexOf("Pad deck too tilted", StringComparison.OrdinalIgnoreCase) >= 0)
                return Localization.T("Dek miring", "Pad tilted");
            if (r.IndexOf("Pad too narrow", StringComparison.OrdinalIgnoreCase) >= 0)
                return Localization.T("Pad sempit", "Pad narrow");
            if (r.IndexOf("moving/airborne", StringComparison.OrdinalIgnoreCase) >= 0)
                return Localization.T("Pad bergerak", "Pad moving");
            if (r.IndexOf("Pad object lost", StringComparison.OrdinalIgnoreCase) >= 0)
                return Localization.T("Pad hilang", "Pad lost");
            if (r.IndexOf("Insufficient TWR", StringComparison.OrdinalIgnoreCase) >= 0)
                return rep.LiveTwr <= 0.01 ? Localization.T("Tanpa mesin", "No engine") : Localization.T("TWR rendah", "Low TWR");
            if (r.IndexOf("Insufficient dV", StringComparison.OrdinalIgnoreCase) >= 0)
                return Localization.T("dV kurang", "Low dV");
            if (r.IndexOf("divert", StringComparison.OrdinalIgnoreCase) >= 0 ||
                r.IndexOf("Terminal", StringComparison.OrdinalIgnoreCase) >= 0)
                return Localization.T("Di luar jangkauan", "Out of range");
            return Localization.T("Diblokir", "Blocked");
        }

        static void AddDivider(Window win, float width)
        {
            GameObject div = new GameObject("Divider");
            div.transform.SetParent((Transform)win, false);
            UnityEngine.UI.Image img = div.AddComponent<UnityEngine.UI.Image>();
            img.color = new Color(1f, 1f, 1f, 0.08f);
            img.raycastTarget = false;
            ModUiStyleHelper.SetFixedSize(div.transform, width, 1f);
        }

        internal static void RecordBlockedAttempt(string message)
        {
            transientBlockBannerText = message ?? "";
            transientBlockExpireTime = Time.unscaledTime + 5.0f;
        }

        internal static void ClearBlockedAttempt()
        {
            transientBlockBannerText = "";
            transientBlockExpireTime = -999f;
        }

        internal static bool TryGetTransientBlockBanner(out string text)
        {
            if (!string.IsNullOrEmpty(transientBlockBannerText) && Time.unscaledTime < transientBlockExpireTime)
            {
                text = transientBlockBannerText;
                return true;
            }
            text = "";
            return false;
        }

        public static void ToggleGUI()
        {
            if (IsOpen) CloseGUI();
            else OpenGUI();
        }

        public static void CloseGUI()
        {
            try
            {
                if (holder != null)
                    UnityEngine.Object.Destroy(holder);
            }
            catch { }
            holder = null;
            modeToggleButton = null;
            alarmBannerLabel = null;
            pageLabel = null;
            engageButton = null;
            for (int i = 0; i < rowButtons.Length; i++)
                rowButtons[i] = null;
            cachedEntries.Clear();
            scrollOffset = 0;
            modeSyncedFromComputer = false;
        }

        public static void OpenGUI()
        {
            try
            {
                CloseGUI();
                holder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "AutoLandWaypointSelectorUI");
                holder.AddComponent<Refresher>();

                Window win = Builder.CreateWindow(holder.transform, WinID, 476, 552, 180, 120, true, true, 0.92f,
                    Localization.T("Target Pendaratan", "Landing Target"));
                win.CreateLayoutGroup(ModType.Vertical, TextAnchor.UpperCenter, 7, new RectOffset(12, 12, 8, 14));
                PlatformCompat.ApplyMobileWindowLayout(holder, win, 476f, 552f, dockTopRight: false, reserveBottomControls: true);

                Container headerRow = Builder.CreateContainer(win);
                headerRow.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 6);
                ModUiStyleHelper.SetFixedSize((Transform)headerRow, 452, 34);

                modeToggleButton = Builder.CreateButton(headerRow, 196, 34, 0, 0, OnModeToggleClicked, "Mode: Booster");
                ApplyButtonVisual(modeToggleButton, ColorTextPrimary, ColorTextPrimary, HoverBgNormal, 1.0f);
                Button refreshBtn = Builder.CreateButton(headerRow, 124, 34, 0, 0, () => RefreshContents(forceRescan: true),
                    Localization.T("Segarkan", "Refresh"));
                ApplyButtonVisual(refreshBtn, ColorTextPrimary, ColorTextPrimary, HoverBgNormal, 1.0f);
                Button closeBtn = Builder.CreateButton(headerRow, 120, 34, 0, 0, CloseGUI,
                    Localization.T("Tutup", "Close"));
                ApplyButtonVisual(closeBtn, ColorTextPrimary, ColorTextPrimary, HoverBgNormal, 1.0f);

                alarmBannerLabel = Builder.CreateLabel(win, 452, 38, 0, 0, "");
                alarmBannerLabel.Color = ColorTextMuted;
                alarmBannerLabel.FontSize = 12.5f;
                alarmBannerLabel.AutoFontResize = true;
                ModUiStyleHelper.SetLabelAlignment(alarmBannerLabel, 513);

                AddDivider(win, 452);

                Box listBox = Builder.CreateBox(win, 452, 326, 0, 0, 0.24f);
                listBox.CreateLayoutGroup(ModType.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(8, 8, 8, 8));
                ModUiStyleHelper.SetFixedSize((Transform)listBox, 452, 326);

                for (int i = 0; i < RowsPerPage; i++)
                {
                    int slot = i;
                    Button btn = Builder.CreateButton(listBox, 434, 40, 0, 0, () => OnRowClicked(slot), "");
                    ApplyButtonVisual(btn, ColorTextSoft, ColorTextPrimary, HoverBgNormal, 0.94f);
                    rowButtons[i] = btn;
                }

                Container pageRow = Builder.CreateContainer(listBox);
                pageRow.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 8);
                ModUiStyleHelper.SetFixedSize((Transform)pageRow, 434, 28);

                Button prevBtn = Builder.CreateButton(pageRow, 116, 26, 0, 0, () => ChangeScroll(-RowsPerPage),
                    Localization.T("Sebelumnya", "Prev"));
                ApplyButtonVisual(prevBtn, ColorTextSoft, ColorTextPrimary, HoverBgNormal, 1.0f);
                pageLabel = Builder.CreateLabel(pageRow, 186, 26, 0, 0, "1 / 1");
                pageLabel.Color = ColorTextMuted;
                pageLabel.FontSize = 12.5f;
                ModUiStyleHelper.SetLabelAlignment(pageLabel, 514);
                Button nextBtn = Builder.CreateButton(pageRow, 116, 26, 0, 0, () => ChangeScroll(RowsPerPage),
                    Localization.T("Berikutnya", "Next"));
                ApplyButtonVisual(nextBtn, ColorTextSoft, ColorTextPrimary, HoverBgNormal, 1.0f);

                Container actionRow = Builder.CreateContainer(win);
                actionRow.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 8);
                ModUiStyleHelper.SetFixedSize((Transform)actionRow, 452, 38);

                engageButton = Builder.CreateButton(actionRow, 222, 36, 0, 0, OnEngageClicked,
                    Localization.T("Auto Land", "Auto Land"));
                ApplyButtonVisual(engageButton, ColorTextMuted, ColorTextBlockedHover, HoverBgBlocked, 0.68f);
                Button clearBtn = Builder.CreateButton(actionRow, 222, 36, 0, 0, OnClearOverrideClicked,
                    Localization.T("Hapus", "Clear"));
                ApplyButtonVisual(clearBtn, ColorTextPrimary, ColorTextPrimary, HoverBgNormal, 1.0f);

                RefreshContents(forceRescan: true);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("WaypointUI_Open", "AutoLandWaypointUI.OpenGUI error", ex);
            }
        }

        static FlightComputer ResolveComputer(Rocket activeRocket, bool createIfMissing)
        {
            if (activeRocket == null) return null;
            FlightComputer fc = FlightComputerManager.GetComputerForRocket(activeRocket);
            if (fc == null && createIfMissing)
                fc = FlightComputerManager.GetOrCreateAdHocComputerForRocket(activeRocket);
            return fc;
        }

        static void ChangeScroll(int delta)
        {
            scrollOffset += delta;
            RefreshContents(forceRescan: false);
        }

        static void OnModeToggleClicked()
        {
            selectedMode = selectedMode == AutoLandMode.Normal
                ? AutoLandMode.StarshipBellyflop
                : AutoLandMode.Normal;

            Rocket active = FlightComputer.GetActivePlayerRocket();
            FlightComputer fc = ResolveComputer(active, createIfMissing: false);
            if (fc != null)
                fc.PreferredUiAutoLandMode = selectedMode;

            RefreshContents(forceRescan: true);
        }

        static void OnRowClicked(int slot)
        {
            int idx = scrollOffset + slot;
            if (idx < 0 || idx >= cachedEntries.Count)
                return;

            Rocket active = FlightComputer.GetActivePlayerRocket();
            if (active == null) return;
            FlightComputer fc = ResolveComputer(active, createIfMissing: true);
            if (fc == null) return;

            fc.PreferredUiAutoLandMode = selectedMode;
            LandingWaypoint wp = cachedEntries[idx].Waypoint;
            fc.TrySetLandingWaypoint(wp, selectedMode, out _);
            ClearButtonSelection(rowButtons[slot]);
            RefreshContents(forceRescan: true);
        }

        static void OnEngageClicked()
        {
            Rocket active = FlightComputer.GetActivePlayerRocket();
            if (active == null) return;
            FlightComputer fc = ResolveComputer(active, createIfMissing: true);
            if (fc == null) return;

            LandingWaypoint wp = fc.ActiveLandingWaypoint;
            fc.TryEngageManualWaypointAutoLand(wp, selectedMode, out _);
            RefreshContents(forceRescan: true);
        }

        static void OnClearOverrideClicked()
        {
            Rocket active = FlightComputer.GetActivePlayerRocket();
            FlightComputer fc = ResolveComputer(active, createIfMissing: false);
            fc?.ClearLandingWaypointOverride();
            ClearBlockedAttempt();
            RefreshContents(forceRescan: true);
        }

        static string FormatDist(double meters)
        {
            if (double.IsNaN(meters) || double.IsInfinity(meters)) return "--";
            if (Math.Abs(meters) >= 1000.0)
                return (meters / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km";
            return meters.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m";
        }

        static void RefreshContents(bool forceRescan)
        {
            if (!IsOpen) return;
            try
            {
                Rocket active = FlightComputer.GetActivePlayerRocket();
                FlightComputer fc = ResolveComputer(active, createIfMissing: false);

                if (!modeSyncedFromComputer && fc != null)
                {
                    modeSyncedFromComputer = true;
                    selectedMode = fc.PreferredUiAutoLandMode;
                }

                if (modeToggleButton != null)
                {
                    modeToggleButton.Text = selectedMode == AutoLandMode.StarshipBellyflop
                        ? "Mode: Starship"
                        : "Mode: Booster";
                }

                if (active == null)
                {
                    cachedEntries.Clear();
                    UpdateBanner(ColorTextMuted, Localization.T("Tidak ada roket aktif", "No active vessel"));
                    RenderRows(null);
                    return;
                }

                bool needScan = forceRescan || (Time.unscaledTime - lastScanTime >= 0.85f) || cachedEntries.Count == 0;
                double savedAngle = fc != null ? fc.GetSavedLaunchpadAngleRad() : Math.PI * 0.5;
                string savedPlanet = fc != null ? fc.GetSavedLaunchPlanetName() : "";
                bool savedCaptured = fc != null && fc.IsLaunchpadCaptured();

                FlightComputer evaluator = fc;
                if (evaluator == null)
                {
                    evaluator = FlightComputerManager.GetOrCreateAdHocComputerForRocket(active);
                }

                FlightComputer.FeasibilitySnapshot snap = default(FlightComputer.FeasibilitySnapshot);
                bool snapOk = evaluator != null && evaluator.BuildFeasibilitySnapshot(active, selectedMode, out snap);

                if (needScan)
                {
                    lastScanTime = Time.unscaledTime;
                    List<LandingWaypoint> discovered = AutoLandWaypointScanner.DiscoverWaypointsOnPlanet(
                        active, savedAngle, savedPlanet, savedCaptured);
                    cachedEntries.Clear();
                    for (int i = 0; i < discovered.Count; i++)
                    {
                        LandingWaypoint wp = discovered[i];
                        WaypointFeasibilityReport rep = snapOk
                            ? evaluator.EvaluateWaypointFeasibilityWithSnapshot(active, wp, selectedMode, in snap)
                            : default(WaypointFeasibilityReport);
                        cachedEntries.Add(new WaypointEntry { Waypoint = wp, Report = rep });
                    }
                }
                else
                {
                    for (int i = 0; i < cachedEntries.Count; i++)
                    {
                        WaypointEntry e = cachedEntries[i];
                        if (snapOk)
                            e.Report = evaluator.EvaluateWaypointFeasibilityWithSnapshot(active, e.Waypoint, selectedMode, in snap);
                        cachedEntries[i] = e;
                    }
                }

                LandingWaypoint lockedWp = fc != null ? fc.ActiveLandingWaypoint : null;
                if (TryGetTransientBlockBanner(out string blockMsg))
                {
                    UpdateBanner(ColorTextSoft, blockMsg);
                }
                else if (lockedWp != null)
                {
                    WaypointFeasibilityReport lockedRep = snapOk
                        ? evaluator.EvaluateWaypointFeasibilityWithSnapshot(active, lockedWp, selectedMode, in snap)
                        : fc.ActiveWaypointFeasibility;
                    string dvTxt = double.IsInfinity(lockedRep.AvailableDvMs)
                        ? "INF dV"
                        : "dV " + lockedRep.AvailableDvMs.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "/" +
                          lockedRep.RequiredDvMs.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                    string twrTxt = lockedRep.LiveTwr.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    string summary = $"{lockedWp.DisplayName}   {FormatDist(lockedRep.DistanceMeters)}   TWR {twrTxt}   {dvTxt}\n{lockedRep.LocalizedReason}";

                    UpdateBanner(lockedRep.Level == WaypointFeasibilityLevel.Blocked ? ColorTextMuted : ColorTextSoft, summary);
                }
                else
                {
                    UpdateBanner(ColorTextMuted, Localization.T("Pilih lokasi pendaratan", "Select a landing site"));
                }

                RenderRows(lockedWp);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("WaypointUI_Refresh", "AutoLandWaypointUI.RefreshContents error", ex);
            }
        }

        static void UpdateBanner(Color textColor, string text)
        {
            if (alarmBannerLabel != null && (Transform)alarmBannerLabel != null)
            {
                alarmBannerLabel.Color = textColor;
                alarmBannerLabel.Text = text ?? "";
            }
        }

        static void RenderRows(LandingWaypoint lockedWp)
        {
            int total = cachedEntries.Count;
            int maxOffset = Math.Max(0, ((Math.Max(0, total - 1)) / RowsPerPage) * RowsPerPage);
            scrollOffset = Mathf.Clamp(scrollOffset, 0, maxOffset);

            for (int i = 0; i < RowsPerPage; i++)
            {
                Button btn = rowButtons[i];
                if (btn == null || (Transform)btn == null) continue;
                GameObject go = ((Transform)btn).gameObject;

                int idx = scrollOffset + i;
                if (idx >= total)
                {
                    if (go != null && go.activeSelf) go.SetActive(false);
                    continue;
                }
                if (go != null && !go.activeSelf) go.SetActive(true);

                WaypointEntry entry = cachedEntries[idx];
                LandingWaypoint wp = entry.Waypoint;
                WaypointFeasibilityReport rep = entry.Report;

                string distTxt = FormatDist(rep.DistanceMeters);
                string widthTxt = wp.Kind == LandingWaypointKind.SurfaceObjectPad
                    ? "   " + (wp.PadHalfWidthMeters * 2.0).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m"
                    : "";
                bool isLocked = lockedWp != null && string.Equals(lockedWp.Id, wp.Id, StringComparison.Ordinal);
                string prefix = isLocked ? "• " : "";

                if (rep.Level == WaypointFeasibilityLevel.Blocked)
                {
                    string reasonTag = GetShortBlockTag(in rep);
                    btn.Text = $"{prefix}{wp.DisplayName}   {distTxt}{widthTxt}   {reasonTag}";
                    ApplyButtonVisual(btn, ColorTextMuted, ColorTextBlockedHover, HoverBgBlocked, 0.72f);
                }
                else if (rep.Level == WaypointFeasibilityLevel.Warning)
                {
                    btn.Text = $"{prefix}{wp.DisplayName}   {distTxt}{widthTxt}   Caution";
                    ApplyButtonVisual(btn, isLocked ? ColorTextPrimary : ColorTextSoft, ColorTextPrimary,
                        isLocked ? HoverBgSelected : HoverBgNormal, isLocked ? 1.0f : 0.88f);
                }
                else
                {
                    btn.Text = $"{prefix}{wp.DisplayName}   {distTxt}{widthTxt}";
                    ApplyButtonVisual(btn, isLocked ? ColorTextPrimary : ColorTextSoft, ColorTextPrimary,
                        isLocked ? HoverBgSelected : HoverBgNormal, isLocked ? 1.0f : 0.94f);
                }
            }

            if (pageLabel != null && (Transform)pageLabel != null)
            {
                int pageCur = (scrollOffset / RowsPerPage) + 1;
                int pageMax = Math.Max(1, (total + RowsPerPage - 1) / RowsPerPage);
                pageLabel.Text = $"{pageCur} / {pageMax}";
            }

            if (engageButton != null)
            {
                bool canEngage = lockedWp != null;
                ApplyButtonVisual(engageButton,
                    canEngage ? ColorTextPrimary : ColorTextMuted,
                    canEngage ? ColorTextPrimary : ColorTextBlockedHover,
                    canEngage ? HoverBgNormal : HoverBgBlocked,
                    canEngage ? 1.0f : 0.68f);
            }
        }
    }
}
