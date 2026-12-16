using System;
using System.Collections.Generic;
using SFS;
using SFS.World;
using SFS.WorldBase;

namespace SFSFlightProgram
{
    public enum TransferRouteKind
    {
        SameBody,
        ParentToMoon,
        MoonToParent,
        SiblingBodies,
        Unsupported
    }

    public struct BodyTransferRoute
    {
        public TransferRouteKind Kind;
        public Planet OriginBody;
        public Planet TargetBody;
        public Planet CommonParent;
        public Planet OriginAncestor;
        public Planet TargetAncestor;
    }

    public struct TransferWindowInfo
    {
        public bool Valid;
        public TransferRouteKind RouteKind;
        public double CurrentPhaseRad;
        public double IdealPhaseRad;
        public double PhaseErrorRad;
        public double TimeToWindowSec;
        public double TransferTimeSec;
        public double EstEjectionDvMs;
        public double EstCaptureDvMs;
        public double TargetEjectionAngleRad;
    }

    public struct InterplanetaryEjectionInfo
    {
        public bool Valid;
        public double EjectionPosAngleRad;
        public double AsymptoteAngleRad;
        public double RequiredVInfMs;
        public double EstEjectionDvMs;
        public double TargetEjectionSpeedMs;
        public double TimeToEjectionSec;
        public double TransferTimeSec;
        public double OrbitDirSign;
    }

    public struct EncounterSolution
    {
        public bool EntersTargetSoi;
        public double BestBurnDvMs;
        public double ClosestApproachDist;
        public double PredictedTargetPeAlt;
        public double TimeToSoiOrClosestSec;
        public double SignedMissMeters;
        public double SignedPeRadiusMeters;
        public double HyperbolicBTargetSign;
    }

    public struct PorkchopWindowSolution
    {
        public bool Valid;
        public double OptimalDepartureTime;
        public double OptimalTimeOfFlightSec;
        public double TimeToWindowSec;
        public Double2 DepartureVInfVec;
        public Double2 ArrivalVInfVec;
        public double EstEjectionDvMs;
        public double EstCaptureDvMs;
        public double TotalDvMs;
        public double SynodicPeriodSec;
    }

    public struct DirectToSoiPlan
    {
        public bool Valid;
        public double EjectionPosAngleRad;
        public double AsymptoteAngleRad;
        public double BurnDvMs;
        public double TargetEjectionSpeedMs;
        public double TimeToEjectionSec;
        public double TimeToBurnStartSec;
        public double OrbitDirSign;
        public EncounterSolution PredictedEncounter;
        public double BurnStartWorldTime;
        public double BurnStartPosAngleRad;
        public double TargetVInfMs;
    }

    public static class InterplanetaryMath
    {
        struct PorkchopCacheEntry
        {
            public double CachedAtWorldTime;
            public double CachedRPark;
            public double CachedRCap;
            public PorkchopWindowSolution Solution;
        }

        static readonly Dictionary<string, PorkchopCacheEntry> porkchopCache =
            new Dictionary<string, PorkchopCacheEntry>(StringComparer.Ordinal);

        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        public static double WrapAngle(double rad)
        {
            if (!IsFinite(rad)) return 0.0;
            double wrapped = rad % (2.0 * Math.PI);
            if (wrapped > Math.PI) wrapped -= 2.0 * Math.PI;
            else if (wrapped < -Math.PI) wrapped += 2.0 * Math.PI;
            return wrapped;
        }

        public static double PositiveMod(double x, double m)
        {
            if (!IsFinite(x) || !IsFinite(m) || m <= 0.0) return 0.0;
            double r = x % m;
            return r < 0.0 ? r + m : r;
        }

        public static double WrapPositive(double rad)
        {
            return PositiveMod(rad, 2.0 * Math.PI);
        }

        public static string FormatDistanceMeters(double meters)
        {
            if (!IsFinite(meters) || Math.Abs(meters) > 1e30)
                return "N/A";
            double abs = Math.Abs(meters);
            string sign = meters < 0.0 ? "-" : "";
            if (abs >= 1e9) return $"{sign}{abs / 1e9:0.##}Gm";
            if (abs >= 1e6) return $"{sign}{abs / 1e6:0.##}Mm";
            if (abs >= 1e3) return $"{sign}{abs / 1e3:0.#}km";
            return $"{sign}{abs:0}m";
        }

        public static double ComputeTimeToAngleSec(double currentAngleRad, double targetAngleRad, double omegaSigned)
        {
            const double TwoPi = 2.0 * Math.PI;
            if (!IsFinite(omegaSigned) || Math.Abs(omegaSigned) < 1e-12)
                return 0.0;
            double angErr = WrapAngle(targetAngleRad - currentAngleRad);
            if (Math.Abs(angErr) <= 0.020)
                return 0.0;
            double forwardAng = omegaSigned > 0.0
                ? PositiveMod(targetAngleRad - currentAngleRad, TwoPi)
                : PositiveMod(currentAngleRad - targetAngleRad, TwoPi);
            return forwardAng / Math.Abs(omegaSigned);
        }

        public static void InvalidatePorkchopCache()
        {
            porkchopCache.Clear();
        }

        public static string GetBodyDisplayName(Planet body)
        {
            if (body == null) return "";
            try
            {
                if (body.DisplayName != null)
                {
                    string disp = ((string)body.DisplayName ?? "").Trim();
                    if (!string.IsNullOrEmpty(disp))
                        return disp;
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(body.codeName))
                return body.codeName.Trim();
            if (!string.IsNullOrEmpty(body.name))
                return body.name.Trim();
            return "Body";
        }

        static double SafeOrbitRadiusSortKey(Planet body)
        {
            if (body == null) return 0.0;
            try
            {
                if (body.orbit != null && IsFinite(body.orbit.sma) && body.orbit.sma > 0.0)
                    return body.orbit.sma;
                double orad = body.OrbitRadius;
                if (IsFinite(orad) && orad > 0.0)
                    return orad;
            }
            catch { }
            return 0.0;
        }

        static void CollectBodyHierarchyRecursive(Planet node, HashSet<Planet> visited, List<Planet> output, bool skipRootIfOrbitlessStar)
        {
            if (node == null || !visited.Add(node))
                return;

            bool isOrbitlessRoot = node.parentBody == null && node.satellites != null && node.satellites.Length > 0;
            if (!skipRootIfOrbitlessStar || !isOrbitlessRoot)
                output.Add(node);

            if (node.satellites == null || node.satellites.Length == 0)
                return;

            List<Planet> children = new List<Planet>(node.satellites.Length);
            for (int i = 0; i < node.satellites.Length; i++)
            {
                Planet child = node.satellites[i];
                if (child != null && !visited.Contains(child))
                    children.Add(child);
            }
            children.Sort((a, b) => SafeOrbitRadiusSortKey(a).CompareTo(SafeOrbitRadiusSortKey(b)));

            for (int i = 0; i < children.Count; i++)
                CollectBodyHierarchyRecursive(children[i], visited, output, skipRootIfOrbitlessStar: false);
        }

        public static List<Planet> GetAllSolarSystemBodies()
        {
            List<Planet> results = new List<Planet>();
            try
            {
                if (Base.planetLoader == null || Base.planetLoader.planets == null)
                    return results;

                var allBodies = Base.planetLoader.planets.Values;
                List<Planet> roots = new List<Planet>();
                List<Planet> fallbackAll = new List<Planet>();
                foreach (Planet p in allBodies)
                {
                    if (p == null) continue;
                    fallbackAll.Add(p);
                    if (p.parentBody == null)
                        roots.Add(p);
                }

                HashSet<Planet> visited = new HashSet<Planet>();
                roots.Sort((a, b) => string.Compare(GetBodyDisplayName(a), GetBodyDisplayName(b), StringComparison.OrdinalIgnoreCase));
                for (int i = 0; i < roots.Count; i++)
                    CollectBodyHierarchyRecursive(roots[i], visited, results, skipRootIfOrbitlessStar: true);

                for (int i = 0; i < fallbackAll.Count; i++)
                {
                    Planet p = fallbackAll[i];
                    if (p != null && visited.Add(p) && p.parentBody != null)
                        results.Add(p);
                }

                if (results.Count == 0 && roots.Count > 0)
                    results.AddRange(roots);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("InterplanetaryBodies", "GetAllSolarSystemBodies error", ex);
            }
            return results;
        }

        public static Planet ResolvePlanetByName(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return null;

            string q = query.Trim();
            try
            {
                if (Base.planetLoader != null && Base.planetLoader.planets != null)
                {
                    foreach (var kvp in Base.planetLoader.planets)
                    {
                        Planet p = kvp.Value;
                        if (p == null) continue;
                        if ((!string.IsNullOrEmpty(kvp.Key) && string.Equals(kvp.Key.Trim(), q, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(p.codeName) && string.Equals(p.codeName.Trim(), q, StringComparison.OrdinalIgnoreCase)) ||
                            string.Equals(GetBodyDisplayName(p), q, StringComparison.OrdinalIgnoreCase))
                        {
                            return p;
                        }
                    }

                    foreach (var kvp in Base.planetLoader.planets)
                    {
                        Planet p = kvp.Value;
                        if (p == null) continue;
                        string disp = GetBodyDisplayName(p);
                        if ((!string.IsNullOrEmpty(kvp.Key) && kvp.Key.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                            (!string.IsNullOrEmpty(p.codeName) && p.codeName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                            (!string.IsNullOrEmpty(disp) && disp.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            return p;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        public static BodyTransferRoute ClassifyRoute(Planet origin, Planet target)
        {
            BodyTransferRoute route = new BodyTransferRoute
            {
                Kind = TransferRouteKind.Unsupported,
                OriginBody = origin,
                TargetBody = target,
                CommonParent = null,
                OriginAncestor = null,
                TargetAncestor = null
            };

            if (origin == null || target == null)
                return route;

            if (origin == target)
            {
                route.Kind = TransferRouteKind.SameBody;
                route.CommonParent = origin;
                route.OriginAncestor = origin;
                route.TargetAncestor = target;
                return route;
            }

            if (target.parentBody == origin)
            {
                route.Kind = TransferRouteKind.ParentToMoon;
                route.CommonParent = origin;
                route.OriginAncestor = origin;
                route.TargetAncestor = target;
                return route;
            }

            if (origin.parentBody == target)
            {
                route.Kind = TransferRouteKind.MoonToParent;
                route.CommonParent = target;
                route.OriginAncestor = origin;
                route.TargetAncestor = target;
                return route;
            }

            List<Planet> originChain = new List<Planet>();
            Planet cur = origin;
            for (int guard = 0; guard < 16 && cur != null; guard++)
            {
                originChain.Add(cur);
                cur = cur.parentBody;
            }

            List<Planet> targetChain = new List<Planet>();
            cur = target;
            for (int guard = 0; guard < 16 && cur != null; guard++)
            {
                targetChain.Add(cur);
                cur = cur.parentBody;
            }

            for (int i = 0; i < originChain.Count; i++)
            {
                Planet cand = originChain[i];
                int tIdx = targetChain.IndexOf(cand);
                if (tIdx >= 0 && i > 0 && tIdx > 0)
                {
                    route.Kind = TransferRouteKind.SiblingBodies;
                    route.CommonParent = cand;
                    route.OriginAncestor = originChain[i - 1];
                    route.TargetAncestor = targetChain[tIdx - 1];
                    return route;
                }
            }

            return route;
        }

        public static double GetPlanetMu(Planet body)
        {
            if (body == null) return 9.8 * 315000.0 * 315000.0;
            try
            {
                if (IsFinite(body.mass) && body.mass > 1.0)
                    return body.mass;

                double radius = Math.Max(1.0, body.Radius);
                double gR = body.GetGravity(radius);
                if (IsFinite(gR) && gR > 1e-6)
                {
                    double mu = gR * radius * radius;
                    if (IsFinite(mu) && mu > 1.0)
                        return mu;
                }
            }
            catch { }
            return 1e10;
        }

        public static double GetPlanetAtmosphereHeight(Planet body, out bool hasAtmosphere)
        {
            hasAtmosphere = false;
            double atmoH = 0.0;
            if (body == null) return 0.0;

            try
            {
                if (body.HasAtmospherePhysics)
                {
                    hasAtmosphere = true;
                    double propH = body.AtmosphereHeightPhysics;
                    if (IsFinite(propH) && propH > 0.0)
                        atmoH = Math.Max(atmoH, propH);
                }
            }
            catch { }

            try
            {
                if (body.data != null && body.data.hasAtmospherePhysics && body.data.atmospherePhysics != null)
                {
                    hasAtmosphere = true;
                    double dataH = body.data.atmospherePhysics.height;
                    if (IsFinite(dataH) && dataH > 0.0)
                        atmoH = Math.Max(atmoH, dataH);
                }
            }
            catch { }

            try
            {
                SfsReflectionHelper.GetPlanetAtmosphereInfo(body, out bool refHasAtmo, out double refAtmoH);
                if (refHasAtmo && IsFinite(refAtmoH) && refAtmoH > 0.0)
                {
                    hasAtmosphere = true;
                    atmoH = Math.Max(atmoH, refAtmoH);
                }
            }
            catch { }

            if (hasAtmosphere && atmoH <= 100.0)
            {
                try
                {
                    double radius = Math.Max(1.0, body.Radius);
                    double descAlt = body.TimewarpRadius_Descend - radius;
                    if (IsFinite(descAlt) && descAlt > 0.0)
                        atmoH = Math.Max(atmoH, descAlt);
                    if (body.data != null && body.data.basics != null && IsFinite(body.data.basics.timewarpHeight))
                        atmoH = Math.Max(atmoH, Math.Max(0.0, body.data.basics.timewarpHeight));
                }
                catch { }
            }

            if (!IsFinite(atmoH) || atmoH <= 0.0)
            {
                hasAtmosphere = false;
                return 0.0;
            }
            return atmoH;
        }

        public static double GetMaxTerrainHeight(Planet body)
        {
            if (body == null) return 0.0;
            try
            {
                return IsFinite(body.maxTerrainHeight) ? Math.Max(0.0, body.maxTerrainHeight) : 0.0;
            }
            catch
            {
                return 0.0;
            }
        }

        public static double GetIdealLowCaptureAlt(Planet body)
        {
            if (body == null) return 30000.0;

            double radius = Math.Max(1.0, body.Radius);
            double soi = (IsFinite(body.SOI) && body.SOI > radius * 1.1) ? body.SOI : radius * 12.0;
            double floorAlt = GetPlanetCaptureSafetyFloorAlt(body);
            double quarterRadiusAlt = radius * 0.25;
            double desired = Math.Max(quarterRadiusAlt, floorAlt + 1500.0);
            double maxCap = Math.Max(floorAlt + 2000.0, (soi - radius) * 0.25);
            return Math.Max(floorAlt, Math.Min(desired, maxCap));
        }

        public static double GetPlanetCaptureSafetyFloorAlt(Planet body)
        {
            if (body == null) return 22500.0;
            double atmoH = GetPlanetAtmosphereHeight(body, out bool hasAtmo);
            double maxTerr = GetMaxTerrainHeight(body);
            if (hasAtmo && atmoH > 100.0)
                return Math.Max(atmoH + 4000.0, maxTerr + 2500.0);
            return Math.Max(3000.0, maxTerr + 2500.0);
        }

        public static double GetMaxAcceptableTargetPeAlt(Planet targetBody, double desiredTargetPeAlt)
        {
            double idealLow = GetIdealLowCaptureAlt(targetBody);
            double floorAlt = GetPlanetCaptureSafetyFloorAlt(targetBody);
            double radius = targetBody != null ? Math.Max(1.0, targetBody.Radius) : 100000.0;
            double desired = desiredTargetPeAlt > 100.0 ? Math.Max(desiredTargetPeAlt, floorAlt + 1000.0) : idealLow;
            double maxPe = Math.Max(desired * 1.45, desired + Math.Max(5000.0, radius * 0.10));

            if (targetBody != null && IsFinite(targetBody.SOI) && targetBody.SOI > radius * 1.5)
            {
                double soiCap = Math.Max(floorAlt + 2000.0, (targetBody.SOI - radius) * 0.28);
                maxPe = Math.Min(maxPe, soiCap);
            }
            return Math.Max(floorAlt + 2000.0, maxPe);
        }

        public static double GetSafeParkingOrbitAlt(Planet body)
        {
            if (body == null) return 30000.0;
            double atmoH = GetPlanetAtmosphereHeight(body, out bool hasAtmo);
            double radius = Math.Max(1.0, body.Radius);
            double maxTerr = IsFinite(body.maxTerrainHeight) ? Math.Max(0.0, body.maxTerrainHeight) : 0.0;
            double margin = hasAtmo
                ? Math.Max(10000.0, atmoH * 0.35)
                : Math.Max(8000.0, radius * 0.08);
            double safeAlt = Math.Max(atmoH, maxTerr) + margin;

            if (IsFinite(body.SOI) && body.SOI > radius * 1.15)
            {
                double maxSoiAlt = Math.Max(2000.0, body.SOI * 0.45 - radius);
                safeAlt = Math.Min(safeAlt, maxSoiAlt);
            }
            return Math.Max(2000.0, safeAlt);
        }

        public static double GetSafeOrbitalTimewarpAlt(Planet body)
        {
            if (body == null) return 35000.0;
            double atmoH = GetPlanetAtmosphereHeight(body, out bool hasAtmo);
            double maxTerr = IsFinite(body.maxTerrainHeight) ? Math.Max(0.0, body.maxTerrainHeight) : 0.0;
            double radius = Math.Max(1.0, body.Radius);
            double twBasics = 0.0;
            double twAsc = 0.0;
            double twDesc = 0.0;
            try
            {
                if (body.data != null && body.data.basics != null && IsFinite(body.data.basics.timewarpHeight))
                    twBasics = Math.Max(0.0, body.data.basics.timewarpHeight);
                double ascAlt = body.TimewarpRadius_Ascend - radius;
                if (IsFinite(ascAlt) && ascAlt > 0.0)
                    twAsc = ascAlt;
                double descAlt = body.TimewarpRadius_Descend - radius;
                if (IsFinite(descAlt) && descAlt > 0.0)
                    twDesc = descAlt;
            }
            catch { }

            return Math.Max(
                hasAtmo ? (atmoH + 1000.0) : 0.0,
                Math.Max(maxTerr + 1500.0, Math.Max(twBasics + 500.0, Math.Max(twAsc + 500.0, twDesc + 500.0))));
        }

        public static bool TryGetBodyStateAtTime(Planet body, double worldTime, out Double2 posRelParent, out Double2 velRelParent)
        {
            posRelParent = Double2.zero;
            velRelParent = Double2.zero;
            if (body == null || body.parentBody == null)
                return false;

            try
            {
                if (body.orbit != null)
                {
                    Location locOrb = body.orbit.GetLocation(worldTime);
                    if (IsFinite(locOrb.position.x) && IsFinite(locOrb.position.y) &&
                        IsFinite(locOrb.velocity.x) && IsFinite(locOrb.velocity.y) &&
                        locOrb.position.magnitude > 1.0 && locOrb.velocity.magnitude > 0.1)
                    {
                        posRelParent = locOrb.position;
                        velRelParent = locOrb.velocity;
                        return true;
                    }
                }
            }
            catch { }

            try
            {
                Location locBody = body.GetLocation(worldTime);
                if (IsFinite(locBody.position.x) && IsFinite(locBody.position.y) &&
                    IsFinite(locBody.velocity.x) && IsFinite(locBody.velocity.y) &&
                    locBody.position.magnitude > 1.0 && locBody.velocity.magnitude > 0.1)
                {
                    posRelParent = locBody.position;
                    velRelParent = locBody.velocity;
                    return true;
                }
            }
            catch { }

            return false;
        }

        public static double GetBodyOrbitalPeriodSec(Planet body, double worldTimeNow)
        {
            if (body == null || body.parentBody == null)
                return 0.0;

            double muParent = GetPlanetMu(body.parentBody);
            if (TryGetBodyStateAtTime(body, worldTimeNow, out Double2 pos, out Double2 vel) && muParent > 1.0)
            {
                double r = pos.magnitude;
                double v2 = vel.sqrMagnitude;
                if (r > 1.0 && IsFinite(v2))
                {
                    double invA = 2.0 / r - v2 / muParent;
                    if (invA > 1e-18)
                    {
                        double a = 1.0 / invA;
                        double period = 2.0 * Math.PI * Math.Sqrt((a * a * a) / muParent);
                        if (IsFinite(period) && period > 10.0)
                            return period;
                    }
                }
            }

            try
            {
                if (body.orbit != null && IsFinite(body.orbit.period) && body.orbit.period > 10.0)
                    return body.orbit.period;
            }
            catch { }

            double rOrb = SafeOrbitRadiusSortKey(body);
            if (rOrb > 1.0 && muParent > 1.0)
            {
                double fallback = 2.0 * Math.PI * Math.Sqrt((rOrb * rOrb * rOrb) / muParent);
                if (IsFinite(fallback) && fallback > 10.0)
                    return fallback;
            }
            return 0.0;
        }

        public static double GetSynodicPeriodSec(Planet origin, Planet target, double worldTimeNow)
        {
            double t1 = GetBodyOrbitalPeriodSec(origin, worldTimeNow);
            double t2 = GetBodyOrbitalPeriodSec(target, worldTimeNow);
            if (!IsFinite(t1) || t1 <= 10.0 || !IsFinite(t2) || t2 <= 10.0)
                return Math.Max(t1, t2);

            double denom = Math.Abs((1.0 / t1) - (1.0 / t2));
            if (denom < 1e-12)
                return Math.Max(t1, t2);
            return 1.0 / denom;
        }

        public static double ComputeTimeToReachRadius(Double2 pos, Double2 vel, double mu, double targetRadius)
        {
            if (!IsFinite(mu) || mu <= 1.0 || !IsFinite(targetRadius) || targetRadius <= 1.0)
                return double.PositiveInfinity;

            double r = pos.magnitude;
            if (!IsFinite(r) || r < 1.0)
                return double.PositiveInfinity;
            if (r >= targetRadius)
                return 0.0;

            double v2 = vel.sqrMagnitude;
            if (!IsFinite(v2))
                return double.PositiveInfinity;

            double vr = (pos.x * vel.x + pos.y * vel.y) / r;
            double h = pos.x * vel.y - pos.y * vel.x;
            double energy = 0.5 * v2 - mu / r;
            double ex = (vel.y * h) / mu - (pos.x / r);
            double ey = (-vel.x * h) / mu - (pos.y / r);
            double e = Math.Sqrt(ex * ex + ey * ey);

            if (energy > 1e-9 && e > 1.00001)
            {
                double aAbs = mu / (2.0 * energy);
                double n = Math.Sqrt(mu / (aAbs * aAbs * aAbs));
                if (!IsFinite(n) || n <= 1e-15)
                    return double.PositiveInfinity;

                double coshH0 = Math.Max(1.0, (1.0 + r / aAbs) / e);
                double H0 = Math.Log(coshH0 + Math.Sqrt(Math.Max(0.0, coshH0 * coshH0 - 1.0)));
                if (vr < 0.0) H0 = -H0;

                double coshH1 = Math.Max(1.0, (1.0 + targetRadius / aAbs) / e);
                double H1 = Math.Log(coshH1 + Math.Sqrt(Math.Max(0.0, coshH1 * coshH1 - 1.0)));

                double dt = ((e * Math.Sinh(H1) - H1) - (e * Math.Sinh(H0) - H0)) / n;
                return (IsFinite(dt) && dt >= 0.0) ? dt : double.PositiveInfinity;
            }

            if (energy < -1e-9 && e < 0.99999)
            {
                double a = -mu / (2.0 * energy);
                double rAp = a * (1.0 + e);
                if (rAp < targetRadius * 0.9999)
                    return double.PositiveInfinity;

                double n = Math.Sqrt(mu / (a * a * a));
                if (!IsFinite(n) || n <= 1e-15 || e < 1e-9)
                    return double.PositiveInfinity;

                double cosE0 = Math.Max(-1.0, Math.Min(1.0, (1.0 - r / a) / e));
                double E0 = Math.Acos(cosE0);
                if (vr < 0.0) E0 = -E0;

                double cosE1 = Math.Max(-1.0, Math.Min(1.0, (1.0 - targetRadius / a) / e));
                double E1 = Math.Acos(cosE1);

                double dt = ((E1 - e * Math.Sin(E1)) - (E0 - e * Math.Sin(E0))) / n;
                return (IsFinite(dt) && dt >= 0.0) ? dt : double.PositiveInfinity;
            }

            double p = (h * h) / mu;
            if (p > 1.0 && targetRadius >= 0.5 * p)
            {
                double cosNu0 = Math.Max(-1.0, Math.Min(1.0, (p / r - 1.0) / Math.Max(1e-6, e)));
                double nu0 = Math.Acos(cosNu0);
                if (vr < 0.0) nu0 = -nu0;
                double d0 = Math.Tan(0.5 * nu0);

                double cosNu1 = Math.Max(-1.0, Math.Min(1.0, (p / targetRadius - 1.0) / Math.Max(1e-6, e)));
                double nu1 = Math.Acos(cosNu1);
                double d1 = Math.Tan(0.5 * nu1);

                double dtBarker = 0.5 * Math.Sqrt((p * p * p) / mu) *
                    ((d1 + d1 * d1 * d1 / 3.0) - (d0 + d0 * d0 * d0 / 3.0));
                if (IsFinite(dtBarker) && dtBarker >= 0.0)
                    return dtBarker;
            }

            return (targetRadius - r) / Math.Max(50.0, vel.magnitude);
        }

        public static double ComputeAnalyticalPeAlt(Double2 pos, Double2 vel, double mu, double planetRadius)
        {
            double r = pos.magnitude;
            if (!IsFinite(r) || r < 1.0 || !IsFinite(mu) || mu <= 1.0)
                return -Math.Max(1.0, planetRadius);

            double h = pos.x * vel.y - pos.y * vel.x;
            double ex = (vel.y * h) / mu - (pos.x / r);
            double ey = (-vel.x * h) / mu - (pos.y / r);
            double e = Math.Sqrt(ex * ex + ey * ey);
            double p = (h * h) / mu;
            double peR = p / Math.Max(1.0, 1.0 + e);
            return peR - Math.Max(1.0, planetRadius);
        }

        public static bool TryComputePeTrimBurnDirection(
            Double2 pos,
            Double2 vel,
            double mu,
            double planetRadius,
            double desiredPeAlt,
            out Double2 burnDirUnit,
            out double currentPeAlt,
            out double estDvMs)
        {
            burnDirUnit = Double2.zero;
            currentPeAlt = ComputeAnalyticalPeAlt(pos, vel, mu, planetRadius);
            estDvMs = 0.0;

            double r = pos.magnitude;
            double minR = Math.Max(1.0, planetRadius);
            if (!IsFinite(r) || r <= minR * 1.05 || !IsFinite(mu) || mu <= 1.0 ||
                !IsFinite(currentPeAlt) || !IsFinite(desiredPeAlt))
            {
                return false;
            }

            Double2 rHat = pos / r;
            Double2 tHat = new Double2(-rHat.y, rHat.x);
            double vTan = Double2.Dot(vel, tHat);
            double v2 = vel.sqrMagnitude;
            double rPeTgt = Math.Max(minR + 1000.0, minR + desiredPeAlt);
            double vPe2 = v2 + 2.0 * mu * ((1.0 / rPeTgt) - (1.0 / r));
            if (!IsFinite(vPe2) || vPe2 <= 1.0)
                return false;

            double hReqMag = rPeTgt * Math.Sqrt(vPe2);
            double hSign = Math.Abs(vTan) >= 1e-6 ? (vTan >= 0.0 ? 1.0 : -1.0) : 1.0;
            double vTanReq = hSign * (hReqMag / r);
            double dvTan = vTanReq - vTan;

            estDvMs = Math.Abs(dvTan);
            burnDirUnit = dvTan >= 0.0 ? tHat : (-tHat);
            return IsFinite(burnDirUnit.x) && IsFinite(burnDirUnit.y) && IsFinite(estDvMs);
        }

        public static void ComputeTimeToPeriapsis(
            Double2 pos,
            Double2 vel,
            double mu,
            out double timeToPe,
            out double peRadius,
            out double vAtPe,
            out double energy)
        {
            timeToPe = 0.0;
            peRadius = pos.magnitude;
            vAtPe = vel.magnitude;
            energy = 0.0;

            double r = pos.magnitude;
            if (!IsFinite(r) || r < 1.0 || !IsFinite(mu) || mu <= 1.0)
                return;

            double v2 = vel.sqrMagnitude;
            double h = pos.x * vel.y - pos.y * vel.x;
            double vr = (pos.x * vel.x + pos.y * vel.y) / r;
            energy = 0.5 * v2 - mu / r;

            double ex = (vel.y * h) / mu - (pos.x / r);
            double ey = (-vel.x * h) / mu - (pos.y / r);
            double e = Math.Sqrt(ex * ex + ey * ey);

            if (e < 1e-5)
            {
                peRadius = r;
                vAtPe = Math.Sqrt(Math.Max(0.0, 2.0 * (energy + mu / Math.Max(1.0, peRadius))));
                timeToPe = 0.0;
                return;
            }

            if (Math.Abs(energy) > 1e-9)
            {
                double a = -mu / (2.0 * energy);
                peRadius = Math.Max(1.0, a * (1.0 - e));
            }
            else
            {
                peRadius = Math.Max(1.0, (h * h) / (mu * (1.0 + e)));
            }
            vAtPe = Math.Sqrt(Math.Max(0.0, 2.0 * (energy + mu / peRadius)));

            double cosNu = Math.Max(-1.0, Math.Min(1.0, (ex * pos.x + ey * pos.y) / (e * r)));
            double nu = Math.Acos(cosNu);
            if (vr < 0.0) nu = -nu;

            if (energy < -1e-9 && e < 0.99999)
            {
                double a = -mu / (2.0 * energy);
                double n = Math.Sqrt(mu / (a * a * a));
                if (n <= 1e-12) return;

                double halfNu = 0.5 * nu;
                double E = 2.0 * Math.Atan2(
                    Math.Sqrt(Math.Max(0.0, 1.0 - e)) * Math.Sin(halfNu),
                    Math.Sqrt(1.0 + e) * Math.Cos(halfNu));
                double M = E - e * Math.Sin(E);
                double period = 2.0 * Math.PI / n;
                if (M >= 0.0)
                    timeToPe = Math.Max(0.0, period - (M / n));
                else
                    timeToPe = Math.Max(0.0, -M / n);
            }
            else if (energy >= 1e-9 && e > 1.00001)
            {
                double aAbs = mu / (2.0 * energy);
                double n = Math.Sqrt(mu / (aAbs * aAbs * aAbs));
                if (n <= 1e-12) return;

                if (vr >= 0.0)
                {
                    timeToPe = 0.0;
                    return;
                }

                double tanHalfNu = Math.Tan(0.5 * nu);
                double coef = Math.Sqrt(Math.Max(0.0, (e - 1.0) / (e + 1.0)));
                double u = Math.Max(-0.999999, Math.Min(0.999999, coef * tanHalfNu));
                double H = Math.Log((1.0 + u) / (1.0 - u));
                double Mh = e * Math.Sinh(H) - H;
                timeToPe = Math.Max(0.0, -Mh / n);
            }
        }

        public static string FormatDuration(double sec)
        {
            if (!IsFinite(sec) || sec < 0.0) return "--";
            if (sec >= 86400.0)
            {
                int d = (int)(sec / 86400.0);
                int h = (int)((sec - d * 86400.0) / 3600.0);
                return $"{d}d {h}h";
            }
            if (sec >= 3600.0)
            {
                int h = (int)(sec / 3600.0);
                int m = (int)((sec - h * 3600.0) / 60.0);
                return $"{h}h {m}m";
            }
            if (sec >= 60.0)
            {
                int m = (int)(sec / 60.0);
                int s = (int)(sec - m * 60.0);
                return $"{m}m {s}s";
            }
            return $"{sec:0.#}s";
        }

        static double StumpffC(double z)
        {
            if (Math.Abs(z) < 1e-4)
                return 0.5 - z / 24.0 + (z * z) / 720.0;
            if (z > 0.0)
            {
                double u = Math.Sqrt(z);
                return (1.0 - Math.Cos(u)) / z;
            }
            else
            {
                double u = Math.Sqrt(-z);
                return (Math.Cosh(u) - 1.0) / (-z);
            }
        }

        static double StumpffS(double z)
        {
            if (Math.Abs(z) < 1e-4)
                return 1.0 / 6.0 - z / 120.0 + (z * z) / 5040.0;
            if (z > 0.0)
            {
                double u = Math.Sqrt(z);
                return (u - Math.Sin(u)) / (u * z);
            }
            else
            {
                double u = Math.Sqrt(-z);
                return (Math.Sinh(u) - u) / (u * (-z));
            }
        }

        public static bool PropagateKepler2D(
            Double2 r0,
            Double2 v0,
            double mu,
            double dt,
            out Double2 rOut,
            out Double2 vOut)
        {
            rOut = r0;
            vOut = v0;

            if (!IsFinite(mu) || mu <= 1.0 || !IsFinite(dt))
                return false;
            if (!IsFinite(r0.x) || !IsFinite(r0.y) || !IsFinite(v0.x) || !IsFinite(v0.y))
                return false;

            double r0Mag = r0.magnitude;
            if (!IsFinite(r0Mag) || r0Mag <= 1e-3)
                return false;

            if (Math.Abs(dt) < 1e-9)
                return true;

            double sqrtMu = Math.Sqrt(mu);
            double rv0 = r0.x * v0.x + r0.y * v0.y;
            double vrOverSqrtMu = rv0 / sqrtMu;
            double alpha = (2.0 / r0Mag) - (v0.sqrMagnitude / mu);

            if (alpha > 1e-12)
            {
                double a = 1.0 / alpha;
                double period = 2.0 * Math.PI * Math.Sqrt((a * a * a) / mu);
                if (IsFinite(period) && period > 1.0 && Math.Abs(dt) > period)
                {
                    dt -= Math.Round(dt / period) * period;
                    if (Math.Abs(dt) < 1e-9)
                        return true;
                }
            }

            double chi;
            double maxAbsChi = double.MaxValue;
            if (alpha > 1e-12)
            {
                chi = sqrtMu * dt * alpha;
            }
            else if (alpha < -1e-12)
            {
                double negAlpha = -alpha;
                double sqrtNegA = Math.Sqrt(1.0 / negAlpha);
                maxAbsChi = 28.0 * sqrtNegA;
                double signDt = dt >= 0.0 ? 1.0 : -1.0;
                double denom = rv0 + signDt * Math.Sqrt(mu / negAlpha) * (1.0 - r0Mag * alpha);
                double logArg = Math.Abs(denom) > 1e-12 ? ((-2.0 * mu * alpha * dt) / denom) : 0.0;
                if (IsFinite(logArg) && logArg > 1.0001)
                {
                    chi = signDt * sqrtNegA * Math.Log(logArg);
                }
                else
                {
                    chi = sqrtMu * dt / r0Mag;
                }
                if (Math.Abs(chi) > maxAbsChi)
                    chi = (chi >= 0.0 ? 1.0 : -1.0) * maxAbsChi;
            }
            else
            {
                chi = sqrtMu * dt / r0Mag;
            }

            if (!IsFinite(chi))
                chi = 0.0;

            bool hasLo = false;
            bool hasHi = false;
            double chiLo = 0.0;
            double chiHi = 0.0;
            double tol = 1e-9 * Math.Max(1.0, Math.Abs(dt));
            double c = 0.5;
            double s = 1.0 / 6.0;
            double z = 0.0;
            double rMagChi = r0Mag;

            for (int iter = 0; iter < 36; iter++)
            {
                double chi2 = chi * chi;
                z = alpha * chi2;
                c = StumpffC(z);
                s = StumpffS(z);

                double chi3 = chi2 * chi;
                rMagChi = chi2 * c + vrOverSqrtMu * chi * (1.0 - z * s) + r0Mag * (1.0 - z * c);
                double fVal = (chi3 * s + vrOverSqrtMu * chi2 * c + r0Mag * chi * (1.0 - z * s)) / sqrtMu - dt;

                if (!IsFinite(fVal) || !IsFinite(rMagChi))
                {
                    if (hasLo && hasHi)
                    {
                        chi = 0.5 * (chiLo + chiHi);
                        continue;
                    }
                    return false;
                }

                if (Math.Abs(fVal) <= tol)
                    break;

                if (fVal < 0.0)
                {
                    if (!hasLo || chi > chiLo)
                    {
                        hasLo = true;
                        chiLo = chi;
                    }
                }
                else
                {
                    if (!hasHi || chi < chiHi)
                    {
                        hasHi = true;
                        chiHi = chi;
                    }
                }

                double df = rMagChi / sqrtMu;
                double nextChi = Math.Abs(df) > 1e-18 ? (chi - fVal / df) : (chi + (fVal < 0.0 ? 1.0 : -1.0));
                if (alpha < -1e-12 && Math.Abs(nextChi) > maxAbsChi)
                    nextChi = (nextChi >= 0.0 ? 1.0 : -1.0) * maxAbsChi;

                if (!IsFinite(nextChi) || (hasLo && hasHi && (nextChi <= chiLo || nextChi >= chiHi)))
                {
                    if (hasLo && hasHi)
                        nextChi = 0.5 * (chiLo + chiHi);
                    else
                        nextChi = chi + (fVal < 0.0 ? Math.Max(1.0, Math.Abs(chi) * 0.25) : -Math.Max(1.0, Math.Abs(chi) * 0.25));
                }

                if (Math.Abs(nextChi - chi) <= 1e-12 * Math.Max(1.0, Math.Abs(chi)))
                {
                    chi = nextChi;
                    break;
                }
                chi = nextChi;
            }

            double finalChi2 = chi * chi;
            double finalZ = alpha * finalChi2;
            double finalC = StumpffC(finalZ);
            double finalS = StumpffS(finalZ);
            double finalChi3 = finalChi2 * chi;

            double fCoeff = 1.0 - (finalChi2 * finalC) / r0Mag;
            double gCoeff = dt - (finalChi3 * finalS) / sqrtMu;
            rOut = r0 * fCoeff + v0 * gCoeff;

            double rOutMag = rOut.magnitude;
            if (!IsFinite(rOutMag) || rOutMag <= 1e-3)
                return false;

            double fDot = (sqrtMu / (rOutMag * r0Mag)) * chi * (finalZ * finalS - 1.0);
            double gDot = 1.0 - (finalChi2 * finalC) / rOutMag;
            vOut = r0 * fDot + v0 * gDot;

            return IsFinite(rOut.x) && IsFinite(rOut.y) && IsFinite(vOut.x) && IsFinite(vOut.y);
        }

        static bool TryLambertTime(double z, double r1, double r2, double aParam, double mu, out double tSec, out double yVal)
        {
            tSec = 0.0;
            yVal = 0.0;
            double c = StumpffC(z);
            double s = StumpffS(z);
            if (!IsFinite(c) || c <= 1e-14 || !IsFinite(s))
                return false;

            double sqrtC = Math.Sqrt(c);
            yVal = r1 + r2 + aParam * (z * s - 1.0) / sqrtC;
            if (!IsFinite(yVal) || yVal <= 1e-9)
                return false;

            double x = Math.Sqrt(yVal / c);
            tSec = (x * x * x * s + aParam * Math.Sqrt(yVal)) / Math.Sqrt(mu);
            return IsFinite(tSec) && tSec >= 0.0;
        }

        public static bool SolveLambert2D(
            Double2 r1Vec,
            Double2 r2Vec,
            double tofSec,
            double mu,
            int orbitDirSign,
            out Double2 v1Transfer,
            out Double2 v2Transfer)
        {
            v1Transfer = Double2.zero;
            v2Transfer = Double2.zero;

            if (!IsFinite(tofSec) || tofSec <= 1.0 || !IsFinite(mu) || mu <= 1.0)
                return false;

            double r1 = r1Vec.magnitude;
            double r2 = r2Vec.magnitude;
            if (!IsFinite(r1) || r1 <= 1.0 || !IsFinite(r2) || r2 <= 1.0)
                return false;

            const double TwoPi = 2.0 * Math.PI;
            double ang1 = Math.Atan2(r1Vec.y, r1Vec.x);
            double ang2 = Math.Atan2(r2Vec.y, r2Vec.x);
            double dNu = orbitDirSign >= 0
                ? PositiveMod(ang2 - ang1, TwoPi)
                : PositiveMod(ang1 - ang2, TwoPi);

            if (dNu < 0.015 || dNu > TwoPi - 0.015 || Math.Abs(dNu - Math.PI) < 0.015)
                return false;

            double cosDNu = Math.Cos(dNu);
            double sinDNu = Math.Sin(dNu);
            double denom = 1.0 - cosDNu;
            if (denom <= 1e-12)
                return false;

            double aParam = sinDNu * Math.Sqrt((r1 * r2) / denom);
            if (!IsFinite(aParam) || Math.Abs(aParam) < 1e-9)
                return false;

            if (!TryLambertTime(0.0, r1, r2, aParam, mu, out double tZero, out _))
            {
                tZero = -1.0;
            }

            double zLow;
            double zHigh;
            if (tZero > 0.0 && tZero > tofSec)
            {
                zHigh = 0.0;
                zLow = -4.0;
                for (int exp = 0; exp < 6; exp++)
                {
                    if (TryLambertTime(zLow, r1, r2, aParam, mu, out double tLo, out _) && tLo > tofSec)
                        zLow *= 2.0;
                    else
                        break;
                    if (zLow < -50.0)
                    {
                        zLow = -50.0;
                        break;
                    }
                }
            }
            else
            {
                zLow = tZero > 0.0 ? 0.0 : -4.0;
                zHigh = 4.0 * Math.PI * Math.PI - 1e-4;
                if (TryLambertTime(zHigh, r1, r2, aParam, mu, out double tHi, out _) && tHi < tofSec)
                    zHigh = 4.0 * Math.PI * Math.PI - 1e-7;
            }

            bool hasValid = false;
            double bestY = 0.0;
            double bestT = 0.0;

            for (int iter = 0; iter < 48; iter++)
            {
                double zMid = 0.5 * (zLow + zHigh);
                if (!TryLambertTime(zMid, r1, r2, aParam, mu, out double tMid, out double yMid))
                {
                    zLow = zMid;
                    continue;
                }

                hasValid = true;
                bestY = yMid;
                bestT = tMid;

                if (Math.Abs(tMid - tofSec) <= Math.Max(1e-3, tofSec * 1e-7))
                    break;

                if (tMid < tofSec)
                    zLow = zMid;
                else
                    zHigh = zMid;
            }

            if (!hasValid || bestY <= 1e-9 || Math.Abs(bestT - tofSec) > Math.Max(2.0, tofSec * 2e-3))
                return false;

            double f = 1.0 - bestY / r1;
            double g = aParam * Math.Sqrt(bestY / mu);
            double gDot = 1.0 - bestY / r2;
            if (!IsFinite(g) || Math.Abs(g) < 1e-9)
                return false;

            v1Transfer = (r2Vec - r1Vec * f) / g;
            v2Transfer = (r2Vec * gDot - r1Vec) / g;

            return IsFinite(v1Transfer.x) && IsFinite(v1Transfer.y) &&
                   IsFinite(v2Transfer.x) && IsFinite(v2Transfer.y);
        }

        static bool EvaluateLambertTransferPoint(
            Planet origin,
            Planet target,
            double muParent,
            double muOrigin,
            double muTarget,
            double rParkOrigin,
            double rCapTarget,
            int orbitDirSign,
            double depTime,
            double tofSec,
            out PorkchopWindowSolution sol)
        {
            sol = default(PorkchopWindowSolution);
            if (!IsFinite(depTime) || !IsFinite(tofSec) || tofSec <= 10.0)
                return false;

            double arrTime = depTime + tofSec;
            if (!TryGetBodyStateAtTime(origin, depTime, out Double2 r1Vec, out Double2 v1Body) ||
                !TryGetBodyStateAtTime(target, arrTime, out Double2 r2Vec, out Double2 v2Body))
            {
                return false;
            }

            if (!SolveLambert2D(r1Vec, r2Vec, tofSec, muParent, orbitDirSign, out Double2 v1Trans, out Double2 v2Trans))
                return false;

            Double2 vInfDepVec = v1Trans - v1Body;
            Double2 vInfArrVec = v2Trans - v2Body;
            double vInfDep = vInfDepVec.magnitude;
            double vInfArr = vInfArrVec.magnitude;
            if (!IsFinite(vInfDep) || !IsFinite(vInfArr))
                return false;

            double vCircPark = Math.Sqrt(muOrigin / Math.Max(1.0, rParkOrigin));
            double vEj = Math.Sqrt(vInfDep * vInfDep + (2.0 * muOrigin) / Math.Max(1.0, rParkOrigin));
            double dvEj = Math.Max(0.0, vEj - vCircPark);

            double vCircCap = Math.Sqrt(muTarget / Math.Max(1.0, rCapTarget));
            double vCap = Math.Sqrt(vInfArr * vInfArr + (2.0 * muTarget) / Math.Max(1.0, rCapTarget));
            double dvCap = Math.Max(0.0, vCap - vCircCap);

            double totalDv = dvEj + dvCap;
            if (!IsFinite(totalDv))
                return false;

            sol.Valid = true;
            sol.OptimalDepartureTime = depTime;
            sol.OptimalTimeOfFlightSec = tofSec;
            sol.TimeToWindowSec = 0.0;
            sol.DepartureVInfVec = vInfDepVec;
            sol.ArrivalVInfVec = vInfArrVec;
            sol.EstEjectionDvMs = dvEj;
            sol.EstCaptureDvMs = dvCap;
            sol.TotalDvMs = totalDv;
            sol.SynodicPeriodSec = 0.0;
            return true;
        }

        public static PorkchopWindowSolution SolveOptimalInterplanetaryWindow(
            Planet origin,
            Planet target,
            Planet commonParent,
            double rParkOrigin,
            double rCapTarget,
            double worldTimeNow)
        {
            PorkchopWindowSolution best = default(PorkchopWindowSolution);
            if (origin == null || target == null || commonParent == null)
                return best;

            string cacheKey = $"{origin.codeName ?? origin.name}|{target.codeName ?? target.name}";
            if (porkchopCache.TryGetValue(cacheKey, out PorkchopCacheEntry cached) &&
                cached.Solution.Valid &&
                worldTimeNow <= cached.Solution.OptimalDepartureTime + 3600.0 &&
                worldTimeNow >= cached.CachedAtWorldTime - 10.0 &&
                Math.Abs(rParkOrigin - cached.CachedRPark) / Math.Max(1.0, cached.CachedRPark) < 0.20 &&
                Math.Abs(rCapTarget - cached.CachedRCap) / Math.Max(1.0, cached.CachedRCap) < 0.20)
            {
                PorkchopWindowSolution reused = cached.Solution;
                reused.TimeToWindowSec = Math.Max(0.0, reused.OptimalDepartureTime - worldTimeNow);
                return reused;
            }

            if (!TryGetBodyStateAtTime(origin, worldTimeNow, out Double2 p1Now, out Double2 v1Now) ||
                !TryGetBodyStateAtTime(target, worldTimeNow, out Double2 p2Now, out Double2 v2Now))
            {
                return best;
            }

            double muParent = GetPlanetMu(commonParent);
            double muOrig = GetPlanetMu(origin);
            double muTarg = GetPlanetMu(target);
            double r1 = p1Now.magnitude;
            double r2 = p2Now.magnitude;
            if (r1 <= 1.0 || r2 <= 1.0 || muParent <= 1.0)
                return best;

            double invA1 = 2.0 / r1 - v1Now.sqrMagnitude / muParent;
            double invA2 = 2.0 / r2 - v2Now.sqrMagnitude / muParent;
            double a1 = invA1 > 1e-18 ? 1.0 / invA1 : r1;
            double a2 = invA2 > 1e-18 ? 1.0 / invA2 : r2;
            double aHoh = 0.5 * (a1 + a2);
            double tHohmann = Math.PI * Math.Sqrt((aHoh * aHoh * aHoh) / muParent);
            if (!IsFinite(tHohmann) || tHohmann < 60.0)
                tHohmann = 60000.0;

            double synodicSec = GetSynodicPeriodSec(origin, target, worldTimeNow);
            if (!IsFinite(synodicSec) || synodicSec < 600.0)
                synodicSec = Math.Max(GetBodyOrbitalPeriodSec(origin, worldTimeNow), GetBodyOrbitalPeriodSec(target, worldTimeNow));
            if (!IsFinite(synodicSec) || synodicSec < 600.0)
                synodicSec = 4.0 * tHohmann;

            double h1 = p1Now.x * v1Now.y - p1Now.y * v1Now.x;
            int orbitDirSign = h1 >= 0.0 ? 1 : -1;

            const int DepSteps = 36;
            const int TofSteps = 11;
            double depSpan = 1.08 * synodicSec;
            double tofMin = 0.55 * tHohmann;
            double tofMax = 1.48 * tHohmann;
            double coarseDepStep = depSpan / Math.Max(1, DepSteps - 1);
            double coarseTofStep = (tofMax - tofMin) / Math.Max(1, TofSteps - 1);

            double bestScore = double.MaxValue;
            double minSafeTof = 0.35 * tHohmann;

            for (int iDep = -1; iDep < DepSteps; iDep++)
            {
                double depTime = (iDep < 0)
                    ? (worldTimeNow + 300.0)
                    : (worldTimeNow + depSpan * (iDep / (double)(DepSteps - 1)));

                for (int iTof = 0; iTof < TofSteps; iTof++)
                {
                    double tof = tofMin + (tofMax - tofMin) * (iTof / (double)(TofSteps - 1));
                    if (!EvaluateLambertTransferPoint(origin, target, muParent, muOrig, muTarg, rParkOrigin, rCapTarget, orbitDirSign, depTime, tof, out PorkchopWindowSolution cand))
                        continue;

                    if (cand.TotalDvMs < bestScore)
                    {
                        bestScore = cand.TotalDvMs;
                        best = cand;
                    }
                }
            }

            double depHalf = coarseDepStep;
            double tofHalf = coarseTofStep;
            for (int pass = 0; pass < 2 && best.Valid; pass++)
            {
                double centerDep = best.OptimalDepartureTime;
                double centerTof = best.OptimalTimeOfFlightSec;

                for (int iDep = 0; iDep < 5; iDep++)
                {
                    double fracDep = (iDep / 2.0) - 1.0;
                    double candDep = Math.Max(worldTimeNow, centerDep + fracDep * depHalf);

                    for (int iTof = 0; iTof < 5; iTof++)
                    {
                        double fracTof = (iTof / 2.0) - 1.0;
                        double candTof = Math.Max(minSafeTof, centerTof + fracTof * tofHalf);

                        if (!EvaluateLambertTransferPoint(origin, target, muParent, muOrig, muTarg, rParkOrigin, rCapTarget, orbitDirSign, candDep, candTof, out PorkchopWindowSolution cand))
                            continue;

                        if (cand.TotalDvMs < bestScore)
                        {
                            bestScore = cand.TotalDvMs;
                            best = cand;
                        }
                    }
                }

                depHalf *= 0.45;
                tofHalf *= 0.45;
            }

            if (best.Valid)
            {
                best.SynodicPeriodSec = synodicSec;
                best.TimeToWindowSec = Math.Max(0.0, best.OptimalDepartureTime - worldTimeNow);
                porkchopCache[cacheKey] = new PorkchopCacheEntry
                {
                    CachedAtWorldTime = worldTimeNow,
                    CachedRPark = rParkOrigin,
                    CachedRCap = rCapTarget,
                    Solution = best
                };
            }

            return best;
        }

        public static TransferWindowInfo ComputeTransferWindow(
            Planet origin,
            Planet target,
            Double2 rocketPos,
            Double2 rocketVel,
            bool onSurface,
            double worldTime,
            double desiredTargetOrbitAlt = 0.0)
        {
            const double TwoPi = 2.0 * Math.PI;
            TransferWindowInfo info = new TransferWindowInfo { Valid = false };
            BodyTransferRoute route = ClassifyRoute(origin, target);
            info.RouteKind = route.Kind;

            if (route.Kind == TransferRouteKind.SameBody || route.Kind == TransferRouteKind.Unsupported)
                return info;

            if (route.Kind == TransferRouteKind.ParentToMoon)
            {
                if (!TryGetBodyStateAtTime(target, worldTime, out Double2 moonPos, out Double2 moonVel))
                    return info;

                double mu = GetPlanetMu(origin);
                double rSafe = origin.Radius + GetSafeParkingOrbitAlt(origin);
                double rRocket = rocketPos.magnitude;
                double r1 = (!onSurface && IsFinite(rRocket) && rRocket > origin.Radius + 1000.0) ? rRocket : rSafe;
                double r2 = moonPos.magnitude;
                if (r2 <= r1 * 1.02) return info;

                double aTrans = 0.5 * (r1 + r2);
                double tTrans = Math.PI * Math.Sqrt((aTrans * aTrans * aTrans) / mu);
                double hRocket = rocketPos.x * rocketVel.y - rocketPos.y * rocketVel.x;
                double orbitDirSign = (!onSurface && Math.Abs(hRocket) > 100.0) ? (hRocket >= 0.0 ? 1.0 : -1.0) : -1.0;
                double omegaRocket = (!onSurface && Math.Abs(hRocket) > 100.0)
                    ? (hRocket / (r1 * r1))
                    : (orbitDirSign * Math.Sqrt(mu / (r1 * r1 * r1)));
                double omegaTarget = (moonPos.x * moonVel.y - moonPos.y * moonVel.x) / (r2 * r2);

                double dPhaseDt = omegaTarget - omegaRocket;
                if (Math.Abs(dPhaseDt) < 1e-12)
                    return info;

                double idealPhase = WrapAngle(orbitDirSign * Math.PI - omegaTarget * tTrans);
                double rocketAngle = (IsFinite(rocketPos.x) && IsFinite(rocketPos.y) && rocketPos.sqrMagnitude > 1.0)
                    ? Math.Atan2(rocketPos.y, rocketPos.x)
                    : Math.PI * 0.5;
                double moonAngle = Math.Atan2(moonPos.y, moonPos.x);
                double curPhase = WrapAngle(moonAngle - rocketAngle);
                double phaseErr = WrapAngle(idealPhase - curPhase);

                double timeToWin;
                if (Math.Abs(phaseErr) <= 0.045)
                {
                    timeToWin = 0.0;
                }
                else
                {
                    double forwardAngle = (dPhaseDt > 0.0)
                        ? PositiveMod(idealPhase - curPhase, TwoPi)
                        : PositiveMod(curPhase - idealPhase, TwoPi);
                    timeToWin = forwardAngle / Math.Abs(dPhaseDt);
                }

                double vCirc1 = Math.Sqrt(mu / r1);
                double vTransPer = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r1 - 1.0 / aTrans)));
                double estEjDv = Math.Max(0.0, vTransPer - vCirc1);

                double vAtAp = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r2 - 1.0 / aTrans)));
                double vMoonOrb = moonVel.magnitude;
                double vInf = Math.Abs(vMoonOrb - vAtAp);
                double muMoon = GetPlanetMu(target);
                double rCap = target.Radius + (desiredTargetOrbitAlt > 100.0 ? desiredTargetOrbitAlt : GetIdealLowCaptureAlt(target));
                double estCapDv = Math.Max(0.0, Math.Sqrt(vInf * vInf + (2.0 * muMoon) / rCap) - Math.Sqrt(muMoon / rCap));

                info.Valid = true;
                info.CurrentPhaseRad = curPhase;
                info.IdealPhaseRad = idealPhase;
                info.PhaseErrorRad = phaseErr;
                info.TimeToWindowSec = timeToWin;
                info.TransferTimeSec = tTrans;
                info.EstEjectionDvMs = estEjDv;
                info.EstCaptureDvMs = estCapDv;
                info.TargetEjectionAngleRad = rocketAngle;
                return info;
            }

            if (route.Kind == TransferRouteKind.MoonToParent)
            {
                if (!TryGetBodyStateAtTime(origin, worldTime, out Double2 moonPos, out Double2 moonVel))
                    return info;

                double muMoon = GetPlanetMu(origin);
                double muParent = GetPlanetMu(target);
                double rMoon = moonPos.magnitude;
                double vMoon = moonVel.magnitude;
                double moonVelAngle = Math.Atan2(moonVel.y, moonVel.x);

                double rRocket = rocketPos.magnitude;
                double r1 = (!onSurface && IsFinite(rRocket) && rRocket > origin.Radius + 500.0)
                    ? rRocket
                    : (origin.Radius + GetSafeParkingOrbitAlt(origin));
                double rTargetParent = target.Radius + (desiredTargetOrbitAlt > 100.0 ? desiredTargetOrbitAlt : GetIdealLowCaptureAlt(target));
                double aReturn = 0.5 * (rMoon + rTargetParent);
                double vParentAp = Math.Sqrt(Math.Max(0.0, muParent * (2.0 / rMoon - 1.0 / aReturn)));
                double vInf = Math.Max(5.0, Math.Abs(vMoon - vParentAp));

                double vEj = Math.Sqrt(vInf * vInf + (2.0 * muMoon) / r1);
                double estEjDv = Math.Max(0.0, vEj - Math.Sqrt(muMoon / r1));
                double eHyp = 1.0 + (r1 * vInf * vInf) / muMoon;

                double pHyp = r1 * (1.0 + eHyp);
                double rExit = (IsFinite(origin.SOI) && origin.SOI > r1 * 1.2) ? origin.SOI : (r1 * 20.0);
                double cosNuExit = Math.Max(-0.999999, Math.Min(0.999999, (pHyp / rExit - 1.0) / Math.Max(1.0001, eHyp)));
                double nuExit = Math.Acos(cosNuExit);
                double psiExit = Math.Atan2(1.0 + eHyp * cosNuExit, eHyp * Math.Sin(nuExit));
                double deflection = nuExit + psiExit;

                double hRocket = rocketPos.x * rocketVel.y - rocketPos.y * rocketVel.x;
                double orbitDirSign = (!onSurface && Math.Abs(hRocket) > 100.0) ? (hRocket >= 0.0 ? 1.0 : -1.0) : -1.0;
                double escapeAsymptoteAngle = WrapAngle(moonVelAngle + Math.PI);
                double targetEjAngle = WrapAngle(escapeAsymptoteAngle - orbitDirSign * deflection);

                double rocketAngle = (IsFinite(rocketPos.x) && IsFinite(rocketPos.y) && rocketPos.sqrMagnitude > 1.0)
                    ? Math.Atan2(rocketPos.y, rocketPos.x)
                    : targetEjAngle;
                double omegaRocket = (!onSurface && Math.Abs(hRocket) > 100.0)
                    ? (hRocket / (r1 * r1))
                    : (orbitDirSign * Math.Sqrt(muMoon / (r1 * r1 * r1)));
                if (Math.Abs(omegaRocket) < 1e-12)
                    return info;

                double phaseErr = WrapAngle(targetEjAngle - rocketAngle);
                double timeToWin;
                if (Math.Abs(phaseErr) <= 0.030)
                {
                    timeToWin = 0.0;
                }
                else
                {
                    double forwardAngle = (omegaRocket > 0.0)
                        ? PositiveMod(targetEjAngle - rocketAngle, TwoPi)
                        : PositiveMod(rocketAngle - targetEjAngle, TwoPi);
                    timeToWin = forwardAngle / Math.Abs(omegaRocket);
                }

                double tTrans = Math.PI * Math.Sqrt((aReturn * aReturn * aReturn) / muParent);
                double vParentPe = Math.Sqrt(Math.Max(0.0, muParent * (2.0 / rTargetParent - 1.0 / aReturn)));
                double estCapDv = Math.Max(0.0, vParentPe - Math.Sqrt(muParent / rTargetParent));

                info.Valid = true;
                info.CurrentPhaseRad = rocketAngle;
                info.IdealPhaseRad = targetEjAngle;
                info.PhaseErrorRad = phaseErr;
                info.TimeToWindowSec = timeToWin;
                info.TransferTimeSec = tTrans;
                info.EstEjectionDvMs = estEjDv;
                info.EstCaptureDvMs = estCapDv;
                info.TargetEjectionAngleRad = targetEjAngle;
                return info;
            }

            if (route.Kind == TransferRouteKind.SiblingBodies &&
                route.CommonParent != null && route.OriginAncestor != null && route.TargetAncestor != null)
            {
                if (!TryGetBodyStateAtTime(route.OriginAncestor, worldTime, out Double2 origPos, out Double2 origVel) ||
                    !TryGetBodyStateAtTime(route.TargetAncestor, worldTime, out Double2 targPos, out Double2 targVel))
                {
                    return info;
                }

                double rRocket = rocketPos.magnitude;
                double rParkOrig = (!onSurface && origin == route.OriginAncestor && IsFinite(rRocket) && rRocket > origin.Radius + 1000.0)
                    ? rRocket
                    : (route.OriginAncestor.Radius + GetSafeParkingOrbitAlt(route.OriginAncestor));
                double rCapTarg = route.TargetBody.Radius + (desiredTargetOrbitAlt > 100.0 ? desiredTargetOrbitAlt : GetIdealLowCaptureAlt(route.TargetBody));

                PorkchopWindowSolution pork = SolveOptimalInterplanetaryWindow(
                    route.OriginAncestor, route.TargetAncestor, route.CommonParent, rParkOrig, rCapTarg, worldTime);
                if (pork.Valid &&
                    TryGetBodyStateAtTime(route.OriginAncestor, pork.OptimalDepartureTime, out Double2 origDep, out _) &&
                    TryGetBodyStateAtTime(route.TargetAncestor, pork.OptimalDepartureTime, out Double2 targDep, out _))
                {
                    double curPhaseP = WrapAngle(Math.Atan2(targPos.y, targPos.x) - Math.Atan2(origPos.y, origPos.x));
                    double idealPhaseP = WrapAngle(Math.Atan2(targDep.y, targDep.x) - Math.Atan2(origDep.y, origDep.x));
                    info.Valid = true;
                    info.CurrentPhaseRad = curPhaseP;
                    info.IdealPhaseRad = idealPhaseP;
                    info.PhaseErrorRad = WrapAngle(idealPhaseP - curPhaseP);
                    info.TimeToWindowSec = pork.TimeToWindowSec;
                    info.TransferTimeSec = pork.OptimalTimeOfFlightSec;
                    info.EstEjectionDvMs = pork.EstEjectionDvMs;
                    info.EstCaptureDvMs = pork.EstCaptureDvMs;
                    info.TargetEjectionAngleRad = Math.Atan2(pork.DepartureVInfVec.y, pork.DepartureVInfVec.x);
                    return info;
                }

                double muParent = GetPlanetMu(route.CommonParent);
                double r1 = origPos.magnitude;
                double r2 = targPos.magnitude;
                double aTrans = 0.5 * (r1 + r2);
                double tTrans = Math.PI * Math.Sqrt((aTrans * aTrans * aTrans) / muParent);

                double omega1 = (origPos.x * origVel.y - origPos.y * origVel.x) / Math.Max(1.0, r1 * r1);
                double omega2 = (targPos.x * targVel.y - targPos.y * targVel.x) / Math.Max(1.0, r2 * r2);
                double dPhaseDt = omega2 - omega1;
                if (Math.Abs(dPhaseDt) < 1e-12)
                    return info;

                double dir1 = omega1 >= 0.0 ? 1.0 : -1.0;
                double idealPhase = WrapAngle(dir1 * Math.PI - omega2 * tTrans);
                double curPhase = WrapAngle(Math.Atan2(targPos.y, targPos.x) - Math.Atan2(origPos.y, origPos.x));
                double phaseErr = WrapAngle(idealPhase - curPhase);

                double forwardAngle = (dPhaseDt > 0.0)
                    ? PositiveMod(idealPhase - curPhase, TwoPi)
                    : PositiveMod(curPhase - idealPhase, TwoPi);
                double timeToWin = Math.Abs(phaseErr) <= 0.030 ? 0.0 : (forwardAngle / Math.Abs(dPhaseDt));

                double vOrig = origVel.magnitude;
                double vTransDep = Math.Sqrt(Math.Max(0.0, muParent * (2.0 / r1 - 1.0 / aTrans)));
                double vInfDep = Math.Abs(vTransDep - vOrig);
                double muOrig = GetPlanetMu(route.OriginAncestor);
                double estEjDv = Math.Max(0.0, Math.Sqrt(vInfDep * vInfDep + (2.0 * muOrig) / rParkOrig) - Math.Sqrt(muOrig / rParkOrig));

                double vTarg = targVel.magnitude;
                double vTransArr = Math.Sqrt(Math.Max(0.0, muParent * (2.0 / r2 - 1.0 / aTrans)));
                double vInfArr = Math.Abs(vTransArr - vTarg);
                double muTarg = GetPlanetMu(route.TargetBody);
                double estCapDv = Math.Max(0.0, Math.Sqrt(vInfArr * vInfArr + (2.0 * muTarg) / rCapTarg) - Math.Sqrt(muTarg / rCapTarg));

                info.Valid = true;
                info.CurrentPhaseRad = curPhase;
                info.IdealPhaseRad = idealPhase;
                info.PhaseErrorRad = phaseErr;
                info.TimeToWindowSec = timeToWin;
                info.TransferTimeSec = tTrans;
                info.EstEjectionDvMs = estEjDv;
                info.EstCaptureDvMs = estCapDv;
                info.TargetEjectionAngleRad = 0.0;
                return info;
            }

            return info;
        }

        static bool PropagateHyperbolicExitAngle(
            Planet origin,
            double rPark,
            double posAngleRad,
            double orbitDirSign,
            double vEjMag,
            out double exitVelAngleRad)
        {
            exitVelAngleRad = 0.0;
            if (origin == null || rPark < 1.0) return false;

            Double2 pos = new Double2(rPark * Math.Cos(posAngleRad), rPark * Math.Sin(posAngleRad));
            Double2 tangent = new Double2(-orbitDirSign * Math.Sin(posAngleRad), orbitDirSign * Math.Cos(posAngleRad));
            Double2 vel = tangent * vEjMag;

            if (!SimulateOriginSoiExit(origin, pos, vel, 0.0, out _, out Double2 velAtExit, out _) ||
                velAtExit.sqrMagnitude <= 1.0)
            {
                return false;
            }
            exitVelAngleRad = Math.Atan2(velAtExit.y, velAtExit.x);
            return IsFinite(exitVelAngleRad);
        }

        public static bool SimulateOriginSoiExit(
            Planet origin,
            Double2 startPos,
            Double2 startVel,
            double burnDvPrograde,
            out Double2 posAtExit,
            out Double2 velAtExit,
            out double timeToExitSec)
        {
            double spd0 = startVel.magnitude;
            Double2 burnVec = spd0 > 1.0 ? (startVel / spd0) * burnDvPrograde : Double2.zero;
            return SimulateOriginSoiExitVec(origin, startPos, startVel, burnVec, out posAtExit, out velAtExit, out timeToExitSec);
        }

        public static bool SimulateOriginSoiExitVec(
            Planet origin,
            Double2 startPos,
            Double2 startVel,
            Double2 burnDvOrigin,
            out Double2 posAtExit,
            out Double2 velAtExit,
            out double timeToExitSec)
        {
            posAtExit = startPos;
            velAtExit = startVel;
            timeToExitSec = 0.0;
            if (origin == null) return false;

            double mu = GetPlanetMu(origin);
            double soiR = IsFinite(origin.SOI) && origin.SOI > origin.Radius ? origin.SOI : origin.Radius * 12.0;

            Double2 vel = startVel + burnDvOrigin;
            double r0 = startPos.magnitude;
            if (!IsFinite(r0) || r0 <= 1.0) return false;
            if (r0 >= soiR)
            {
                posAtExit = startPos;
                velAtExit = vel;
                timeToExitSec = 0.0;
                return true;
            }

            if (Double2.Dot(startPos, vel) < 0.0)
            {
                ComputeTimeToPeriapsis(startPos, vel, mu, out _, out double peR, out _, out _);
                if (!IsFinite(peR) || peR <= origin.Radius * 0.98)
                    return false;
            }

            double tExit = ComputeTimeToReachRadius(startPos, vel, mu, soiR);
            if (!IsFinite(tExit) || tExit < 0.0)
                return false;

            if (!PropagateKepler2D(startPos, vel, mu, tExit, out posAtExit, out velAtExit))
                return false;

            for (int polish = 0; polish < 3; polish++)
            {
                double rNow = posAtExit.magnitude;
                if (!IsFinite(rNow) || rNow <= 1.0)
                    return false;
                double errR = soiR - rNow;
                if (Math.Abs(errR) < 0.5)
                    break;
                double vr = Double2.Dot(posAtExit / rNow, velAtExit);
                if (Math.Abs(vr) < 1e-3)
                    break;
                double dtCorr = errR / vr;
                double nextT = Math.Max(0.0, tExit + dtCorr);
                if (!PropagateKepler2D(startPos, vel, mu, nextT, out Double2 nextPos, out Double2 nextVel))
                    break;
                tExit = nextT;
                posAtExit = nextPos;
                velAtExit = nextVel;
            }

            timeToExitSec = tExit;
            return IsFinite(timeToExitSec) && posAtExit.magnitude >= soiR * 0.999;
        }

        public static InterplanetaryEjectionInfo ComputeInterplanetaryEjection(
            BodyTransferRoute route,
            Double2 posRelOrigin,
            Double2 velRelOrigin,
            double worldTimeNow)
        {
            InterplanetaryEjectionInfo info = new InterplanetaryEjectionInfo { Valid = false };
            if (route.Kind != TransferRouteKind.SiblingBodies ||
                route.OriginBody == null || route.CommonParent == null ||
                route.OriginAncestor == null || route.TargetAncestor == null)
            {
                return info;
            }

            if (!TryGetBodyStateAtTime(route.OriginAncestor, worldTimeNow, out Double2 p1, out Double2 v1) ||
                !TryGetBodyStateAtTime(route.TargetAncestor, worldTimeNow, out Double2 p2, out _))
            {
                return info;
            }

            double muParent = GetPlanetMu(route.CommonParent);
            double r1 = p1.magnitude;
            double r2 = p2.magnitude;
            if (r1 <= 1.0 || r2 <= 1.0) return info;

            double aTrans = 0.5 * (r1 + r2);
            double tTrans = Math.PI * Math.Sqrt((aTrans * aTrans * aTrans) / muParent);
            double vCirc1 = Math.Sqrt(muParent / r1);
            double vTrans1 = Math.Sqrt(Math.Max(0.0, muParent * (2.0 / r1 - 1.0 / aTrans)));
            double vInfSigned = vTrans1 - vCirc1;
            double vInf = Math.Abs(vInfSigned);

            double v1Angle = Math.Atan2(v1.y, v1.x);
            double asymptoteAngle = vInfSigned >= 0.0 ? v1Angle : WrapAngle(v1Angle + Math.PI);

            double rPark = posRelOrigin.magnitude;
            if (!IsFinite(rPark) || rPark <= route.OriginBody.Radius)
                return info;

            double muOrigin = GetPlanetMu(route.OriginBody);
            double hRocket = posRelOrigin.x * velRelOrigin.y - posRelOrigin.y * velRelOrigin.x;
            double orbitDirSign = Math.Abs(hRocket) > 100.0 ? (hRocket >= 0.0 ? 1.0 : -1.0) : -1.0;
            double omegaRocket = Math.Abs(hRocket) > 100.0
                ? (hRocket / (rPark * rPark))
                : (orbitDirSign * Math.Sqrt(muOrigin / (rPark * rPark * rPark)));
            if (Math.Abs(omegaRocket) < 1e-12)
                return info;

            double vEj = Math.Sqrt(vInf * vInf + (2.0 * muOrigin) / rPark);
            double dvEjEst = Math.Max(10.0, vEj - velRelOrigin.magnitude);
            double eHyp = 1.0 + (rPark * vInf * vInf) / muOrigin;
            double beta = Math.Acos(Math.Max(-1.0, Math.Min(1.0, -1.0 / Math.Max(1.0001, eHyp))));

            double candA = WrapAngle(asymptoteAngle - orbitDirSign * beta);
            double candB = WrapAngle(asymptoteAngle + orbitDirSign * beta);
            double errA = Math.PI;
            double errB = Math.PI;
            double exitA = candA;
            double exitB = candB;

            if (PropagateHyperbolicExitAngle(route.OriginBody, rPark, candA, orbitDirSign, vEj, out exitA))
                errA = Math.Abs(WrapAngle(exitA - asymptoteAngle));
            if (PropagateHyperbolicExitAngle(route.OriginBody, rPark, candB, orbitDirSign, vEj, out exitB))
                errB = Math.Abs(WrapAngle(exitB - asymptoteAngle));

            double bestTheta = errA <= errB ? candA : candB;
            double bestExit = errA <= errB ? exitA : exitB;
            if (errA < Math.PI || errB < Math.PI)
                bestTheta = WrapAngle(bestTheta - WrapAngle(bestExit - asymptoteAngle));

            double rocketAngle = Math.Atan2(posRelOrigin.y, posRelOrigin.x);
            double tToEj = ComputeTimeToAngleSec(rocketAngle, bestTheta, omegaRocket);

            info.Valid = true;
            info.EjectionPosAngleRad = bestTheta;
            info.AsymptoteAngleRad = asymptoteAngle;
            info.RequiredVInfMs = vInf;
            info.EstEjectionDvMs = dvEjEst;
            info.TargetEjectionSpeedMs = vEj;
            info.TimeToEjectionSec = tToEj;
            info.TransferTimeSec = tTrans;
            info.OrbitDirSign = orbitDirSign;
            return info;
        }

        static bool TryEvalRelativeSeparation(
            Double2 r0,
            Double2 v0,
            double muParent,
            Planet targetBody,
            double worldTimeNow,
            double dt,
            out double dist,
            out Double2 relPos,
            out Double2 relVel)
        {
            dist = double.MaxValue;
            relPos = Double2.zero;
            relVel = Double2.zero;

            if (!PropagateKepler2D(r0, v0, muParent, dt, out Double2 rSc, out Double2 vSc))
                return false;
            if (!TryGetBodyStateAtTime(targetBody, worldTimeNow + dt, out Double2 rTarg, out Double2 vTarg))
                return false;

            relPos = rSc - rTarg;
            relVel = vSc - vTarg;
            dist = relPos.magnitude;
            return IsFinite(dist);
        }

        static bool FinalizeSoiEntryAt(
            Planet targetBody,
            Double2 r0,
            Double2 v0,
            double muParent,
            double muTarget,
            double worldTimeNow,
            double tSoi,
            out EncounterSolution sol)
        {
            sol = default(EncounterSolution);
            if (!TryEvalRelativeSeparation(r0, v0, muParent, targetBody, worldTimeNow, tSoi,
                out _, out Double2 relSoi, out Double2 relVelSoi))
            {
                return false;
            }

            ComputeTimeToPeriapsis(relSoi, relVelSoi, muTarget, out _, out double peR, out _, out _);
            double hRel = relSoi.x * relVelSoi.y - relSoi.y * relVelSoi.x;
            double signH = hRel >= 0.0 ? 1.0 : -1.0;

            sol.EntersTargetSoi = true;
            sol.BestBurnDvMs = 0.0;
            sol.ClosestApproachDist = peR;
            sol.PredictedTargetPeAlt = peR - targetBody.Radius;
            sol.TimeToSoiOrClosestSec = tSoi;
            sol.SignedMissMeters = signH * peR;
            sol.SignedPeRadiusMeters = signH * peR;
            sol.HyperbolicBTargetSign = signH;
            return true;
        }

        static double BisectSoiCrossing(
            Double2 r0,
            Double2 v0,
            double muParent,
            Planet targetBody,
            double worldTimeNow,
            double soiTarg,
            double tLo,
            double tHi)
        {
            if (tLo >= tHi)
                return tHi;

            for (int bIter = 0; bIter < 32; bIter++)
            {
                double tMid = 0.5 * (tLo + tHi);
                if (!TryEvalRelativeSeparation(r0, v0, muParent, targetBody, worldTimeNow, tMid, out double dMid, out _, out _))
                    break;
                if (dMid <= soiTarg)
                    tHi = tMid;
                else
                    tLo = tMid;

                if (Math.Abs(dMid - soiTarg) < 10.0 || (tHi - tLo) < 1e-3)
                    break;
            }
            return tHi;
        }

        static bool SimulateAnalyticalTwoBodyEncounter(
            Planet commonParent,
            Planet targetBody,
            Double2 r0,
            Double2 v0,
            double worldTimeNow,
            double maxDurationSec,
            int coarseSamples,
            out EncounterSolution sol)
        {
            sol = new EncounterSolution
            {
                EntersTargetSoi = false,
                BestBurnDvMs = 0.0,
                ClosestApproachDist = double.MaxValue,
                PredictedTargetPeAlt = double.MaxValue,
                TimeToSoiOrClosestSec = 0.0,
                SignedMissMeters = double.MaxValue,
                SignedPeRadiusMeters = double.MaxValue,
                HyperbolicBTargetSign = 1.0
            };

            if (commonParent == null || targetBody == null)
                return false;

            double muParent = GetPlanetMu(commonParent);
            double muTarget = GetPlanetMu(targetBody);
            double soiTarg = IsFinite(targetBody.SOI) && targetBody.SOI > targetBody.Radius
                ? targetBody.SOI
                : targetBody.Radius * 12.0;
            double parentCrashR = Math.Max(1.0, commonParent.Radius * 0.98);

            if (TryEvalRelativeSeparation(r0, v0, muParent, targetBody, worldTimeNow, 0.0,
                out double d0, out _, out _) && d0 <= soiTarg)
            {
                return FinalizeSoiEntryAt(targetBody, r0, v0, muParent, muTarget, worldTimeNow, 0.0, out sol);
            }

            int n = Math.Max(60, coarseSamples);
            double tMax = Math.Max(300.0, maxDurationSec);
            double[] times = new double[n + 1];
            double[] dists = new double[n + 1];
            int validCount = 0;

            for (int i = 0; i <= n; i++)
            {
                double t = (tMax * i) / n;
                if (!PropagateKepler2D(r0, v0, muParent, t, out Double2 rSc, out _))
                    break;
                if (i > 0 && rSc.magnitude <= parentCrashR)
                    break;
                if (!TryGetBodyStateAtTime(targetBody, worldTimeNow + t, out Double2 rTarg, out _))
                    break;

                double d = (rSc - rTarg).magnitude;
                if (!IsFinite(d))
                    break;

                if (validCount > 0 && d <= soiTarg)
                {
                    double tSoi = BisectSoiCrossing(r0, v0, muParent, targetBody, worldTimeNow, soiTarg, times[validCount - 1], t);
                    return FinalizeSoiEntryAt(targetBody, r0, v0, muParent, muTarget, worldTimeNow, tSoi, out sol);
                }

                times[validCount] = t;
                dists[validCount] = d;
                validCount++;
            }

            if (validCount < 2)
                return false;

            List<int> candCenters = new List<int>();
            for (int i = 1; i < validCount - 1; i++)
            {
                if (dists[i] <= dists[i - 1] && dists[i] <= dists[i + 1])
                    candCenters.Add(i);
            }
            if (dists[validCount - 1] < dists[validCount - 2])
                candCenters.Add(validCount - 1);
            if (candCenters.Count == 0)
            {
                int minIdx = 0;
                for (int i = 1; i < validCount; i++)
                {
                    if (dists[i] < dists[minIdx]) minIdx = i;
                }
                candCenters.Add(minIdx);
            }

            int earliestIdx = candCenters[0];
            if (candCenters.Count > 3)
            {
                candCenters.Sort((a, b) => dists[a].CompareTo(dists[b]));
                candCenters.RemoveRange(3, candCenters.Count - 3);
                if (!candCenters.Contains(earliestIdx))
                    candCenters[2] = earliestIdx;
                candCenters.Sort((a, b) => times[a].CompareTo(times[b]));
            }

            const double GoldenInv = 0.6180339887498949;
            bool foundSoi = false;
            double bestSoiTca = double.MaxValue;
            int bestSoiIdx = 0;
            double bestOverallDmin = double.MaxValue;
            double bestOverallTca = 0.0;

            for (int c = 0; c < candCenters.Count; c++)
            {
                int idx = candCenters[c];
                double a = times[Math.Max(0, idx - 1)];
                double b = times[Math.Min(validCount - 1, idx + 1)];
                if (b <= a + 1e-6) continue;

                double x1 = b - GoldenInv * (b - a);
                double x2 = a + GoldenInv * (b - a);
                double f1 = TryEvalRelativeSeparation(r0, v0, muParent, targetBody, worldTimeNow, x1, out double d1, out _, out _) ? d1 : double.MaxValue;
                double f2 = TryEvalRelativeSeparation(r0, v0, muParent, targetBody, worldTimeNow, x2, out double d2, out _, out _) ? d2 : double.MaxValue;

                for (int iter = 0; iter < 24; iter++)
                {
                    if (f1 <= f2)
                    {
                        b = x2;
                        x2 = x1;
                        f2 = f1;
                        x1 = b - GoldenInv * (b - a);
                        f1 = TryEvalRelativeSeparation(r0, v0, muParent, targetBody, worldTimeNow, x1, out d1, out _, out _) ? d1 : double.MaxValue;
                    }
                    else
                    {
                        a = x1;
                        x1 = x2;
                        f1 = f2;
                        x2 = a + GoldenInv * (b - a);
                        f2 = TryEvalRelativeSeparation(r0, v0, muParent, targetBody, worldTimeNow, x2, out d2, out _, out _) ? d2 : double.MaxValue;
                    }
                    if ((b - a) < 0.08)
                        break;
                }

                double tCa = f1 <= f2 ? x1 : x2;
                double dCa = f1 <= f2 ? f1 : f2;
                if (!IsFinite(dCa)) continue;

                if (dCa < bestOverallDmin)
                {
                    bestOverallDmin = dCa;
                    bestOverallTca = tCa;
                }
                if (dCa <= soiTarg && (!foundSoi || tCa < bestSoiTca))
                {
                    foundSoi = true;
                    bestSoiTca = tCa;
                    bestSoiIdx = idx;
                }
            }

            if (!IsFinite(bestOverallDmin) || bestOverallDmin > 1e30)
                return false;

            if (foundSoi)
            {
                double tLeft = times[Math.Max(0, bestSoiIdx - 1)];
                double tSoi = BisectSoiCrossing(r0, v0, muParent, targetBody, worldTimeNow, soiTarg, tLeft, bestSoiTca);
                return FinalizeSoiEntryAt(targetBody, r0, v0, muParent, muTarget, worldTimeNow, tSoi, out sol);
            }

            if (!TryEvalRelativeSeparation(r0, v0, muParent, targetBody, worldTimeNow, bestOverallTca,
                out double finalDmin, out Double2 relCa, out Double2 relVelCa))
            {
                return false;
            }

            double hCa = relCa.x * relVelCa.y - relCa.y * relVelCa.x;
            double signCa = hCa >= 0.0 ? 1.0 : -1.0;
            sol.EntersTargetSoi = false;
            sol.ClosestApproachDist = finalDmin;
            sol.PredictedTargetPeAlt = double.MaxValue;
            sol.TimeToSoiOrClosestSec = bestOverallTca;
            sol.SignedMissMeters = signCa * finalDmin;
            sol.SignedPeRadiusMeters = signCa * finalDmin;
            sol.HyperbolicBTargetSign = signCa;
            return true;
        }

        public static bool SimulateHeliocentricEncounter(
            Planet commonParent,
            Planet targetBody,
            Double2 pHelio,
            Double2 vHelio,
            double worldTimeNow,
            Double2 dvVectorHelio,
            double maxDurationSec,
            out EncounterSolution sol)
        {
            double tMax = Math.Max(600.0, maxDurationSec);
            int samples = tMax < 120000.0 ? 200 : 320;
            bool ok = SimulateAnalyticalTwoBodyEncounter(
                commonParent, targetBody, pHelio, vHelio + dvVectorHelio, worldTimeNow, tMax, samples, out sol);
            sol.BestBurnDvMs = dvVectorHelio.magnitude;
            return ok;
        }

        public static bool SimulateInterplanetaryFromOriginSoi(
            BodyTransferRoute route,
            Double2 posRelOrigin,
            Double2 velRelOrigin,
            double worldTimeNow,
            double burnDvPrograde,
            out EncounterSolution sol,
            double tofEstimateSec = 0.0)
        {
            double spd0 = velRelOrigin.magnitude;
            Double2 burnVec = spd0 > 1.0 ? (velRelOrigin / spd0) * burnDvPrograde : Double2.zero;
            bool ok = SimulateInterplanetaryFromOriginSoiVec(
                route, posRelOrigin, velRelOrigin, worldTimeNow, burnVec, out sol, tofEstimateSec);
            sol.BestBurnDvMs = burnDvPrograde;
            return ok;
        }

        public static bool SimulateOriginSoiFiniteBurnAndExit(
            Planet originBody,
            Double2 pos0,
            Double2 vel0,
            double burnDvPrograde,
            double initAccelMs2,
            double exhaustVelMs,
            out Double2 exitPos,
            out Double2 exitVel,
            out double timeToExitSec)
        {
            exitPos = pos0;
            exitVel = vel0;
            timeToExitSec = 0.0;
            if (originBody == null) return false;

            if (initAccelMs2 <= 0.2 || burnDvPrograde <= 1.0)
            {
                double spd0 = vel0.magnitude;
                Double2 dvVec = spd0 > 1.0 ? (vel0 / spd0) * burnDvPrograde : Double2.zero;
                return SimulateOriginSoiExitVec(originBody, pos0, vel0, dvVec, out exitPos, out exitVel, out timeToExitSec);
            }

            double mu = GetPlanetMu(originBody);
            double soiR = IsFinite(originBody.SOI) && originBody.SOI > originBody.Radius ? originBody.SOI : originBody.Radius * 12.0;
            double surfR = Math.Max(1.0, originBody.Radius);

            Double2 pos = pos0;
            Double2 vel = vel0;
            double dvDone = 0.0;
            double tBurn = 0.0;
            const double DtStep = 1.0;

            void EvalFiniteDeriv(Double2 pState, Double2 vState, double dvState, out Double2 dp, out Double2 dv, out double aThr)
            {
                double rState = Math.Max(1.0, pState.magnitude);
                double invR3 = 1.0 / (rState * rState * rState);
                double spdState = vState.magnitude;
                Double2 proDir = spdState > 1.0 ? (vState / spdState) : new Double2(pState.y / rState, -pState.x / rState);
                aThr = (exhaustVelMs > 10.0)
                    ? initAccelMs2 * Math.Exp(Math.Min(15.0, dvState / exhaustVelMs))
                    : initAccelMs2;
                dp = vState;
                dv = new Double2(-mu * pState.x * invR3, -mu * pState.y * invR3) + proDir * aThr;
            }

            for (int step = 0; step < 3600 && dvDone < burnDvPrograde; step++)
            {
                double rNow = pos.magnitude;
                if (!IsFinite(rNow) || rNow < surfR * 0.98)
                    return false;
                if (rNow >= soiR)
                {
                    exitPos = pos;
                    exitVel = vel;
                    timeToExitSec = tBurn;
                    return true;
                }

                EvalFiniteDeriv(pos, vel, dvDone, out Double2 k1p, out Double2 k1v, out double k1a);
                double remDv = burnDvPrograde - dvDone;
                double dt = Math.Min(DtStep, remDv / Math.Max(0.1, k1a));
                if (dt <= 1e-4) break;

                EvalFiniteDeriv(pos + k1p * (0.5 * dt), vel + k1v * (0.5 * dt), dvDone + k1a * (0.5 * dt),
                    out Double2 k2p, out Double2 k2v, out double k2a);
                EvalFiniteDeriv(pos + k2p * (0.5 * dt), vel + k2v * (0.5 * dt), dvDone + k2a * (0.5 * dt),
                    out Double2 k3p, out Double2 k3v, out double k3a);
                EvalFiniteDeriv(pos + k3p * dt, vel + k3v * dt, dvDone + k3a * dt,
                    out Double2 k4p, out Double2 k4v, out double k4a);

                pos += (k1p + k2p * 2.0 + k3p * 2.0 + k4p) * (dt / 6.0);
                vel += (k1v + k2v * 2.0 + k3v * 2.0 + k4v) * (dt / 6.0);
                dvDone += ((k1a + 2.0 * k2a + 2.0 * k3a + k4a) / 6.0) * dt;
                tBurn += dt;
            }

            if (!SimulateOriginSoiExitVec(originBody, pos, vel, Double2.zero, out exitPos, out exitVel, out double tCoast))
                return false;

            timeToExitSec = tBurn + tCoast;
            return IsFinite(timeToExitSec);
        }

        public static bool SimulateInterplanetaryFromOriginSoiFiniteBurn(
            BodyTransferRoute route,
            Double2 posRelOrigin,
            Double2 velRelOrigin,
            double worldTimeNow,
            double burnDvPrograde,
            double initAccelMs2,
            double exhaustVelMs,
            out EncounterSolution sol,
            double tofEstimateSec = 0.0)
        {
            sol = new EncounterSolution
            {
                EntersTargetSoi = false,
                BestBurnDvMs = burnDvPrograde,
                ClosestApproachDist = double.MaxValue,
                PredictedTargetPeAlt = double.MaxValue,
                TimeToSoiOrClosestSec = 0.0
            };

            if (route.Kind != TransferRouteKind.SiblingBodies ||
                route.OriginBody == null || route.CommonParent == null ||
                route.OriginAncestor == null || route.TargetAncestor == null)
            {
                return false;
            }

            if (!SimulateOriginSoiFiniteBurnAndExit(route.OriginBody, posRelOrigin, velRelOrigin,
                burnDvPrograde, initAccelMs2, exhaustVelMs, out Double2 exitPos, out Double2 exitVel, out double tExit))
            {
                return false;
            }

            double exitWt = worldTimeNow + tExit;
            if (!TryGetBodyStateAtTime(route.OriginAncestor, exitWt, out Double2 origPosH, out _) ||
                !TryGetBodyStateAtTime(route.TargetAncestor, exitWt, out Double2 targPosH, out _))
            {
                return false;
            }

            double muParent = GetPlanetMu(route.CommonParent);
            double aTrans = 0.5 * (origPosH.magnitude + targPosH.magnitude);
            double tTrans = Math.PI * Math.Sqrt((aTrans * aTrans * aTrans) / muParent);
            double tMaxHelio = Math.Max(Math.Max(tofEstimateSec, tTrans) * 1.45, 200000.0);

            Double2 pHelio = origPosH + exitPos;
            Double2 vHelio = origPosH.sqrMagnitude > 1.0 && TryGetBodyStateAtTime(route.OriginAncestor, exitWt, out _, out Double2 origVelH)
                ? origVelH + exitVel
                : exitVel;
            if (!SimulateHeliocentricEncounter(route.CommonParent, route.TargetAncestor, pHelio, vHelio, exitWt, Double2.zero, tMaxHelio, out sol))
                return false;

            sol.BestBurnDvMs = burnDvPrograde;
            sol.TimeToSoiOrClosestSec += tExit;
            return true;
        }

        public static bool SimulateInterplanetaryFromOriginSoiVec(
            BodyTransferRoute route,
            Double2 posRelOrigin,
            Double2 velRelOrigin,
            double worldTimeNow,
            Double2 burnDvOrigin,
            out EncounterSolution sol,
            double tofEstimateSec = 0.0)
        {
            sol = new EncounterSolution
            {
                EntersTargetSoi = false,
                BestBurnDvMs = burnDvOrigin.magnitude,
                ClosestApproachDist = double.MaxValue,
                PredictedTargetPeAlt = double.MaxValue,
                TimeToSoiOrClosestSec = 0.0
            };

            if (route.Kind != TransferRouteKind.SiblingBodies ||
                route.OriginBody == null || route.CommonParent == null ||
                route.OriginAncestor == null || route.TargetAncestor == null)
            {
                return false;
            }

            if (!SimulateOriginSoiExitVec(route.OriginBody, posRelOrigin, velRelOrigin, burnDvOrigin,
                out Double2 exitPos, out Double2 exitVel, out double tExit))
            {
                return false;
            }

            double exitWt = worldTimeNow + tExit;
            if (!TryGetBodyStateAtTime(route.OriginAncestor, exitWt, out Double2 origPosH, out Double2 origVelH) ||
                !TryGetBodyStateAtTime(route.TargetAncestor, exitWt, out Double2 targPosH, out _))
            {
                return false;
            }

            double muParent = GetPlanetMu(route.CommonParent);
            double aTrans = 0.5 * (origPosH.magnitude + targPosH.magnitude);
            double tTrans = Math.PI * Math.Sqrt((aTrans * aTrans * aTrans) / muParent);
            double tMaxHelio = Math.Max(Math.Max(tofEstimateSec, tTrans) * 1.45, 200000.0);

            Double2 pHelio = origPosH + exitPos;
            Double2 vHelio = origVelH + exitVel;
            if (!SimulateHeliocentricEncounter(route.CommonParent, route.TargetAncestor, pHelio, vHelio, exitWt, Double2.zero, tMaxHelio, out sol))
                return false;

            sol.BestBurnDvMs = burnDvOrigin.magnitude;
            sol.TimeToSoiOrClosestSec += tExit;
            return true;
        }

        static double ScoreInterplanetaryEncounter(EncounterSolution cand, double minSafePeAlt, double desiredTargetAlt)
        {
            if (cand.EntersTargetSoi && cand.PredictedTargetPeAlt >= minSafePeAlt)
                return Math.Abs(cand.PredictedTargetPeAlt - desiredTargetAlt);
            if (cand.EntersTargetSoi)
                return 1e9 + Math.Max(0.0, minSafePeAlt - cand.PredictedTargetPeAlt) * 100.0;
            return 1e12 + (IsFinite(cand.ClosestApproachDist) ? cand.ClosestApproachDist : 1e25);
        }

        static double ScoreInterplanetaryEncounterBand(EncounterSolution cand, double minSafePeAlt, double desiredTargetAlt, double maxAcceptablePeAlt)
        {
            if (cand.EntersTargetSoi && cand.PredictedTargetPeAlt >= minSafePeAlt && cand.PredictedTargetPeAlt <= maxAcceptablePeAlt)
                return Math.Abs(cand.PredictedTargetPeAlt - desiredTargetAlt);
            if (cand.EntersTargetSoi && cand.PredictedTargetPeAlt > maxAcceptablePeAlt)
                return 1e7 + Math.Abs(cand.PredictedTargetPeAlt - desiredTargetAlt) * 2.0;
            if (cand.EntersTargetSoi)
                return 1e10 + Math.Max(0.0, minSafePeAlt - cand.PredictedTargetPeAlt) * 100.0;
            return 1e12 + (IsFinite(cand.ClosestApproachDist) ? cand.ClosestApproachDist : 1e25);
        }

        delegate bool EncounterEvalDelegate(Double2 dvVec, out EncounterSolution sol);

        static bool RunSignedMissDifferentialCorrector(
            Planet targetBody,
            double desiredTargetPeAlt,
            double minSafePe,
            double maxAcceptablePe,
            double maxBudgetDvMs,
            Double2 proUnit,
            Double2 normUnit,
            double seedP,
            double seedN,
            double preferredSign,
            EncounterEvalDelegate evalFunc,
            ref Double2 bestDv,
            ref EncounterSolution bestSol,
            ref double bestScore)
        {
            if (targetBody == null || evalFunc == null || maxBudgetDvMs <= 0.1)
                return false;

            double desiredRadius = Math.Max(1.0, targetBody.Radius) + desiredTargetPeAlt;
            double peTol = Math.Max(250.0, desiredTargetPeAlt * 0.005);
            bool anyImproved = false;

            double[] signsToTry = preferredSign >= 0.0 ? new[] { 1.0, -1.0 } : new[] { -1.0, 1.0 };
            for (int si = 0; si < signsToTry.Length; si++)
            {
                if (si > 0 && bestSol.EntersTargetSoi &&
                    bestSol.PredictedTargetPeAlt >= minSafePe &&
                    bestSol.PredictedTargetPeAlt <= maxAcceptablePe &&
                    Math.Abs(bestSol.PredictedTargetPeAlt - desiredTargetPeAlt) <= peTol * 2.0)
                {
                    break;
                }

                double sTarget = signsToTry[si] * desiredRadius;
                double curP = seedP;
                double curN = seedN;

                Double2 initDv = proUnit * curP + normUnit * curN;
                if (!evalFunc(initDv, out EncounterSolution curSol))
                    continue;
                if (!IsFinite(curSol.SignedMissMeters))
                    continue;

                double curScore = ScoreInterplanetaryEncounterBand(curSol, minSafePe, desiredTargetPeAlt, maxAcceptablePe) + initDv.magnitude * 0.50;
                if (curScore < bestScore)
                {
                    bestScore = curScore;
                    bestSol = curSol;
                    bestDv = initDv;
                    anyImproved = true;
                }

                for (int iter = 0; iter < 12; iter++)
                {
                    if (curSol.EntersTargetSoi &&
                        curSol.PredictedTargetPeAlt >= minSafePe &&
                        Math.Abs(curSol.PredictedTargetPeAlt - desiredTargetPeAlt) <= peTol)
                    {
                        break;
                    }

                    double curMag = Math.Sqrt(curP * curP + curN * curN);
                    double eps = Math.Max(0.02, Math.Min(0.5, 0.01 * Math.Max(1.0, curMag)));

                    bool okPp = evalFunc(proUnit * (curP + eps) + normUnit * curN, out EncounterSolution sPp) && IsFinite(sPp.SignedMissMeters);
                    bool okPm = evalFunc(proUnit * (curP - eps) + normUnit * curN, out EncounterSolution sPm) && IsFinite(sPm.SignedMissMeters);
                    bool okNp = evalFunc(proUnit * curP + normUnit * (curN + eps), out EncounterSolution sNp) && IsFinite(sNp.SignedMissMeters);
                    bool okNm = evalFunc(proUnit * curP + normUnit * (curN - eps), out EncounterSolution sNm) && IsFinite(sNm.SignedMissMeters);

                    double dSdp = (okPp && okPm) ? ((sPp.SignedMissMeters - sPm.SignedMissMeters) / (2.0 * eps))
                        : (okPp ? ((sPp.SignedMissMeters - curSol.SignedMissMeters) / eps) : 0.0);
                    double dSdn = (okNp && okNm) ? ((sNp.SignedMissMeters - sNm.SignedMissMeters) / (2.0 * eps))
                        : (okNp ? ((sNp.SignedMissMeters - curSol.SignedMissMeters) / eps) : 0.0);

                    double gradSq = dSdp * dSdp + dSdn * dSdn;
                    if (!IsFinite(gradSq) || gradSq < 1e-6)
                        break;

                    double errS = curSol.SignedMissMeters - sTarget;
                    double damp = gradSq * 1e-4 + 1e-6;
                    double scale = -errS / (gradSq + damp);
                    double stepP = scale * dSdp;
                    double stepN = scale * dSdn;
                    double stepMag = Math.Sqrt(stepP * stepP + stepN * stepN);
                    double maxStep = Math.Max(25.0, maxBudgetDvMs * 0.45);
                    if (stepMag > maxStep)
                    {
                        double k = maxStep / stepMag;
                        stepP *= k;
                        stepN *= k;
                    }

                    double curErrAbs = Math.Abs(errS);
                    bool accepted = false;
                    double alpha = 1.0;
                    for (int ls = 0; ls < 5; ls++)
                    {
                        double candP = curP + alpha * stepP;
                        double candN = curN + alpha * stepN;
                        double candMag = Math.Sqrt(candP * candP + candN * candN);
                        if (candMag > maxBudgetDvMs)
                        {
                            double clampScale = maxBudgetDvMs / Math.Max(1e-9, candMag);
                            candP *= clampScale;
                            candN *= clampScale;
                            candMag = maxBudgetDvMs;
                        }

                        Double2 candDv = proUnit * candP + normUnit * candN;
                        if (evalFunc(candDv, out EncounterSolution candSol) && IsFinite(candSol.SignedMissMeters))
                        {
                            double candErrAbs = Math.Abs(candSol.SignedMissMeters - sTarget);
                            double candScore = ScoreInterplanetaryEncounterBand(candSol, minSafePe, desiredTargetPeAlt, maxAcceptablePe) + candMag * 0.50;
                            if (candScore < bestScore)
                            {
                                bestScore = candScore;
                                bestSol = candSol;
                                bestDv = candDv;
                                anyImproved = true;
                            }

                            if (candScore < curScore || candErrAbs < curErrAbs * 0.96)
                            {
                                curP = candP;
                                curN = candN;
                                curSol = candSol;
                                curScore = candScore;
                                accepted = true;
                                break;
                            }
                        }

                        alpha *= 0.5;
                    }

                    if (!accepted)
                        break;
                }
            }

            return anyImproved;
        }

        public static bool SolveOriginSoiTrim(
            BodyTransferRoute route,
            Double2 posRelOrigin,
            Double2 velRelOrigin,
            double worldTimeNow,
            double maxBudgetDvMs,
            double desiredTargetPeAlt,
            double tofEstimateSec,
            out Double2 bestDvOrigin,
            out EncounterSolution bestSol)
        {
            bestDvOrigin = Double2.zero;
            bestSol = default(EncounterSolution);
            if (route.Kind != TransferRouteKind.SiblingBodies ||
                route.OriginBody == null || route.TargetAncestor == null || route.CommonParent == null ||
                velRelOrigin.sqrMagnitude <= 1.0)
            {
                return false;
            }

            double budget = Math.Min(maxBudgetDvMs, 95.0);
            if (budget < 0.8)
                return false;

            bool baseOk = SimulateInterplanetaryFromOriginSoiVec(
                route, posRelOrigin, velRelOrigin, worldTimeNow, Double2.zero, out bestSol, tofEstimateSec);

            double idealLowAlt = GetIdealLowCaptureAlt(route.TargetAncestor);
            double floorAlt = GetPlanetCaptureSafetyFloorAlt(route.TargetAncestor);
            double minSafePe = Math.Max(floorAlt, Math.Min(desiredTargetPeAlt * 0.80, idealLowAlt * 0.85));
            double maxAcceptablePe = GetMaxAcceptableTargetPeAlt(route.TargetAncestor, desiredTargetPeAlt);
            double baseClosest = (baseOk && IsFinite(bestSol.ClosestApproachDist)) ? bestSol.ClosestApproachDist : double.MaxValue;

            if (baseOk && bestSol.EntersTargetSoi &&
                bestSol.PredictedTargetPeAlt >= minSafePe &&
                bestSol.PredictedTargetPeAlt <= maxAcceptablePe)
            {
                return true;
            }

            double vMag = Math.Max(1.0, velRelOrigin.magnitude);
            Double2 proUnit = velRelOrigin / vMag;
            Double2 normUnit = new Double2(-proUnit.y, proUnit.x);

            double curP = 0.0;
            double curN = 0.0;
            double bestScore = baseOk
                ? ScoreInterplanetaryEncounterBand(bestSol, minSafePe, desiredTargetPeAlt, maxAcceptablePe)
                : 1e28;

            EncounterEvalDelegate evalTrim = (Double2 dvVec, out EncounterSolution candSol) =>
                SimulateInterplanetaryFromOriginSoiVec(route, posRelOrigin, velRelOrigin, worldTimeNow, dvVec, out candSol, tofEstimateSec);

            const int SweepN = 15;
            for (int isw = 0; isw < SweepN; isw++)
            {
                double candP = -budget + (2.0 * budget * isw) / (SweepN - 1);
                if (Math.Abs(candP) < 0.5) continue;
                Double2 dvVec = proUnit * candP;
                if (!evalTrim(dvVec, out EncounterSolution candSol))
                    continue;

                double sc = ScoreInterplanetaryEncounterBand(candSol, minSafePe, desiredTargetPeAlt, maxAcceptablePe) + Math.Abs(candP) * 0.50;
                if (sc < bestScore)
                {
                    bestScore = sc;
                    bestSol = candSol;
                    bestDvOrigin = dvVec;
                    curP = candP;
                    curN = 0.0;
                }
            }

            const int GridN = 5;
            for (int ip = 0; ip < GridN; ip++)
            {
                double fracP = (ip / 2.0) - 1.0;
                double candP = fracP * budget;
                for (int inr = 0; inr < GridN; inr++)
                {
                    double fracN = (inr / 2.0) - 1.0;
                    double candN = fracN * budget;
                    double mag2 = candP * candP + candN * candN;
                    if (mag2 > budget * budget || mag2 < 1e-6)
                        continue;

                    Double2 dvVec = proUnit * candP + normUnit * candN;
                    if (!evalTrim(dvVec, out EncounterSolution candSol))
                        continue;

                    double sc = ScoreInterplanetaryEncounterBand(candSol, minSafePe, desiredTargetPeAlt, maxAcceptablePe) + Math.Sqrt(mag2) * 0.50;
                    if (sc < bestScore)
                    {
                        bestScore = sc;
                        bestSol = candSol;
                        bestDvOrigin = dvVec;
                        curP = candP;
                        curN = candN;
                    }
                }
            }

            double prefSign = baseOk && IsFinite(bestSol.HyperbolicBTargetSign) ? bestSol.HyperbolicBTargetSign : 1.0;
            if (baseOk)
            {
                RunSignedMissDifferentialCorrector(
                    route.TargetAncestor, desiredTargetPeAlt, minSafePe, maxAcceptablePe, budget,
                    proUnit, normUnit, 0.0, 0.0, prefSign, evalTrim,
                    ref bestDvOrigin, ref bestSol, ref bestScore);
            }
            RunSignedMissDifferentialCorrector(
                route.TargetAncestor, desiredTargetPeAlt, minSafePe, maxAcceptablePe, budget,
                proUnit, normUnit, curP, curN, IsFinite(bestSol.HyperbolicBTargetSign) ? bestSol.HyperbolicBTargetSign : prefSign, evalTrim,
                ref bestDvOrigin, ref bestSol, ref bestScore);

            double finalDv = bestDvOrigin.magnitude;
            if (finalDv > budget + 0.5 ||
                (!bestSol.EntersTargetSoi && baseOk && bestSol.ClosestApproachDist > baseClosest * 0.70))
            {
                bestDvOrigin = Double2.zero;
                return false;
            }

            bestSol.BestBurnDvMs = finalDv;
            return true;
        }

        public static bool SolveDirectToSoiEjection(
            BodyTransferRoute route,
            double rPark,
            double vPark,
            double orbitDirSign,
            double rocketAngleNow,
            double worldTimeNow,
            PorkchopWindowSolution porkchopSol,
            double desiredTargetPeAlt,
            out DirectToSoiPlan plan,
            double initAccelMs2 = 0.0,
            double exhaustVelMs = 0.0)
        {
            plan = default(DirectToSoiPlan);
            if (rPark <= 1.0 || vPark <= 1.0)
                return false;
            double dirSign = orbitDirSign >= 0.0 ? 1.0 : -1.0;
            Double2 posNow = new Double2(rPark * Math.Cos(rocketAngleNow), rPark * Math.Sin(rocketAngleNow));
            Double2 velNow = new Double2(-dirSign * Math.Sin(rocketAngleNow), dirSign * Math.Cos(rocketAngleNow)) * vPark;
            return SolveDirectToSoiEjection(
                route, posNow, velNow, worldTimeNow, porkchopSol, desiredTargetPeAlt,
                out plan, initAccelMs2, exhaustVelMs);
        }

        public static bool SolveDirectToSoiEjection(
            BodyTransferRoute route,
            Double2 posNow,
            Double2 velNow,
            double worldTimeNow,
            PorkchopWindowSolution porkchopSol,
            double desiredTargetPeAlt,
            out DirectToSoiPlan plan,
            double initAccelMs2 = 0.0,
            double exhaustVelMs = 0.0,
            bool localRefineOnly = false,
            double hintBurnStartWorldTime = -1.0,
            double hintBurnDvMs = 0.0)
        {
            plan = default(DirectToSoiPlan);
            double rNow = posNow.magnitude;
            double vNow = velNow.magnitude;
            if (route.Kind != TransferRouteKind.SiblingBodies ||
                route.OriginBody == null || route.TargetAncestor == null || route.CommonParent == null ||
                !IsFinite(rNow) || rNow <= route.OriginBody.Radius || !IsFinite(vNow) || vNow <= 1.0)
            {
                return false;
            }

            double muOrigin = GetPlanetMu(route.OriginBody);
            double hRocket = posNow.x * velNow.y - posNow.y * velNow.x;
            double dirSign = Math.Abs(hRocket) > 10.0 ? (hRocket >= 0.0 ? 1.0 : -1.0) : -1.0;
            double invA = (2.0 / rNow) - (velNow.sqrMagnitude / muOrigin);
            double aPark = invA > 1e-12 ? (1.0 / invA) : rNow;
            double tParkPeriod = (aPark > 1.0 && invA > 1e-12)
                ? (2.0 * Math.PI * Math.Sqrt((aPark * aPark * aPark) / muOrigin))
                : (2.0 * Math.PI * rNow / Math.Max(1.0, vNow));
            if (!IsFinite(tParkPeriod) || tParkPeriod < 30.0)
                tParkPeriod = 2.0 * Math.PI * rNow / Math.Max(1.0, vNow);

            double omegaAvg = dirSign * ((2.0 * Math.PI) / tParkPeriod);
            double rocketAngleNow = Math.Atan2(posNow.y, posNow.x);

            double asymptoteAngle;
            double vInf;
            if (porkchopSol.Valid && porkchopSol.DepartureVInfVec.sqrMagnitude > 1.0)
            {
                asymptoteAngle = Math.Atan2(porkchopSol.DepartureVInfVec.y, porkchopSol.DepartureVInfVec.x);
                vInf = porkchopSol.DepartureVInfVec.magnitude;
            }
            else
            {
                InterplanetaryEjectionInfo fallbackEj = ComputeInterplanetaryEjection(route, posNow, velNow, worldTimeNow);
                if (!fallbackEj.Valid)
                    return false;
                asymptoteAngle = fallbackEj.AsymptoteAngleRad;
                vInf = fallbackEj.RequiredVInfMs;
            }

            double vEjBase = Math.Sqrt(vInf * vInf + (2.0 * muOrigin) / Math.Max(1.0, aPark));
            double dvBase = Math.Max(20.0, vEjBase - vNow);
            double eHyp = 1.0 + (rNow * vInf * vInf) / muOrigin;
            double beta = Math.Acos(Math.Max(-1.0, Math.Min(1.0, -1.0 / Math.Max(1.0001, eHyp))));

            double candA = WrapAngle(asymptoteAngle - dirSign * beta);
            double candB = WrapAngle(asymptoteAngle + dirSign * beta);

            double idealLowAlt = GetIdealLowCaptureAlt(route.TargetAncestor);
            double floorAlt = GetPlanetCaptureSafetyFloorAlt(route.TargetAncestor);
            double minSafePe = Math.Max(floorAlt, Math.Min(desiredTargetPeAlt * 0.80, idealLowAlt * 0.85));
            double maxAcceptablePe = GetMaxAcceptableTargetPeAlt(route.TargetAncestor, desiredTargetPeAlt);
            double tofEst = porkchopSol.Valid && porkchopSol.OptimalTimeOfFlightSec > 100.0
                ? porkchopSol.OptimalTimeOfFlightSec
                : 0.0;

            double EstimateBurnDuration(double dv)
            {
                if (initAccelMs2 <= 0.2) return 0.0;
                return exhaustVelMs > 10.0
                    ? (exhaustVelMs / initAccelMs2) * (1.0 - Math.Exp(-Math.Max(0.0, dv) / exhaustVelMs))
                    : (dv / initAccelMs2);
            }

            bool EvalAtWait(double tStartWait, double dv, out EncounterSolution enc, out Double2 posStart, out Double2 velStart)
            {
                posStart = posNow;
                velStart = velNow;
                enc = default(EncounterSolution);
                if (!IsFinite(tStartWait) || tStartWait < 0.0 || !IsFinite(dv) || dv < 1.0)
                    return false;
                if (!PropagateKepler2D(posNow, velNow, muOrigin, tStartWait, out posStart, out velStart))
                    return false;
                double tAtStart = worldTimeNow + tStartWait;
                if (initAccelMs2 > 0.2)
                {
                    return SimulateInterplanetaryFromOriginSoiFiniteBurn(
                        route, posStart, velStart, tAtStart, dv, initAccelMs2, exhaustVelMs, out enc, tofEst);
                }
                return SimulateInterplanetaryFromOriginSoi(route, posStart, velStart, tAtStart, dv, out enc, tofEst);
            }

            double MidAngleToStartWait(double thetaMid, double dv)
            {
                double tMid = ComputeTimeToAngleSec(rocketAngleNow, thetaMid, omegaAvg);
                double halfBurn = 0.5 * EstimateBurnDuration(dv);
                double tWaitStart = tMid - halfBurn;
                if (tWaitStart < 0.0)
                    tWaitStart = PositiveMod(tWaitStart, tParkPeriod);
                return tWaitStart;
            }

            double baseTheta = candA;
            double waitA = MidAngleToStartWait(candA, dvBase);
            double waitB = MidAngleToStartWait(candB, dvBase);
            bool okA = EvalAtWait(waitA, dvBase, out EncounterSolution encA, out _, out _);
            bool okB = EvalAtWait(waitB, dvBase, out EncounterSolution encB, out _, out _);
            if (okA && okB)
            {
                double scA = ScoreInterplanetaryEncounterBand(encA, minSafePe, desiredTargetPeAlt, maxAcceptablePe);
                double scB = ScoreInterplanetaryEncounterBand(encB, minSafePe, desiredTargetPeAlt, maxAcceptablePe);
                if (!encA.EntersTargetSoi && !encB.EntersTargetSoi && Math.Abs(scA - scB) < 1e6)
                {
                    double errExitA = PropagateHyperbolicExitAngle(route.OriginBody, rNow, candA, dirSign, vEjBase, out double exA)
                        ? Math.Abs(WrapAngle(exA - asymptoteAngle)) : Math.PI;
                    double errExitB = PropagateHyperbolicExitAngle(route.OriginBody, rNow, candB, dirSign, vEjBase, out double exB)
                        ? Math.Abs(WrapAngle(exB - asymptoteAngle)) : Math.PI;
                    baseTheta = errExitA <= errExitB ? candA : candB;
                }
                else
                {
                    baseTheta = scA <= scB ? candA : candB;
                }
            }
            else if (okB && !okA)
            {
                baseTheta = candB;
            }

            double bestWaitStart = MidAngleToStartWait(baseTheta, dvBase);
            double bestDv = dvBase;
            double bestScore = double.MaxValue;
            EncounterSolution bestEnc = okA ? encA : (okB ? encB : default(EncounterSolution));
            Double2 bestPosStart = posNow;
            Double2 bestVelStart = velNow;
            bool foundAny = false;

            if (localRefineOnly && hintBurnStartWorldTime >= worldTimeNow && hintBurnDvMs > 10.0)
            {
                double hintWait = Math.Max(0.0, hintBurnStartWorldTime - worldTimeNow);
                if (EvalAtWait(hintWait, hintBurnDvMs, out EncounterSolution hintEnc, out Double2 hPos, out Double2 hVel))
                {
                    foundAny = true;
                    bestWaitStart = hintWait;
                    bestDv = hintBurnDvMs;
                    bestEnc = hintEnc;
                    bestPosStart = hPos;
                    bestVelStart = hVel;
                    bestScore = ScoreInterplanetaryEncounterBand(hintEnc, minSafePe, desiredTargetPeAlt, maxAcceptablePe);
                }

                double localWaitHalf = Math.Min(25.0, tParkPeriod * 0.015);
                double localDvHalf = Math.Max(8.0, hintBurnDvMs * 0.04);
                for (int ia = 0; ia < 5; ia++)
                {
                    double fracA = (ia / 2.0) - 1.0;
                    double tStartCand = Math.Max(0.0, hintWait + fracA * localWaitHalf);
                    for (int idv = 0; idv < 5; idv++)
                    {
                        double fracD = (idv / 2.0) - 1.0;
                        double dv = Math.Max(10.0, hintBurnDvMs + fracD * localDvHalf);
                        if (!EvalAtWait(tStartCand, dv, out EncounterSolution candEnc, out Double2 pStart, out Double2 vStart))
                            continue;
                        double sc = ScoreInterplanetaryEncounterBand(candEnc, minSafePe, desiredTargetPeAlt, maxAcceptablePe);
                        if (!foundAny || sc < bestScore)
                        {
                            foundAny = true;
                            bestScore = sc;
                            bestWaitStart = tStartCand;
                            bestDv = dv;
                            bestEnc = candEnc;
                            bestPosStart = pStart;
                            bestVelStart = vStart;
                        }
                    }
                }
            }

            if (!foundAny)
            {
                const int TimeSteps = 7;
                const int DvSteps = 7;
                double baseMidWait = ComputeTimeToAngleSec(rocketAngleNow, baseTheta, omegaAvg);

                for (int ia = 0; ia < TimeSteps; ia++)
                {
                    double offFrac = -0.06 + 0.12 * (ia / (double)(TimeSteps - 1));
                    double tMidCand = PositiveMod(baseMidWait + offFrac * tParkPeriod, tParkPeriod);

                    for (int idv = 0; idv < DvSteps; idv++)
                    {
                        double scale = 0.88 + (1.18 - 0.88) * (idv / (double)(DvSteps - 1));
                        double dv = dvBase * scale;
                        double tStartCand = tMidCand - 0.5 * EstimateBurnDuration(dv);
                        if (tStartCand < 0.0) tStartCand = PositiveMod(tStartCand, tParkPeriod);

                        if (!EvalAtWait(tStartCand, dv, out EncounterSolution candEnc, out Double2 pStart, out Double2 vStart))
                            continue;

                        double sc = ScoreInterplanetaryEncounterBand(candEnc, minSafePe, desiredTargetPeAlt, maxAcceptablePe);
                        if (!foundAny || sc < bestScore)
                        {
                            foundAny = true;
                            bestScore = sc;
                            bestWaitStart = tStartCand;
                            bestDv = dv;
                            bestEnc = candEnc;
                            bestPosStart = pStart;
                            bestVelStart = vStart;
                        }
                    }
                }

                double waitHalf = tParkPeriod * 0.02;
                double dvHalf = dvBase * 0.05;
                for (int pass = 0; pass < 2 && foundAny; pass++)
                {
                    double cWait = bestWaitStart;
                    double cDv = bestDv;

                    for (int ia = 0; ia < 5; ia++)
                    {
                        double fracA = (ia / 2.0) - 1.0;
                        double tStartCand = Math.Max(0.0, cWait + fracA * waitHalf);

                        for (int idv = 0; idv < 5; idv++)
                        {
                            double fracD = (idv / 2.0) - 1.0;
                            double dv = Math.Max(10.0, cDv + fracD * dvHalf);
                            if (!EvalAtWait(tStartCand, dv, out EncounterSolution candEnc, out Double2 pStart, out Double2 vStart))
                                continue;

                            double sc = ScoreInterplanetaryEncounterBand(candEnc, minSafePe, desiredTargetPeAlt, maxAcceptablePe);
                            if (sc < bestScore)
                            {
                                bestScore = sc;
                                bestWaitStart = tStartCand;
                                bestDv = dv;
                                bestEnc = candEnc;
                                bestPosStart = pStart;
                                bestVelStart = vStart;
                            }
                        }
                    }

                    waitHalf *= 0.35;
                    dvHalf *= 0.35;
                }
            }

            if (foundAny && IsFinite(bestEnc.SignedMissMeters))
            {
                double prefSign = IsFinite(bestEnc.HyperbolicBTargetSign) ? bestEnc.HyperbolicBTargetSign : 1.0;
                double sTarget = prefSign * (Math.Max(1.0, route.TargetAncestor.Radius) + desiredTargetPeAlt);
                double peTol = Math.Max(500.0, desiredTargetPeAlt * 0.01);

                for (int nIter = 0; nIter < 10; nIter++)
                {
                    if (bestEnc.EntersTargetSoi &&
                        bestEnc.PredictedTargetPeAlt >= minSafePe &&
                        Math.Abs(bestEnc.PredictedTargetPeAlt - desiredTargetPeAlt) <= peTol)
                    {
                        break;
                    }

                    double epsT = Math.Max(0.25, Math.Min(5.0, tParkPeriod * 0.0005));
                    double epsDv = Math.Max(0.10, Math.Min(2.0, bestDv * 0.001));

                    bool okTp = EvalAtWait(bestWaitStart + epsT, bestDv, out EncounterSolution eTp, out _, out _);
                    if (okTp) okTp = IsFinite(eTp.SignedMissMeters);
                    EncounterSolution eTm = default(EncounterSolution);
                    bool okTm = bestWaitStart >= epsT && EvalAtWait(bestWaitStart - epsT, bestDv, out eTm, out _, out _);
                    if (okTm) okTm = IsFinite(eTm.SignedMissMeters);
                    bool okDp = EvalAtWait(bestWaitStart, bestDv + epsDv, out EncounterSolution eDp, out _, out _);
                    if (okDp) okDp = IsFinite(eDp.SignedMissMeters);
                    EncounterSolution eDm = default(EncounterSolution);
                    bool okDm = bestDv > epsDv + 5.0 && EvalAtWait(bestWaitStart, bestDv - epsDv, out eDm, out _, out _);
                    if (okDm) okDm = IsFinite(eDm.SignedMissMeters);

                    double dSdT = (okTp && okTm) ? ((eTp.SignedMissMeters - eTm.SignedMissMeters) / (2.0 * epsT))
                        : (okTp ? ((eTp.SignedMissMeters - bestEnc.SignedMissMeters) / epsT) : 0.0);
                    double dSdD = (okDp && okDm) ? ((eDp.SignedMissMeters - eDm.SignedMissMeters) / (2.0 * epsDv))
                        : (okDp ? ((eDp.SignedMissMeters - bestEnc.SignedMissMeters) / epsDv) : 0.0);

                    double scaleT = Math.Max(1.0, tParkPeriod * 0.01);
                    double scaleD = Math.Max(1.0, bestDv * 0.05);
                    double gT = dSdT * scaleT;
                    double gD = dSdD * scaleD;
                    double gradSq = gT * gT + gD * gD;
                    if (!IsFinite(gradSq) || gradSq < 1e-4)
                        break;

                    double errS = bestEnc.SignedMissMeters - sTarget;
                    double mult = -errS / (gradSq + gradSq * 1e-4 + 1e-6);
                    double dWait = mult * gT * scaleT;
                    double dDv = mult * gD * scaleD;

                    double maxDt = tParkPeriod * 0.04;
                    double maxDd = Math.Max(20.0, bestDv * 0.08);
                    if (Math.Abs(dWait) > maxDt) dWait = Math.Sign(dWait) * maxDt;
                    if (Math.Abs(dDv) > maxDd) dDv = Math.Sign(dDv) * maxDd;

                    bool accepted = false;
                    double alpha = 1.0;
                    for (int ls = 0; ls < 5; ls++)
                    {
                        double candWait = Math.Max(0.0, bestWaitStart + alpha * dWait);
                        double candDv = Math.Max(10.0, bestDv + alpha * dDv);
                        if (EvalAtWait(candWait, candDv, out EncounterSolution candEnc, out Double2 pStart, out Double2 vStart) &&
                            IsFinite(candEnc.SignedMissMeters))
                        {
                            double candSc = ScoreInterplanetaryEncounterBand(candEnc, minSafePe, desiredTargetPeAlt, maxAcceptablePe);
                            if (candSc < bestScore ||
                                (Math.Abs(candEnc.SignedMissMeters - sTarget) < Math.Abs(errS) * 0.96 && candSc <= bestScore + 1e4))
                            {
                                bestScore = candSc;
                                bestWaitStart = candWait;
                                bestDv = candDv;
                                bestEnc = candEnc;
                                bestPosStart = pStart;
                                bestVelStart = vStart;
                                accepted = true;
                                break;
                            }
                        }
                        alpha *= 0.5;
                    }
                    if (!accepted)
                        break;
                }
            }

            if (!foundAny && PropagateKepler2D(posNow, velNow, muOrigin, bestWaitStart, out Double2 fbPos, out Double2 fbVel))
            {
                bestPosStart = fbPos;
                bestVelStart = fbVel;
            }

            double trueAchievedVInf = vInf;
            Double2 exitPosCheck;
            Double2 exitVelCheck;
            double tExitCheck;
            bool gotExit;
            if (initAccelMs2 > 0.2)
            {
                gotExit = SimulateOriginSoiFiniteBurnAndExit(
                    route.OriginBody, bestPosStart, bestVelStart, bestDv, initAccelMs2, exhaustVelMs,
                    out exitPosCheck, out exitVelCheck, out tExitCheck);
            }
            else
            {
                double spdStart = bestVelStart.magnitude;
                Double2 dvVec = spdStart > 1.0 ? (bestVelStart / spdStart) * bestDv : Double2.zero;
                gotExit = SimulateOriginSoiExitVec(
                    route.OriginBody, bestPosStart, bestVelStart, dvVec,
                    out exitPosCheck, out exitVelCheck, out tExitCheck);
            }
            if (gotExit)
            {
                double exitEnergy = 0.5 * exitVelCheck.sqrMagnitude - muOrigin / Math.Max(1.0, exitPosCheck.magnitude);
                if (IsFinite(exitEnergy) && exitEnergy > 0.0)
                    trueAchievedVInf = Math.Sqrt(2.0 * exitEnergy);
            }

            double burnMidTime = bestWaitStart + 0.5 * EstimateBurnDuration(bestDv);
            Double2 midPos = bestPosStart;
            if (PropagateKepler2D(posNow, velNow, muOrigin, burnMidTime, out Double2 propMidPos, out _))
                midPos = propMidPos;

            plan.Valid = true;
            plan.EjectionPosAngleRad = Math.Atan2(midPos.y, midPos.x);
            plan.AsymptoteAngleRad = asymptoteAngle;
            plan.BurnDvMs = bestDv;
            plan.TargetEjectionSpeedMs = bestVelStart.magnitude + bestDv;
            plan.TimeToEjectionSec = bestWaitStart;
            plan.TimeToBurnStartSec = bestWaitStart;
            plan.OrbitDirSign = dirSign;
            plan.PredictedEncounter = bestEnc;
            plan.BurnStartWorldTime = worldTimeNow + bestWaitStart;
            plan.BurnStartPosAngleRad = Math.Atan2(bestPosStart.y, bestPosStart.x);
            plan.TargetVInfMs = trueAchievedVInf;
            return true;
        }

        public static EncounterSolution SolveInterplanetaryEjectionDv(
            BodyTransferRoute route,
            Double2 posRelOrigin,
            Double2 velRelOrigin,
            double worldTimeNow,
            double dvEjEst,
            double desiredTargetAlt)
        {
            EncounterSolution best = new EncounterSolution
            {
                EntersTargetSoi = false,
                BestBurnDvMs = dvEjEst,
                ClosestApproachDist = double.MaxValue,
                PredictedTargetPeAlt = double.MaxValue,
                TimeToSoiOrClosestSec = 0.0
            };

            if (route.TargetAncestor == null)
                return best;

            double idealLowAlt = GetIdealLowCaptureAlt(route.TargetAncestor);
            double floorAlt = GetPlanetCaptureSafetyFloorAlt(route.TargetAncestor);
            double minSafePe = Math.Max(floorAlt, idealLowAlt * 0.65);
            double lo = Math.Max(0.0, dvEjEst * 0.88);
            double hi = Math.Max(lo + 20.0, dvEjEst * 1.15);
            const int Samples = 21;

            double bestScore = double.MaxValue;
            double bestDv = dvEjEst;

            for (int i = 0; i < Samples; i++)
            {
                double dv = lo + (hi - lo) * (i / (double)(Samples - 1));
                if (!SimulateInterplanetaryFromOriginSoi(route, posRelOrigin, velRelOrigin, worldTimeNow, dv, out EncounterSolution cand))
                    continue;

                double score = ScoreInterplanetaryEncounter(cand, minSafePe, desiredTargetAlt);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = cand;
                    bestDv = dv;
                }
            }

            double stepSpan = (hi - lo) / (Samples - 1);
            double rLo = Math.Max(0.0, bestDv - stepSpan);
            double rHi = bestDv + stepSpan;
            for (int iter = 0; iter < 7; iter++)
            {
                double m1 = rLo + (rHi - rLo) * 0.382;
                double m2 = rLo + (rHi - rLo) * 0.618;
                double s1 = double.MaxValue;
                double s2 = double.MaxValue;

                if (SimulateInterplanetaryFromOriginSoi(route, posRelOrigin, velRelOrigin, worldTimeNow, m1, out EncounterSolution c1))
                {
                    s1 = ScoreInterplanetaryEncounter(c1, minSafePe, desiredTargetAlt);
                    if (s1 < bestScore) { bestScore = s1; best = c1; }
                }
                if (SimulateInterplanetaryFromOriginSoi(route, posRelOrigin, velRelOrigin, worldTimeNow, m2, out EncounterSolution c2))
                {
                    s2 = ScoreInterplanetaryEncounter(c2, minSafePe, desiredTargetAlt);
                    if (s2 < bestScore) { bestScore = s2; best = c2; }
                }

                if (s1 <= s2) rHi = m2;
                else rLo = m1;
            }

            return best;
        }

        public static bool SolveMidCourseCorrection(
            Planet commonParent,
            Planet targetBody,
            Double2 pHelio,
            Double2 vHelio,
            double worldTimeNow,
            double maxBudgetDvMs,
            double desiredTargetAlt,
            double maxDurationSec,
            out Double2 bestDvHelio,
            out EncounterSolution bestSol)
        {
            bestDvHelio = Double2.zero;
            bestSol = default(EncounterSolution);
            if (commonParent == null || targetBody == null)
                return false;

            if (!SimulateHeliocentricEncounter(commonParent, targetBody, pHelio, vHelio, worldTimeNow, Double2.zero, maxDurationSec, out bestSol))
                return false;

            double baseClosest = IsFinite(bestSol.ClosestApproachDist) ? bestSol.ClosestApproachDist : double.MaxValue;
            bool baseEntered = bestSol.EntersTargetSoi;

            double idealLowAlt = GetIdealLowCaptureAlt(targetBody);
            double floorAlt = GetPlanetCaptureSafetyFloorAlt(targetBody);
            double minSafePe = Math.Max(floorAlt, Math.Min(desiredTargetAlt * 0.80, idealLowAlt * 0.85));
            double maxAcceptablePe = GetMaxAcceptableTargetPeAlt(targetBody, desiredTargetAlt);

            if (bestSol.EntersTargetSoi && bestSol.PredictedTargetPeAlt >= minSafePe && bestSol.PredictedTargetPeAlt <= maxAcceptablePe)
                return true;

            double vMag = Math.Max(1.0, vHelio.magnitude);
            Double2 proUnit = vHelio / vMag;
            Double2 normUnit = new Double2(-proUnit.y, proUnit.x);
            double muParent = GetPlanetMu(commonParent);
            double muTarget = GetPlanetMu(targetBody);
            double soiTarg = IsFinite(targetBody.SOI) && targetBody.SOI > targetBody.Radius
                ? targetBody.SOI
                : targetBody.Radius * 12.0;

            double bestScore = ScoreInterplanetaryEncounterBand(bestSol, minSafePe, desiredTargetAlt, maxAcceptablePe);
            double seedPosP = 0.0;
            double seedPosN = 0.0;
            double seedPosScore = double.MaxValue;
            bool hasSeedPos = false;
            double seedNegP = 0.0;
            double seedNegN = 0.0;
            double seedNegScore = double.MaxValue;
            bool hasSeedNeg = false;

            int orbitDirSign = (pHelio.x * vHelio.y - pHelio.y * vHelio.x) >= 0.0 ? 1 : -1;
            double refTof = bestSol.TimeToSoiOrClosestSec;
            double tofMin = maxDurationSec < 120000.0 ? 120.0 : 300.0;
            double[] candTofs;
            if (refTof > tofMin)
            {
                candTofs = new[]
                {
                    refTof * 0.86,
                    refTof * 0.93,
                    refTof,
                    refTof * 1.07,
                    refTof * 1.14
                };
            }
            else
            {
                candTofs = new[]
                {
                    maxDurationSec * 0.25,
                    maxDurationSec * 0.35,
                    maxDurationSec * 0.45,
                    maxDurationSec * 0.55,
                    maxDurationSec * 0.65,
                    maxDurationSec * 0.78,
                    maxDurationSec * 0.90
                };
            }

            EncounterEvalDelegate evalHelio = (Double2 dvVec, out EncounterSolution candSol) =>
                SimulateHeliocentricEncounter(commonParent, targetBody, pHelio, vHelio, worldTimeNow, dvVec, maxDurationSec, out candSol);

            EncounterSolution curBestSol = bestSol;
            Double2 curBestDv = bestDvHelio;

            void TrySeedCandidate(Double2 dvCand)
            {
                double mag = dvCand.magnitude;
                if (!IsFinite(mag) || mag <= 0.05)
                    return;
                if (mag > maxBudgetDvMs)
                    dvCand = (dvCand / mag) * maxBudgetDvMs;

                if (!evalHelio(dvCand, out EncounterSolution candSol))
                    return;

                double sc = ScoreInterplanetaryEncounterBand(candSol, minSafePe, desiredTargetAlt, maxAcceptablePe) + dvCand.magnitude * 0.50;
                if (sc < bestScore)
                {
                    bestScore = sc;
                    curBestSol = candSol;
                    curBestDv = dvCand;
                }

                double pComp = Double2.Dot(dvCand, proUnit);
                double nComp = Double2.Dot(dvCand, normUnit);
                if (candSol.HyperbolicBTargetSign >= 0.0)
                {
                    if (!hasSeedPos || sc < seedPosScore)
                    {
                        hasSeedPos = true;
                        seedPosScore = sc;
                        seedPosP = pComp;
                        seedPosN = nComp;
                    }
                }
                else
                {
                    if (!hasSeedNeg || sc < seedNegScore)
                    {
                        hasSeedNeg = true;
                        seedNegScore = sc;
                        seedNegP = pComp;
                        seedNegN = nComp;
                    }
                }
            }

            double rpTarget = Math.Max(1.0, targetBody.Radius) + desiredTargetAlt;
            for (int i = 0; i < candTofs.Length; i++)
            {
                double tof = candTofs[i];
                if (tof < tofMin || tof > maxDurationSec * 1.2)
                    continue;
                if (!TryGetBodyStateAtTime(targetBody, worldTimeNow + tof, out Double2 targFuture, out Double2 targVel))
                    continue;
                if (!SolveLambert2D(pHelio, targFuture, tof, muParent, orbitDirSign, out Double2 v1Center, out Double2 v2Center))
                    continue;

                TrySeedCandidate(v1Center - vHelio);

                Double2 vInfArr = v2Center - targVel;
                double vInfMag = vInfArr.magnitude;
                if (IsFinite(vInfMag) && vInfMag > 1.0)
                {
                    double bTarget = Math.Min(soiTarg * 0.90, rpTarget * Math.Sqrt(1.0 + (2.0 * muTarget) / (rpTarget * vInfMag * vInfMag)));
                    Double2 vInfUnit = vInfArr / vInfMag;
                    Double2 nPerp = new Double2(-vInfUnit.y, vInfUnit.x);

                    if (SolveLambert2D(pHelio, targFuture + nPerp * bTarget, tof, muParent, orbitDirSign, out Double2 v1Pos, out _))
                        TrySeedCandidate(v1Pos - vHelio);
                    if (SolveLambert2D(pHelio, targFuture - nPerp * bTarget, tof, muParent, orbitDirSign, out Double2 v1Neg, out _))
                        TrySeedCandidate(v1Neg - vHelio);
                }
            }

            if (baseEntered || baseClosest < soiTarg * 6.0)
            {
                double baseSign = IsFinite(curBestSol.HyperbolicBTargetSign) ? curBestSol.HyperbolicBTargetSign : 1.0;
                RunSignedMissDifferentialCorrector(
                    targetBody, desiredTargetAlt, minSafePe, maxAcceptablePe, maxBudgetDvMs,
                    proUnit, normUnit, 0.0, 0.0, baseSign, evalHelio,
                    ref curBestDv, ref curBestSol, ref bestScore);
            }

            if (hasSeedPos)
            {
                RunSignedMissDifferentialCorrector(
                    targetBody, desiredTargetAlt, minSafePe, maxAcceptablePe, maxBudgetDvMs,
                    proUnit, normUnit, seedPosP, seedPosN, 1.0, evalHelio,
                    ref curBestDv, ref curBestSol, ref bestScore);
            }

            if (hasSeedNeg)
            {
                RunSignedMissDifferentialCorrector(
                    targetBody, desiredTargetAlt, minSafePe, maxAcceptablePe, maxBudgetDvMs,
                    proUnit, normUnit, seedNegP, seedNegN, -1.0, evalHelio,
                    ref curBestDv, ref curBestSol, ref bestScore);
            }

            bestSol = curBestSol;
            bestDvHelio = curBestDv;

            if (!bestSol.EntersTargetSoi && !baseEntered && bestSol.ClosestApproachDist >= baseClosest * 0.99)
            {
                bestDvHelio = Double2.zero;
                bestSol.BestBurnDvMs = 0.0;
                return false;
            }

            bestSol.BestBurnDvMs = bestDvHelio.magnitude;
            return true;
        }

        static bool IsBurnProbeImprovement(
            Planet targetBody,
            EncounterSolution zeroEnc,
            EncounterSolution probeEnc,
            double desiredTargetPeAlt)
        {
            double idealLowAlt = GetIdealLowCaptureAlt(targetBody);
            double floorAlt = GetPlanetCaptureSafetyFloorAlt(targetBody);
            double minSafePe = Math.Max(floorAlt, Math.Min(desiredTargetPeAlt * 0.80, idealLowAlt * 0.85));
            double maxAcceptablePe = GetMaxAcceptableTargetPeAlt(targetBody, desiredTargetPeAlt);

            double zeroScore = ScoreInterplanetaryEncounterBand(zeroEnc, minSafePe, desiredTargetPeAlt, maxAcceptablePe);
            double probeScore = ScoreInterplanetaryEncounterBand(probeEnc, minSafePe, desiredTargetPeAlt, maxAcceptablePe);
            return probeScore < zeroScore;
        }

        public static bool VerifyOriginSoiBurnProbe(
            BodyTransferRoute route,
            Double2 posRelOrigin,
            Double2 velRelOrigin,
            double worldTimeNow,
            Double2 liveNoseUnit,
            double plannedDvMag,
            double desiredTargetPeAlt,
            double tofEstimateSec,
            out EncounterSolution zeroEnc,
            out EncounterSolution probeEnc)
        {
            zeroEnc = default(EncounterSolution);
            probeEnc = default(EncounterSolution);
            double mag = liveNoseUnit.magnitude;
            if (!IsFinite(mag) || mag < 1e-9 || route.TargetAncestor == null)
                return false;

            double probeMag = Math.Max(0.05, plannedDvMag);
            Double2 probeDv = (liveNoseUnit / mag) * probeMag;

            if (!SimulateInterplanetaryFromOriginSoiVec(route, posRelOrigin, velRelOrigin, worldTimeNow, Double2.zero, out zeroEnc, tofEstimateSec))
                return false;
            if (!SimulateInterplanetaryFromOriginSoiVec(route, posRelOrigin, velRelOrigin, worldTimeNow, probeDv, out probeEnc, tofEstimateSec))
                return false;

            return IsBurnProbeImprovement(route.TargetAncestor, zeroEnc, probeEnc, desiredTargetPeAlt);
        }

        public static bool VerifyHelioBurnProbe(
            Planet commonParent,
            Planet targetBody,
            Double2 pHelio,
            Double2 vHelio,
            double worldTimeNow,
            Double2 liveNoseUnit,
            double plannedDvMag,
            double desiredTargetPeAlt,
            double maxDurationSec,
            out EncounterSolution zeroEnc,
            out EncounterSolution probeEnc)
        {
            zeroEnc = default(EncounterSolution);
            probeEnc = default(EncounterSolution);
            double mag = liveNoseUnit.magnitude;
            if (!IsFinite(mag) || mag < 1e-9 || commonParent == null || targetBody == null)
                return false;

            double probeMag = Math.Max(0.05, plannedDvMag);
            Double2 probeDv = (liveNoseUnit / mag) * probeMag;

            if (!SimulateHeliocentricEncounter(commonParent, targetBody, pHelio, vHelio, worldTimeNow, Double2.zero, maxDurationSec, out zeroEnc))
                return false;
            if (!SimulateHeliocentricEncounter(commonParent, targetBody, pHelio, vHelio, worldTimeNow, probeDv, maxDurationSec, out probeEnc))
                return false;

            return IsBurnProbeImprovement(targetBody, zeroEnc, probeEnc, desiredTargetPeAlt);
        }

        public static bool SimulateParentToMoonEncounter(
            Planet origin,
            Planet targetMoon,
            Double2 startPos,
            Double2 startVel,
            double worldTimeNow,
            double burnDv,
            out EncounterSolution sol)
        {
            sol = new EncounterSolution
            {
                EntersTargetSoi = false,
                BestBurnDvMs = burnDv,
                ClosestApproachDist = double.MaxValue,
                PredictedTargetPeAlt = double.MaxValue,
                TimeToSoiOrClosestSec = 0.0,
                SignedMissMeters = double.MaxValue,
                SignedPeRadiusMeters = double.MaxValue,
                HyperbolicBTargetSign = 1.0
            };

            if (origin == null || targetMoon == null || !TryGetBodyStateAtTime(targetMoon, worldTimeNow, out Double2 m0, out _))
                return false;

            double muOrigin = GetPlanetMu(origin);
            double r2 = m0.magnitude;
            double r1 = startPos.magnitude;
            double aTrans = 0.5 * (Math.Max(1.0, r1) + Math.Max(1.0, r2));
            double tMax = Math.Max(3600.0, 1.65 * Math.PI * Math.Sqrt((aTrans * aTrans * aTrans) / muOrigin));

            double spd0 = startVel.magnitude;
            Double2 v0 = spd0 > 1.0 ? (startVel + (startVel / spd0) * burnDv) : startVel;
            bool ok = SimulateAnalyticalTwoBodyEncounter(
                origin, targetMoon, startPos, v0, worldTimeNow, tMax, 200, out sol);
            sol.BestBurnDvMs = burnDv;
            return ok;
        }

        public static EncounterSolution SolveParentToMoonBurnDv(
            Planet origin,
            Planet targetMoon,
            Double2 startPos,
            Double2 startVel,
            double worldTimeNow,
            double estDv,
            double desiredMoonPeAlt)
        {
            EncounterSolution best = new EncounterSolution
            {
                EntersTargetSoi = false,
                BestBurnDvMs = estDv,
                ClosestApproachDist = double.MaxValue,
                PredictedTargetPeAlt = double.MaxValue,
                TimeToSoiOrClosestSec = 0.0
            };

            if (origin == null || targetMoon == null)
                return best;

            double idealLowAlt = GetIdealLowCaptureAlt(targetMoon);
            double floorAlt = GetPlanetCaptureSafetyFloorAlt(targetMoon);
            double minSafePe = Math.Max(floorAlt, idealLowAlt * 0.65);
            double lo = Math.Max(0.0, estDv * 0.80);
            double hi = Math.Max(lo + 20.0, estDv * 1.30);
            const int Samples = 25;

            double bestScore = double.MaxValue;
            double bestDv = estDv;

            for (int i = 0; i < Samples; i++)
            {
                double dv = lo + (hi - lo) * (i / (double)(Samples - 1));
                if (!SimulateParentToMoonEncounter(origin, targetMoon, startPos, startVel, worldTimeNow, dv, out EncounterSolution cand))
                    continue;

                double score = ScoreInterplanetaryEncounter(cand, minSafePe, desiredMoonPeAlt);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = cand;
                    bestDv = dv;
                }
            }

            double stepSpan = (hi - lo) / (Samples - 1);
            double rLo = Math.Max(0.0, bestDv - stepSpan);
            double rHi = bestDv + stepSpan;
            for (int iter = 0; iter < 8; iter++)
            {
                double m1 = rLo + (rHi - rLo) * 0.382;
                double m2 = rLo + (rHi - rLo) * 0.618;
                double s1 = double.MaxValue;
                double s2 = double.MaxValue;

                if (SimulateParentToMoonEncounter(origin, targetMoon, startPos, startVel, worldTimeNow, m1, out EncounterSolution c1))
                {
                    s1 = ScoreInterplanetaryEncounter(c1, minSafePe, desiredMoonPeAlt);
                    if (s1 < bestScore) { bestScore = s1; best = c1; }
                }
                if (SimulateParentToMoonEncounter(origin, targetMoon, startPos, startVel, worldTimeNow, m2, out EncounterSolution c2))
                {
                    s2 = ScoreInterplanetaryEncounter(c2, minSafePe, desiredMoonPeAlt);
                    if (s2 < bestScore) { bestScore = s2; best = c2; }
                }

                if (s1 <= s2) rHi = m2;
                else rLo = m1;
            }

            return best;
        }

        public static bool SimulateMoonToParentEscape(
            Planet moon,
            Planet parent,
            Double2 startPos,
            Double2 startVel,
            double worldTimeNow,
            double burnDv,
            out bool exitsSoi,
            out double predictedParentPeAlt,
            out double timeToSoiExitSec)
        {
            exitsSoi = false;
            predictedParentPeAlt = double.MaxValue;
            timeToSoiExitSec = 0.0;

            if (moon == null || parent == null)
                return false;

            double muParent = GetPlanetMu(parent);
            double spd0 = startVel.magnitude;
            Double2 burnVec = spd0 > 1.0 ? (startVel / spd0) * burnDv : Double2.zero;

            if (!SimulateOriginSoiExitVec(moon, startPos, startVel, burnVec, out Double2 exitPos, out Double2 exitVel, out double tExit))
                return false;
            if (!IsFinite(tExit) || tExit > 90000.0)
                return false;

            if (!TryGetBodyStateAtTime(moon, worldTimeNow + tExit, out Double2 mPos, out Double2 mVel))
                return false;

            Double2 parentPos = mPos + exitPos;
            Double2 parentVel = mVel + exitVel;
            ComputeTimeToPeriapsis(parentPos, parentVel, muParent, out _, out double peR, out _, out _);
            exitsSoi = true;
            predictedParentPeAlt = peR - parent.Radius;
            timeToSoiExitSec = tExit;
            return true;
        }
    }
}
