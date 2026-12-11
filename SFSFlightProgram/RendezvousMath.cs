using System;
using System.Collections.Generic;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.World;
using SFS.World.Maps;
using SFS.WorldBase;
using UnityEngine;

namespace SFSFlightProgram
{
    public struct DockingPortInfo
    {
        public Rocket Rocket;
        public DockingPortModule PortModule;
        public Part Part;
        public bool IsOccupied;
        public bool IsValid;
        public Vector2 WorldPosUnity;
        public Vector2 OutwardNormalUnity;
        public Double2 GlobalPos;
        public Double2 GlobalVel;
        public string PortLabel;
    }

    public enum PortPickResult
    {
        Success,
        MissedNothing,
        NotADockingPort,
        PortOccupied,
        WrongRocket
    }

    public struct RendezvousWindowPlan
    {
        public bool Valid;
        public bool NeedsPhasingOrbit;
        public double PhasingTargetAltM;
        public double PhasingDvMs;
        public double TransferDvMs;
        public double TransferTimeSec;
        public double TimeToWindowSec;
        public double CurrentPhaseRad;
        public double IdealPhaseRad;
        public double PhaseErrorRad;
        public double SelfPeriodSec;
        public double TargetPeriodSec;
        public int OrbitDirSign;
    }

    public struct SavedPortSignature
    {
        public bool IsValid;
        public int PartIndex;
        public int ModuleIndex;
        public Vector2 LocalPos;
        public Vector2 LocalNormal;
        public string PortLabel;
    }

    public struct ShipPortFootprint
    {
        public float LengthAheadOfPort;
        public float LengthBehindPort;
        public float HalfWidthLeft;
        public float HalfWidthRight;
        public float MaxHalfWidth;
        public float BoundingRadius;
    }

    public struct DockingBayPlan
    {
        public bool IsValid;
        public bool IsRecessedBay;
        public float FrontClearAxial;
        public float PocketAxial;
        public Vector2 PocketPos;
        public Vector2 BayGatePos;
        public Vector2 SideSlideDir;
        public Vector2 DesiredPortNormal;
        public float PocketWidthEstimate;
    }

    public static class RendezvousMath
    {
        static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        static bool IsFinite(Vector2 v) => IsFinite(v.x) && IsFinite(v.y);
        static bool IsFinite(Double2 v) => IsFinite(v.x) && IsFinite(v.y);

        public static Vector2 Rotate2D(Vector2 v, float radians)
        {
            float c = Mathf.Cos(radians);
            float s = Mathf.Sin(radians);
            return new Vector2(c * v.x - s * v.y, s * v.x + c * v.y);
        }

        static string CleanVesselLabel(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string cleaned = raw.Replace("(Clone)", "").Trim();
            if (string.Equals(cleaned, "Rocket", StringComparison.OrdinalIgnoreCase))
                return "";
            return cleaned;
        }

        public static string GetRocketDisplayName(Rocket rocket, string fallback = "Vessel")
        {
            if (rocket == null) return fallback;

            string rn = CleanVesselLabel(rocket.rocketName);
            if (!string.IsNullOrEmpty(rn)) return rn;

            try
            {
                FlightComputer fc = FlightComputerManager.GetComputerForRocket(rocket);
                string prog = fc != null ? CleanVesselLabel(fc.LinkedProgramName) : "";
                if (!string.IsNullOrEmpty(prog)) return prog;
            }
            catch { }

            string objName = CleanVesselLabel(rocket.name);
            if (!string.IsNullOrEmpty(objName)) return objName;

            return string.IsNullOrEmpty(fallback) ? "Vessel" : fallback;
        }

        public static bool IsRocketLoadedInPhysics(Rocket rocket)
        {
            return rocket != null &&
                   rocket.physics != null &&
                   rocket.physics.PhysicsMode &&
                   rocket.rb2d != null &&
                   rocket.partHolder != null &&
                   rocket.partHolder.transform != null &&
                   WorldView.main != null;
        }

        public static bool IsRocketLoadedAndRendered(Rocket rocket)
        {
            if (rocket == null || rocket.physics == null || rocket.physics.loader == null)
                return false;
            return rocket.physics.loader.Loaded &&
                   rocket.physics.PhysicsMode &&
                   rocket.rb2d != null &&
                   rocket.partHolder != null &&
                   rocket.partHolder.gameObject != null &&
                   rocket.partHolder.gameObject.activeInHierarchy &&
                   WorldView.main != null;
        }

        public static bool TryGetRocketVisualCenterUnity(Rocket rocket, out Vector2 centerUnity)
        {
            centerUnity = Vector2.zero;
            if (!IsRocketLoadedAndRendered(rocket))
                return false;

            try
            {
                Vector2 com = rocket.rb2d.worldCenterOfMass;
                if (IsFinite(com))
                {
                    centerUnity = com;
                    return true;
                }
            }
            catch { }

            try
            {
                if (rocket.location != null && WorldView.main != null)
                {
                    Vector2 fallback = WorldView.ToLocalPosition(rocket.location.Value.position);
                    if (IsFinite(fallback))
                    {
                        centerUnity = fallback;
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        public static bool TryGetHoveredFreePort(Vector2 screenPos, Rocket focusRocket, out DockingPortInfo hoveredPort)
        {
            hoveredPort = default(DockingPortInfo);
            if (!IsRocketLoadedAndRendered(focusRocket))
                return false;

            if (!TryScreenToWorld2D(screenPos, out Vector2 worldPt, out float viewSpan))
                return false;

            float partRayThreshold = Mathf.Clamp(viewSpan * 0.012f, 0.2f, 1.5f);
            float nearPortSnapRadius = Mathf.Clamp(viewSpan * 0.022f, 0.7f, 2.5f);
            float pickRadius = Mathf.Clamp(viewSpan * 0.035f, 0.8f, 12.0f);

            DockingPortModule candidate = null;
            try
            {
                Part[] parts = focusRocket.partHolder.GetArray();
                if (parts != null && parts.Length > 0 &&
                    Part_Utility.RaycastParts(parts, worldPt, partRayThreshold, out PartHit hit) &&
                    hit.part != null)
                {
                    DockingPortModule[] mods = hit.part.GetModules<DockingPortModule>();
                    if (mods != null && mods.Length > 0 && !IsPortOccupied(mods[0]))
                    {
                        candidate = mods[0];
                    }
                    else
                    {
                        DockingPortModule near = FindClosestPortOnRocket(focusRocket, worldPt, nearPortSnapRadius);
                        if (near != null && !IsPortOccupied(near))
                            candidate = near;
                    }
                }
            }
            catch { candidate = null; }

            if (candidate == null)
            {
                List<DockingPortInfo> free = GetUnoccupiedPorts(focusRocket);
                float bestD = pickRadius;
                for (int i = 0; i < free.Count; i++)
                {
                    float d = Vector2.Distance(worldPt, free[i].WorldPosUnity);
                    if (d <= bestD)
                    {
                        bestD = d;
                        hoveredPort = free[i];
                    }
                }
                return hoveredPort.IsValid;
            }

            if (TryGetPortInfo(focusRocket, candidate, out hoveredPort) && hoveredPort.IsValid && !hoveredPort.IsOccupied)
            {
                List<DockingPortInfo> free = GetUnoccupiedPorts(focusRocket);
                for (int i = 0; i < free.Count; i++)
                {
                    if (free[i].PortModule == candidate)
                    {
                        hoveredPort.PortLabel = free[i].PortLabel;
                        break;
                    }
                }
                return true;
            }

            hoveredPort = default(DockingPortInfo);
            return false;
        }

        public static bool TryGetRocketGlobalKinematics(
            Rocket rocket,
            out Planet planet,
            out Double2 pos,
            out Double2 vel,
            out bool isLoaded)
        {
            planet = null;
            pos = Double2.zero;
            vel = Double2.zero;
            isLoaded = false;

            if (rocket == null || object.ReferenceEquals(rocket.location, null))
                return false;

            try
            {
                Location loc = rocket.location.Value;
                planet = loc.planet;
                isLoaded = IsRocketLoadedInPhysics(rocket) &&
                           (WorldTime.main == null || WorldTime.main.realtimePhysics.Value);

                if (isLoaded)
                {
                    pos = WorldView.ToGlobalPosition(rocket.rb2d.worldCenterOfMass);
                    vel = WorldView.ToGlobalVelocity(rocket.rb2d.linearVelocity);
                }
                else
                {
                    pos = loc.position;
                    vel = loc.velocity;
                }

                return planet != null && IsFinite(pos) && IsFinite(vel);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsPortOccupied(DockingPortModule port)
        {
            if (port == null) return true;
            try
            {
                return !object.ReferenceEquals(port.isOccupied, null) && port.isOccupied.Value;
            }
            catch
            {
                return true;
            }
        }

        static Vector2 ComputePortLocalNormalInPartHolder(DockingPortModule port, Part part, Rocket rocket)
        {
            if (part != null && part.orientation != null && !object.ReferenceEquals(part.orientation.orientation, null))
            {
                try
                {
                    Vector2 oriented = Vector2.up * part.orientation.orientation.Value;
                    if (IsFinite(oriented) && oriented.sqrMagnitude > 1e-4f)
                        return oriented.normalized;
                }
                catch { }
            }

            if (port != null && port.transform != null && rocket != null && rocket.partHolder != null && rocket.partHolder.transform != null)
            {
                try
                {
                    Vector3 worldUp = port.transform.TransformVector(Vector3.up);
                    Vector3 local = rocket.partHolder.transform.InverseTransformVector(worldUp);
                    Vector2 v = new Vector2(local.x, local.y);
                    if (IsFinite(v) && v.sqrMagnitude > 1e-4f)
                        return v.normalized;
                }
                catch { }
            }

            return Vector2.up;
        }

        static string ClassifyPortLabel(Vector2 localNormalInRocket)
        {
            float dotUp = localNormalInRocket.y;
            float dotRight = localNormalInRocket.x;
            if (dotUp > 0.7f) return "Nose Port";
            if (dotUp < -0.7f) return "Tail Port";
            if (dotRight > 0.7f) return "Side-R Port";
            if (dotRight < -0.7f) return "Side-L Port";
            return "Angled Port";
        }

        public static bool TryGetPortInfo(Rocket rocket, DockingPortModule port, out DockingPortInfo info)
        {
            info = default(DockingPortInfo);
            if (rocket == null || port == null || port.transform == null)
                return false;

            if (port.Rocket != null && port.Rocket != rocket)
                return false;

            Part part = null;
            try { part = port.GetComponentInParent<Part>(); } catch { part = null; }

            bool occupied = IsPortOccupied(port);
            bool loaded = IsRocketLoadedInPhysics(rocket);

            Vector2 localNormalInRocket = ComputePortLocalNormalInPartHolder(port, part, rocket);
            Vector2 worldPosUnity = Vector2.zero;
            Vector2 outwardNormal = Vector2.up;
            Double2 globalPos = Double2.zero;
            Double2 globalVel = Double2.zero;

            if (loaded)
            {
                Vector3 pos3 = port.transform.position;
                worldPosUnity = new Vector2(pos3.x, pos3.y);

                Vector2 solvedNormal = Vector2.zero;
                if (rocket.partHolder != null && rocket.partHolder.transform != null)
                {
                    Vector3 rotVec = rocket.partHolder.transform.rotation * new Vector3(localNormalInRocket.x, localNormalInRocket.y, 0f);
                    solvedNormal = new Vector2(rotVec.x, rotVec.y);
                }
                if (!IsFinite(solvedNormal) || solvedNormal.sqrMagnitude < 1e-4f)
                {
                    Vector3 tUp = port.transform.TransformVector(Vector3.up);
                    solvedNormal = new Vector2(tUp.x, tUp.y);
                }

                outwardNormal = (IsFinite(solvedNormal) && solvedNormal.sqrMagnitude > 1e-4f)
                    ? solvedNormal.normalized
                    : Vector2.up;

                if (WorldView.main != null && IsFinite(worldPosUnity))
                {
                    globalPos = WorldView.ToGlobalPosition(worldPosUnity);
                    Vector2 rFromCom = worldPosUnity - rocket.rb2d.worldCenterOfMass;
                    float omegaRad = rocket.rb2d.angularVelocity * Mathf.Deg2Rad;
                    Vector2 portVelUnity = rocket.rb2d.linearVelocity + new Vector2(-omegaRad * rFromCom.y, omegaRad * rFromCom.x);
                    globalVel = WorldView.ToGlobalVelocity(portVelUnity);
                }
            }
            else
            {
                if (!TryGetRocketGlobalKinematics(rocket, out _, out globalPos, out globalVel, out _))
                    return false;

                if (WorldView.main != null)
                    worldPosUnity = WorldView.ToLocalPosition(globalPos);

                float rotRad = 0f;
                try
                {
                    if (rocket.partHolder != null && rocket.partHolder.transform != null)
                        rotRad = rocket.partHolder.transform.eulerAngles.z * Mathf.Deg2Rad;
                }
                catch { rotRad = 0f; }

                outwardNormal = Rotate2D(localNormalInRocket, rotRad).normalized;
                if (!IsFinite(outwardNormal) || outwardNormal.sqrMagnitude < 1e-4f)
                    outwardNormal = Vector2.up;
            }

            info = new DockingPortInfo
            {
                Rocket = rocket,
                PortModule = port,
                Part = part,
                IsOccupied = occupied,
                IsValid = true,
                WorldPosUnity = worldPosUnity,
                OutwardNormalUnity = outwardNormal,
                GlobalPos = globalPos,
                GlobalVel = globalVel,
                PortLabel = ClassifyPortLabel(localNormalInRocket)
            };
            return true;
        }

        public static List<DockingPortInfo> GetUnoccupiedPorts(Rocket rocket)
        {
            List<DockingPortInfo> list = new List<DockingPortInfo>(4);
            if (rocket == null || rocket.partHolder == null)
                return list;

            DockingPortModule[] ports = null;
            try { ports = rocket.partHolder.GetModules<DockingPortModule>(); }
            catch { ports = null; }

            if (ports == null || ports.Length == 0)
                return list;

            Dictionary<string, int> labelCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < ports.Length; i++)
            {
                DockingPortModule p = ports[i];
                if (p == null || IsPortOccupied(p))
                    continue;
                if (TryGetPortInfo(rocket, p, out DockingPortInfo info) && info.IsValid)
                {
                    labelCounts.TryGetValue(info.PortLabel, out int cnt);
                    labelCounts[info.PortLabel] = cnt + 1;
                    list.Add(info);
                }
            }

            if (list.Count > 1)
            {
                Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < list.Count; i++)
                {
                    DockingPortInfo item = list[i];
                    if (labelCounts.TryGetValue(item.PortLabel, out int total) && total > 1)
                    {
                        seen.TryGetValue(item.PortLabel, out int idx);
                        idx++;
                        seen[item.PortLabel] = idx;
                        item.PortLabel = $"{item.PortLabel} #{idx}";
                        list[i] = item;
                    }
                }
            }

            return list;
        }

        public static DockingPortInfo? SelectBestDefaultPort(List<DockingPortInfo> ports)
        {
            if (ports == null || ports.Count == 0)
                return null;

            for (int i = 0; i < ports.Count; i++)
            {
                if (ports[i].PortLabel.StartsWith("Nose", StringComparison.Ordinal))
                    return ports[i];
            }
            return ports[0];
        }

        public static SavedPortSignature CapturePortSignature(Rocket rocket, DockingPortModule port)
        {
            SavedPortSignature sig = default(SavedPortSignature);
            if (rocket == null || port == null || rocket.partHolder == null)
                return sig;

            Part part = null;
            try { part = port.GetComponentInParent<Part>(); } catch { part = null; }

            int partIdx = -1;
            try
            {
                if (part != null && rocket.partHolder.parts != null)
                    partIdx = rocket.partHolder.parts.IndexOf(part);
            }
            catch { partIdx = -1; }

            int modIdx = -1;
            try
            {
                DockingPortModule[] mods = rocket.partHolder.GetModules<DockingPortModule>();
                if (mods != null)
                {
                    for (int i = 0; i < mods.Length; i++)
                    {
                        if (mods[i] == port)
                        {
                            modIdx = i;
                            break;
                        }
                    }
                }
            }
            catch { modIdx = -1; }

            Vector2 localPos = Vector2.zero;
            try
            {
                if (rocket.partHolder.transform != null && port.transform != null)
                {
                    Vector3 lp = rocket.partHolder.transform.InverseTransformPoint(port.transform.position);
                    localPos = new Vector2(lp.x, lp.y);
                }
            }
            catch { localPos = Vector2.zero; }

            Vector2 localNormal = ComputePortLocalNormalInPartHolder(port, part, rocket);
            string label = ClassifyPortLabel(localNormal);
            try
            {
                List<DockingPortInfo> free = GetUnoccupiedPorts(rocket);
                for (int i = 0; i < free.Count; i++)
                {
                    if (free[i].PortModule == port && !string.IsNullOrEmpty(free[i].PortLabel))
                    {
                        label = free[i].PortLabel;
                        break;
                    }
                }
            }
            catch { }

            sig.IsValid = true;
            sig.PartIndex = partIdx;
            sig.ModuleIndex = modIdx;
            sig.LocalPos = localPos;
            sig.LocalNormal = localNormal;
            sig.PortLabel = label;
            return sig;
        }

        public static DockingPortInfo? ResolvePortFromSignature(Rocket rocket, SavedPortSignature sig)
        {
            if (rocket == null || rocket.partHolder == null || !sig.IsValid)
                return null;

            List<DockingPortInfo> free = GetUnoccupiedPorts(rocket);
            if (free.Count == 0)
                return null;

            Transform holderTf = rocket.partHolder.transform;

            if (sig.ModuleIndex >= 0)
            {
                try
                {
                    DockingPortModule[] mods = rocket.partHolder.GetModules<DockingPortModule>();
                    if (mods != null && sig.ModuleIndex < mods.Length && mods[sig.ModuleIndex] != null)
                    {
                        DockingPortModule mod = mods[sig.ModuleIndex];
                        for (int i = 0; i < free.Count; i++)
                        {
                            if (free[i].PortModule != mod) continue;
                            Vector2 lp = holderTf != null && mod.transform != null
                                ? (Vector2)holderTf.InverseTransformPoint(mod.transform.position)
                                : sig.LocalPos;
                            Vector2 ln = ComputePortLocalNormalInPartHolder(mod, free[i].Part, rocket);
                            if (Vector2.Distance(lp, sig.LocalPos) <= 2.5f && Vector2.Dot(ln, sig.LocalNormal) >= 0.7f)
                                return free[i];
                        }
                    }
                }
                catch { }
            }

            if (sig.PartIndex >= 0 && rocket.partHolder.parts != null && sig.PartIndex < rocket.partHolder.parts.Count)
            {
                try
                {
                    Part targetPart = rocket.partHolder.parts[sig.PartIndex];
                    if (targetPart != null)
                    {
                        DockingPortInfo? bestPartMatch = null;
                        float bestDot = 0.7f;
                        for (int i = 0; i < free.Count; i++)
                        {
                            if (free[i].Part != targetPart) continue;
                            Vector2 ln = ComputePortLocalNormalInPartHolder(free[i].PortModule, free[i].Part, rocket);
                            float dot = Vector2.Dot(ln, sig.LocalNormal);
                            if (dot >= bestDot)
                            {
                                bestDot = dot;
                                bestPartMatch = free[i];
                            }
                        }
                        if (bestPartMatch.HasValue)
                            return bestPartMatch;
                    }
                }
                catch { }
            }

            DockingPortInfo? best = null;
            float bestScore = float.MaxValue;
            for (int i = 0; i < free.Count; i++)
            {
                DockingPortInfo cand = free[i];
                if (cand.PortModule == null || cand.PortModule.transform == null) continue;
                Vector2 lp = holderTf != null
                    ? (Vector2)holderTf.InverseTransformPoint(cand.PortModule.transform.position)
                    : Vector2.zero;
                Vector2 ln = ComputePortLocalNormalInPartHolder(cand.PortModule, cand.Part, rocket);
                float posDist = holderTf != null ? Vector2.Distance(lp, sig.LocalPos) : 0f;
                float dot = Vector2.Dot(ln, sig.LocalNormal);
                if (dot < 0.7f || (holderTf != null && posDist > 4.0f))
                    continue;
                float score = posDist + (1f - dot) * 5f;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = cand;
                }
            }
            if (best.HasValue)
                return best;

            if (!string.IsNullOrEmpty(sig.PortLabel))
            {
                for (int i = 0; i < free.Count; i++)
                {
                    if (string.Equals(free[i].PortLabel, sig.PortLabel, StringComparison.Ordinal))
                        return free[i];
                }
            }

            return null;
        }

        public static List<Rocket> GetSamePlanetRocketsWithFreePorts(Rocket selfRocket)
        {
            List<Rocket> results = new List<Rocket>();
            if (selfRocket == null || GameManager.main == null || GameManager.main.rockets == null)
                return results;

            if (!TryGetRocketGlobalKinematics(selfRocket, out Planet selfPlanet, out Double2 selfPos, out _, out _))
                return results;

            List<Rocket> all = GameManager.main.rockets;
            List<KeyValuePair<double, Rocket>> sortable = new List<KeyValuePair<double, Rocket>>(all.Count);

            for (int i = 0; i < all.Count; i++)
            {
                Rocket r = all[i];
                if (r == null || r == selfRocket)
                    continue;

                if (!TryGetRocketGlobalKinematics(r, out Planet rPlanet, out Double2 rPos, out _, out _))
                    continue;
                if (rPlanet != selfPlanet)
                    continue;

                List<DockingPortInfo> freePorts = GetUnoccupiedPorts(r);
                if (freePorts.Count == 0)
                    continue;

                double dist = (rPos - selfPos).magnitude;
                sortable.Add(new KeyValuePair<double, Rocket>(dist, r));
            }

            sortable.Sort((a, b) => a.Key.CompareTo(b.Key));
            for (int i = 0; i < sortable.Count; i++)
                results.Add(sortable[i].Value);

            return results;
        }

        public static float EstimateRocketBoundingRadius(Rocket rocket)
        {
            if (rocket == null) return 6.0f;

            float radius = 4.0f;
            try
            {
                float sfsRadius = rocket.GetSizeRadius();
                if (IsFinite(sfsRadius) && sfsRadius > radius)
                    radius = sfsRadius;
            }
            catch { }

            if (IsRocketLoadedInPhysics(rocket) && rocket.rb2d != null)
            {
                try
                {
                    Vector2 com = rocket.rb2d.worldCenterOfMass;
                    Collider2D[] cols = rocket.partHolder.GetComponentsInChildren<Collider2D>(false);
                    if (cols != null)
                    {
                        float maxExtent = radius;
                        for (int i = 0; i < cols.Length; i++)
                        {
                            Collider2D c = cols[i];
                            if (c == null || !c.enabled || !c.gameObject.activeInHierarchy || c.isTrigger)
                                continue;
                            Bounds b = c.bounds;
                            Vector2[] corners =
                            {
                                new Vector2(b.min.x, b.min.y),
                                new Vector2(b.max.x, b.min.y),
                                new Vector2(b.min.x, b.max.y),
                                new Vector2(b.max.x, b.max.y)
                            };
                            for (int k = 0; k < 4; k++)
                            {
                                float d = Vector2.Distance(com, corners[k]);
                                if (IsFinite(d) && d > maxExtent)
                                    maxExtent = d;
                            }
                        }
                        radius = Mathf.Max(radius, maxExtent);
                    }
                }
                catch { }
            }

            return Mathf.Clamp(radius, 4.0f, 250.0f);
        }

        public static bool TryScreenToWorld2D(Vector2 screenPos, out Vector2 worldPt, out float viewSpan)
        {
            worldPt = Vector2.zero;
            viewSpan = 20f;

            Camera cam = null;
            try
            {
                if (WorldView.main != null && WorldView.main.worldCamera != null)
                    cam = WorldView.main.worldCamera.camera;
            }
            catch { cam = null; }

            if (cam == null)
                cam = Camera.main;
            if (cam == null)
                return false;

            try
            {
                float zDepth = cam.orthographic ? 0f : Mathf.Max(0.1f, -cam.transform.position.z);
                Vector3 sp = new Vector3(screenPos.x, screenPos.y, zDepth);
                Vector3 wp = cam.ScreenToWorldPoint(sp);
                worldPt = new Vector2(wp.x, wp.y);

                if (WorldView.main != null && WorldView.main.worldCamera != null &&
                    !object.ReferenceEquals(WorldView.main.worldCamera.distance, null))
                {
                    viewSpan = Mathf.Max(1f, WorldView.main.worldCamera.distance.Value);
                }
                else
                {
                    viewSpan = cam.orthographic ? Mathf.Max(1f, cam.orthographicSize * 2f) : zDepth;
                }

                return IsFinite(worldPt);
            }
            catch
            {
                return false;
            }
        }

        static PortPickResult EvaluatePickedPort(
            DockingPortModule port,
            Rocket owner,
            Rocket selfRocket,
            bool pickOwnRocket,
            out DockingPortInfo pickedPort,
            out string feedbackMsg)
        {
            pickedPort = default(DockingPortInfo);
            if (port == null || owner == null)
            {
                feedbackMsg = Localization.T(
                    "Pilih docking port yang kosong",
                    "Select an empty docking port");
                return PortPickResult.NotADockingPort;
            }

            if (pickOwnRocket && owner != selfRocket)
            {
                feedbackMsg = Localization.T(
                    "Pilih port pada roket aktif",
                    "Select port on active vessel");
                return PortPickResult.WrongRocket;
            }

            if (!pickOwnRocket && owner == selfRocket)
            {
                feedbackMsg = Localization.T(
                    "Pilih port pada roket target",
                    "Select port on target vessel");
                return PortPickResult.WrongRocket;
            }

            if (IsPortOccupied(port))
            {
                feedbackMsg = Localization.T(
                    "Docking port sudah terpakai",
                    "Docking port occupied");
                return PortPickResult.PortOccupied;
            }

            if (!TryGetPortInfo(owner, port, out pickedPort) || !pickedPort.IsValid)
            {
                feedbackMsg = Localization.T(
                    "Pilih docking port yang kosong",
                    "Select an empty docking port");
                return PortPickResult.NotADockingPort;
            }

            List<DockingPortInfo> allFree = GetUnoccupiedPorts(owner);
            for (int i = 0; i < allFree.Count; i++)
            {
                if (allFree[i].PortModule == port)
                {
                    pickedPort.PortLabel = allFree[i].PortLabel;
                    break;
                }
            }

            feedbackMsg = pickOwnRocket
                ? Localization.T($"Port aktif: {pickedPort.PortLabel}", $"Active port: {pickedPort.PortLabel}")
                : Localization.T(
                    $"Target port: {GetRocketDisplayName(owner, "Target Vessel")} ({pickedPort.PortLabel})",
                    $"Target port: {GetRocketDisplayName(owner, "Target Vessel")} ({pickedPort.PortLabel})");
            return PortPickResult.Success;
        }

        public static PortPickResult TryPickDockingPortAtScreenPosition(
            Vector2 screenPos,
            Rocket selfRocket,
            bool pickOwnRocket,
            out DockingPortInfo pickedPort,
            out string feedbackMsg)
        {
            pickedPort = default(DockingPortInfo);
            feedbackMsg = "";

            try
            {
                if (Map.manager != null && !object.ReferenceEquals(Map.manager.mapMode, null) && Map.manager.mapMode.Value)
                {
                    feedbackMsg = Localization.T(
                        "Keluar dari Map View untuk memilih port",
                        "Exit map view to select port");
                    return PortPickResult.MissedNothing;
                }
            }
            catch { }

            if (selfRocket == null || GameManager.main == null || GameManager.main.rockets == null)
            {
                feedbackMsg = Localization.T("Tidak ada roket aktif", "No active vessel");
                return PortPickResult.MissedNothing;
            }

            if (!TryScreenToWorld2D(screenPos, out Vector2 worldPt, out float viewSpan))
            {
                feedbackMsg = Localization.T("Kamera dunia tidak tersedia", "World camera unavailable");
                return PortPickResult.MissedNothing;
            }

            float partRayThreshold = Mathf.Clamp(viewSpan * 0.012f, 0.2f, 1.5f);
            float nearPortSnapRadius = Mathf.Clamp(viewSpan * 0.022f, 0.7f, 2.5f);
            float pickRadius = Mathf.Clamp(viewSpan * 0.035f, 0.8f, 12.0f);

            List<Rocket> rockets = GameManager.main.rockets;

            Part hitPart = null;
            Rocket hitRocket = null;
            for (int i = 0; i < rockets.Count; i++)
            {
                Rocket r = rockets[i];
                if (!IsRocketLoadedInPhysics(r)) continue;
                try
                {
                    Part[] parts = r.partHolder.GetArray();
                    if (parts == null || parts.Length == 0) continue;
                    if (Part_Utility.RaycastParts(parts, worldPt, partRayThreshold, out PartHit hit) && hit.part != null)
                    {
                        hitPart = hit.part;
                        hitRocket = r;
                        break;
                    }
                }
                catch { }
            }

            if (hitPart != null && hitRocket != null)
            {
                DockingPortModule directPort = null;
                try
                {
                    DockingPortModule[] mods = hitPart.GetModules<DockingPortModule>();
                    if (mods != null && mods.Length > 0) directPort = mods[0];
                }
                catch { directPort = null; }

                if (directPort != null)
                    return EvaluatePickedPort(directPort, hitRocket, selfRocket, pickOwnRocket, out pickedPort, out feedbackMsg);

                DockingPortModule nearestOnHitRocket = FindClosestPortOnRocket(hitRocket, worldPt, nearPortSnapRadius);
                if (nearestOnHitRocket != null)
                    return EvaluatePickedPort(nearestOnHitRocket, hitRocket, selfRocket, pickOwnRocket, out pickedPort, out feedbackMsg);

                feedbackMsg = Localization.T(
                    "Pilih docking port yang kosong",
                    "Select an empty docking port");
                return PortPickResult.NotADockingPort;
            }

            Collider2D[] overlaps = null;
            try { overlaps = Physics2D.OverlapCircleAll(worldPt, pickRadius); }
            catch { overlaps = null; }

            DockingPortModule bestPort = null;
            Rocket bestOwner = null;
            float bestDist = float.MaxValue;
            bool hitAnyNonPortCollider = false;

            if (overlaps != null)
            {
                float nonPortTightRadius = Mathf.Min(pickRadius, 2.0f);
                for (int i = 0; i < overlaps.Length; i++)
                {
                    Collider2D col = overlaps[i];
                    if (col == null || col.transform == null) continue;

                    DockingPortModule port = null;
                    try
                    {
                        DockingPortTrigger trig = col.GetComponent<DockingPortTrigger>();
                        if (trig != null && trig.dockingPort != null)
                            port = trig.dockingPort;
                        if (port == null)
                            port = col.GetComponentInParent<DockingPortModule>();
                    }
                    catch { port = null; }

                    if (port != null && port.Rocket != null)
                    {
                        float d = Vector2.Distance(worldPt, (Vector2)port.transform.position);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            bestPort = port;
                            bestOwner = port.Rocket;
                        }
                    }
                    else if (!col.isTrigger)
                    {
                        Part p = col.GetComponentInParent<Part>();
                        if (p != null)
                        {
                            float d = Vector2.Distance(worldPt, col.ClosestPoint(worldPt));
                            if (d <= nonPortTightRadius)
                                hitAnyNonPortCollider = true;
                        }
                    }
                }
            }

            for (int i = 0; i < rockets.Count; i++)
            {
                Rocket r = rockets[i];
                if (!IsRocketLoadedInPhysics(r)) continue;
                DockingPortModule[] mods = null;
                try { mods = r.partHolder.GetModules<DockingPortModule>(); }
                catch { mods = null; }
                if (mods == null) continue;

                for (int j = 0; j < mods.Length; j++)
                {
                    DockingPortModule p = mods[j];
                    if (p == null || p.transform == null) continue;
                    float d = Vector2.Distance(worldPt, (Vector2)p.transform.position);
                    if (d <= pickRadius && d < bestDist)
                    {
                        bestDist = d;
                        bestPort = p;
                        bestOwner = r;
                    }
                }
            }

            if (bestPort != null && bestOwner != null)
                return EvaluatePickedPort(bestPort, bestOwner, selfRocket, pickOwnRocket, out pickedPort, out feedbackMsg);

            if (hitAnyNonPortCollider)
            {
                feedbackMsg = Localization.T(
                    "Pilih docking port yang kosong",
                    "Select an empty docking port");
                return PortPickResult.NotADockingPort;
            }

            feedbackMsg = "";
            return PortPickResult.MissedNothing;
        }

        static DockingPortModule FindClosestPortOnRocket(Rocket rocket, Vector2 worldPt, float maxDist)
        {
            if (rocket == null || rocket.partHolder == null) return null;
            DockingPortModule[] mods = null;
            try { mods = rocket.partHolder.GetModules<DockingPortModule>(); }
            catch { mods = null; }
            if (mods == null) return null;

            DockingPortModule best = null;
            float bestD = maxDist;
            for (int i = 0; i < mods.Length; i++)
            {
                DockingPortModule p = mods[i];
                if (p == null || p.transform == null) continue;
                float d = Vector2.Distance(worldPt, (Vector2)p.transform.position);
                if (d < bestD)
                {
                    bestD = d;
                    best = p;
                }
            }
            return best;
        }

        public static float ComputeStandoffDistance(Rocket myRocket, Rocket targetRocket)
        {
            float myHalfExtent = Mathf.Clamp(EstimateRocketBoundingRadius(myRocket), 3.0f, 18.0f);
            return Mathf.Clamp(myHalfExtent + 12.0f, 14.0f, 24.0f);
        }

        public static Vector2 ComputeStandoffPoint(DockingPortInfo targetPort, float standoffDist)
        {
            return targetPort.WorldPosUnity + targetPort.OutwardNormalUnity * standoffDist;
        }

        static float PointToSegmentDistance(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-6f) return Vector2.Distance(p, a);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            Vector2 proj = a + ab * t;
            return Vector2.Distance(p, proj);
        }

        static float DeltaAngleRad(float fromRad, float toRad)
        {
            float d = toRad - fromRad;
            while (d > Mathf.PI) d -= 2.0f * Mathf.PI;
            while (d < -Mathf.PI) d += 2.0f * Mathf.PI;
            return d;
        }

        public static void GetTargetPartsBoundingSphere(Rocket targetRocket, out Vector2 center, out float maxPartDist)
        {
            center = Vector2.zero;
            maxPartDist = 6.0f;
            if (targetRocket == null) return;

            if (targetRocket.rb2d != null)
                center = targetRocket.rb2d.worldCenterOfMass;

            try
            {
                if (targetRocket.partHolder != null && targetRocket.partHolder.parts != null && targetRocket.partHolder.parts.Count > 0)
                {
                    float minX = float.MaxValue, minY = float.MaxValue;
                    float maxX = float.MinValue, maxY = float.MinValue;
                    int validCount = 0;

                    var parts = targetRocket.partHolder.parts;
                    for (int i = 0; i < parts.Count; i++)
                    {
                        Part p = parts[i];
                        if (p == null || p.transform == null) continue;
                        Vector3 pos3 = p.transform.position;
                        if (!IsFinite(pos3.x) || !IsFinite(pos3.y)) continue;
                        if (pos3.x < minX) minX = pos3.x;
                        if (pos3.x > maxX) maxX = pos3.x;
                        if (pos3.y < minY) minY = pos3.y;
                        if (pos3.y > maxY) maxY = pos3.y;
                        validCount++;
                    }

                    if (validCount > 0)
                    {
                        center = new Vector2(0.5f * (minX + maxX), 0.5f * (minY + maxY));
                        float maxD = 4.0f;
                        for (int i = 0; i < parts.Count; i++)
                        {
                            Part p = parts[i];
                            if (p == null || p.transform == null) continue;
                            Vector3 pos3 = p.transform.position;
                            if (!IsFinite(pos3.x) || !IsFinite(pos3.y)) continue;
                            float d = Vector2.Distance(center, new Vector2(pos3.x, pos3.y));
                            if (d > maxD) maxD = d;
                        }
                        maxPartDist = maxD;
                        return;
                    }
                }
            }
            catch { }

            maxPartDist = Mathf.Max(4.0f, EstimateRocketBoundingRadius(targetRocket));
        }

        public static ShipPortFootprint MeasureMyShipPortFootprint(Rocket myRocket, DockingPortModule myPort)
        {
            float boundR = Mathf.Clamp(EstimateRocketBoundingRadius(myRocket), 3.0f, 35.0f);
            ShipPortFootprint fallback = new ShipPortFootprint
            {
                LengthAheadOfPort = 0.5f,
                LengthBehindPort = Mathf.Max(4.0f, boundR * 1.4f),
                HalfWidthLeft = Mathf.Clamp(boundR * 0.55f, 2.0f, 12.0f),
                HalfWidthRight = Mathf.Clamp(boundR * 0.55f, 2.0f, 12.0f),
                MaxHalfWidth = Mathf.Clamp(boundR * 0.55f, 2.0f, 12.0f),
                BoundingRadius = boundR
            };

            if (!IsRocketLoadedInPhysics(myRocket) || myPort == null ||
                !TryGetPortInfo(myRocket, myPort, out DockingPortInfo info) || !info.IsValid)
                return fallback;

            Vector2 portPos = info.WorldPosUnity;
            Vector2 fwd = info.OutwardNormalUnity.sqrMagnitude > 1e-4f
                ? info.OutwardNormalUnity.normalized
                : Vector2.up;
            Vector2 left = new Vector2(-fwd.y, fwd.x);

            float maxU = 0.2f;
            float minU = -2.0f;
            float maxV = 1.0f;
            float minV = -1.0f;
            bool foundCollider = false;

            try
            {
                Collider2D[] cols = myRocket.partHolder.GetComponentsInChildren<Collider2D>(false);
                if (cols != null)
                {
                    for (int i = 0; i < cols.Length; i++)
                    {
                        Collider2D c = cols[i];
                        if (c == null || !c.enabled || !c.gameObject.activeInHierarchy || c.isTrigger)
                            continue;

                        if (c is BoxCollider2D box)
                        {
                            Vector2 half = box.size * 0.5f;
                            Vector2 off = box.offset;
                            for (int sx = -1; sx <= 1; sx += 2)
                            {
                                for (int sy = -1; sy <= 1; sy += 2)
                                {
                                    Vector3 wp = box.transform.TransformPoint(new Vector3(off.x + sx * half.x, off.y + sy * half.y, 0f));
                                    Vector2 d = new Vector2(wp.x, wp.y) - portPos;
                                    float u = Vector2.Dot(d, fwd);
                                    float v = Vector2.Dot(d, left);
                                    if (!foundCollider || u > maxU) maxU = u;
                                    if (!foundCollider || u < minU) minU = u;
                                    if (!foundCollider || v > maxV) maxV = v;
                                    if (!foundCollider || v < minV) minV = v;
                                    foundCollider = true;
                                }
                            }
                        }
                        else
                        {
                            Bounds b = c.bounds;
                            for (int sx = 0; sx < 2; sx++)
                            {
                                float x = sx == 0 ? b.min.x : b.max.x;
                                for (int sy = 0; sy < 2; sy++)
                                {
                                    float y = sy == 0 ? b.min.y : b.max.y;
                                    Vector2 d = new Vector2(x, y) - portPos;
                                    float u = Vector2.Dot(d, fwd);
                                    float v = Vector2.Dot(d, left);
                                    if (!foundCollider || u > maxU) maxU = u;
                                    if (!foundCollider || u < minU) minU = u;
                                    if (!foundCollider || v > maxV) maxV = v;
                                    if (!foundCollider || v < minV) minV = v;
                                    foundCollider = true;
                                }
                            }
                        }
                    }
                }
            }
            catch { foundCollider = false; }

            if (!foundCollider)
                return fallback;

            float halfWLeft = Mathf.Clamp(maxV, 1.0f, 35.0f);
            float halfWRight = Mathf.Clamp(-minV, 1.0f, 35.0f);
            return new ShipPortFootprint
            {
                LengthAheadOfPort = Mathf.Clamp(maxU, 0.0f, 20.0f),
                LengthBehindPort = Mathf.Clamp(-minU, 2.5f, 60.0f),
                HalfWidthLeft = halfWLeft,
                HalfWidthRight = halfWRight,
                MaxHalfWidth = Mathf.Max(halfWLeft, halfWRight),
                BoundingRadius = boundR
            };
        }

        public static List<Collider2D> CollectTargetObstacleColliders(Rocket targetRocket, Part ignorePortPart)
        {
            List<Collider2D> list = new List<Collider2D>(32);
            if (targetRocket == null || targetRocket.partHolder == null)
                return list;

            try
            {
                Collider2D[] cols = targetRocket.partHolder.GetComponentsInChildren<Collider2D>(false);
                if (cols == null) return list;

                for (int i = 0; i < cols.Length; i++)
                {
                    Collider2D c = cols[i];
                    if (c == null || !c.enabled || !c.gameObject.activeInHierarchy || c.isTrigger)
                        continue;
                    if (ignorePortPart != null && c.transform.IsChildOf(ignorePortPart.transform))
                        continue;
                    list.Add(c);
                }
            }
            catch { }

            return list;
        }

        static bool IsBoxColliderOverlapOBB(
            BoxCollider2D box,
            Vector2 obbCenter,
            Vector2 fwd,
            Vector2 left,
            float halfLen,
            float halfWid)
        {
            Vector2 half = box.size * 0.5f;
            Vector2 off = box.offset;
            Vector3 w0 = box.transform.TransformPoint(new Vector3(off.x - half.x, off.y - half.y, 0f));
            Vector3 w1 = box.transform.TransformPoint(new Vector3(off.x + half.x, off.y - half.y, 0f));
            Vector3 w2 = box.transform.TransformPoint(new Vector3(off.x + half.x, off.y + half.y, 0f));
            Vector3 w3 = box.transform.TransformPoint(new Vector3(off.x - half.x, off.y + half.y, 0f));

            Vector2 c0 = new Vector2(w0.x, w0.y);
            Vector2 c1 = new Vector2(w1.x, w1.y);
            Vector2 c2 = new Vector2(w2.x, w2.y);
            Vector2 c3 = new Vector2(w3.x, w3.y);

            float minU = float.MaxValue, maxU = float.MinValue;
            float minV = float.MaxValue, maxV = float.MinValue;
            Vector2[] bc = { c0, c1, c2, c3 };
            for (int i = 0; i < 4; i++)
            {
                Vector2 d = bc[i] - obbCenter;
                float u = Vector2.Dot(d, fwd);
                float v = Vector2.Dot(d, left);
                if (u < minU) minU = u;
                if (u > maxU) maxU = u;
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
            }
            if (maxU < -halfLen || minU > halfLen || maxV < -halfWid || minV > halfWid)
                return false;

            Vector2 bCenter = 0.25f * (c0 + c1 + c2 + c3);
            Vector2 bAxisX = (c1 - c0);
            float bHalfX = 0.5f * bAxisX.magnitude;
            if (bHalfX > 1e-4f) bAxisX /= (2f * bHalfX); else bAxisX = Vector2.right;

            Vector2 bAxisY = (c3 - c0);
            float bHalfY = 0.5f * bAxisY.magnitude;
            if (bHalfY > 1e-4f) bAxisY /= (2f * bHalfY); else bAxisY = Vector2.up;

            for (int axisIdx = 0; axisIdx < 2; axisIdx++)
            {
                Vector2 ax = axisIdx == 0 ? bAxisX : bAxisY;
                float bHalf = axisIdx == 0 ? bHalfX : bHalfY;
                float rObb = Mathf.Abs(Vector2.Dot(fwd, ax)) * halfLen + Mathf.Abs(Vector2.Dot(left, ax)) * halfWid;
                float dist = Mathf.Abs(Vector2.Dot(obbCenter - bCenter, ax));
                if (dist > rObb + bHalf)
                    return false;
            }

            return true;
        }

        public static bool IsOrientedCapsuleBoxClear(
            List<Collider2D> obstacles,
            Vector2 myPortCenterWorld,
            Vector2 myPortNormalWorld,
            ShipPortFootprint fp,
            float safetyMargin)
        {
            if (obstacles == null || obstacles.Count == 0)
                return true;

            Vector2 fwd = myPortNormalWorld.sqrMagnitude > 1e-4f ? myPortNormalWorld.normalized : Vector2.up;
            Vector2 left = new Vector2(-fwd.y, fwd.x);

            float minU = -fp.LengthBehindPort - safetyMargin;
            float maxU = Mathf.Max(0.1f, fp.LengthAheadOfPort) + 0.35f;
            float minV = -fp.HalfWidthRight - safetyMargin;
            float maxV = fp.HalfWidthLeft + safetyMargin;

            float midU = 0.5f * (minU + maxU);
            float midV = 0.5f * (minV + maxV);
            float halfLen = 0.5f * (maxU - minU);
            float halfWid = 0.5f * (maxV - minV);
            Vector2 obbCenter = myPortCenterWorld + fwd * midU + left * midV;

            float aabbHalfX = Mathf.Abs(fwd.x) * halfLen + Mathf.Abs(left.x) * halfWid;
            float aabbHalfY = Mathf.Abs(fwd.y) * halfLen + Mathf.Abs(left.y) * halfWid;

            for (int i = 0; i < obstacles.Count; i++)
            {
                Collider2D c = obstacles[i];
                if (c == null) continue;

                Bounds b = c.bounds;
                if (b.max.x < obbCenter.x - aabbHalfX || b.min.x > obbCenter.x + aabbHalfX ||
                    b.max.y < obbCenter.y - aabbHalfY || b.min.y > obbCenter.y + aabbHalfY)
                    continue;

                if (c is BoxCollider2D box)
                {
                    if (IsBoxColliderOverlapOBB(box, obbCenter, fwd, left, halfLen, halfWid))
                        return false;
                    continue;
                }

                for (int su = -1; su <= 1; su++)
                {
                    for (int sv = -1; sv <= 1; sv++)
                    {
                        Vector2 sample = obbCenter + fwd * (su * halfLen) + left * (sv * halfWid);
                        Vector2 cp = c.ClosestPoint(sample);
                        Vector2 d = cp - obbCenter;
                        if (Mathf.Abs(Vector2.Dot(d, fwd)) <= halfLen && Mathf.Abs(Vector2.Dot(d, left)) <= halfWid)
                            return false;
                    }
                }
            }

            return true;
        }

        public static bool IsSegmentClearOfTargetParts(
            Rocket targetRocket,
            Vector2 segStartUnity,
            Vector2 segEndUnity,
            Vector2 targetPortPosUnity,
            float capsuleClearanceRadius)
        {
            if (targetRocket == null || targetRocket.partHolder == null || targetRocket.partHolder.parts == null)
                return true;

            const float partApproxRadius = 2.5f;
            float requiredClearance = capsuleClearanceRadius + partApproxRadius;

            Part ignorePortPart = null;
            try
            {
                DockingPortModule nearPort = FindClosestPortOnRocket(targetRocket, targetPortPosUnity, 1.5f);
                if (nearPort != null)
                    ignorePortPart = nearPort.GetComponentInParent<Part>();
            }
            catch { ignorePortPart = null; }

            try
            {
                var parts = targetRocket.partHolder.parts;
                for (int i = 0; i < parts.Count; i++)
                {
                    Part p = parts[i];
                    if (p == null || p.transform == null) continue;
                    if (ignorePortPart != null && p == ignorePortPart) continue;
                    Vector3 pos3 = p.transform.position;
                    if (!IsFinite(pos3.x) || !IsFinite(pos3.y)) continue;
                    Vector2 partPos = new Vector2(pos3.x, pos3.y);

                    if (Vector2.Distance(partPos, targetPortPosUnity) <= 3.5f)
                        continue;

                    if (PointToSegmentDistance(partPos, segStartUnity, segEndUnity) < requiredClearance)
                        return false;
                }

                List<Collider2D> cols = CollectTargetObstacleColliders(targetRocket, ignorePortPart);
                if (cols.Count > 0)
                {
                    float segMinX = Mathf.Min(segStartUnity.x, segEndUnity.x) - capsuleClearanceRadius;
                    float segMaxX = Mathf.Max(segStartUnity.x, segEndUnity.x) + capsuleClearanceRadius;
                    float segMinY = Mathf.Min(segStartUnity.y, segEndUnity.y) - capsuleClearanceRadius;
                    float segMaxY = Mathf.Max(segStartUnity.y, segEndUnity.y) + capsuleClearanceRadius;
                    float segLen = Vector2.Distance(segStartUnity, segEndUnity);
                    int samples = Mathf.Clamp(Mathf.CeilToInt(segLen / 3.0f), 3, 24);

                    for (int i = 0; i < cols.Count; i++)
                    {
                        Collider2D c = cols[i];
                        Bounds b = c.bounds;
                        if (b.max.x < segMinX || b.min.x > segMaxX || b.max.y < segMinY || b.min.y > segMaxY)
                            continue;

                        for (int s = 0; s <= samples; s++)
                        {
                            float t = (float)s / samples;
                            Vector2 pt = Vector2.Lerp(segStartUnity, segEndUnity, t);
                            Vector2 cp = c.ClosestPoint(pt);
                            if (Vector2.Distance(cp, targetPortPosUnity) <= 2.2f)
                                continue;
                            if (Vector2.Distance(cp, pt) < capsuleClearanceRadius)
                                return false;
                        }
                    }
                }
            }
            catch { }

            return true;
        }

        public static DockingBayPlan ComputeDockingBayPlan(
            Rocket myRocket,
            DockingPortInfo myPort,
            Rocket targetRocket,
            DockingPortInfo targetPort,
            float defaultStandoffDist)
        {
            Vector2 n = targetPort.OutwardNormalUnity.sqrMagnitude > 1e-4f
                ? targetPort.OutwardNormalUnity.normalized
                : Vector2.up;
            Vector2 desiredPortNormal = -n;
            Vector2 perpCCW = new Vector2(-n.y, n.x);

            DockingBayPlan openFallback = new DockingBayPlan
            {
                IsValid = true,
                IsRecessedBay = false,
                FrontClearAxial = defaultStandoffDist + 4.0f,
                PocketAxial = defaultStandoffDist,
                PocketPos = targetPort.WorldPosUnity + n * defaultStandoffDist,
                BayGatePos = targetPort.WorldPosUnity + n * defaultStandoffDist,
                SideSlideDir = Vector2.zero,
                DesiredPortNormal = desiredPortNormal,
                PocketWidthEstimate = defaultStandoffDist
            };

            if (!IsRocketLoadedInPhysics(targetRocket) || !IsRocketLoadedInPhysics(myRocket))
                return openFallback;

            ShipPortFootprint fp = MeasureMyShipPortFootprint(myRocket, myPort.PortModule);
            List<Collider2D> obstacles = CollectTargetObstacleColliders(targetRocket, targetPort.Part);
            if (obstacles.Count == 0)
                return openFallback;

            float probeMinAxial = Mathf.Max(3.5f, fp.LengthAheadOfPort + 2.5f);
            float openCheckStart = Mathf.Max(5.0f, fp.LengthAheadOfPort + 3.5f);
            float probeMaxAxial = Mathf.Max(openCheckStart + 8.0f, defaultStandoffDist + 4.0f);

            bool anyBlockedAhead = false;
            for (float a = openCheckStart; a <= probeMaxAxial; a += 1.5f)
            {
                Vector2 testPos = targetPort.WorldPosUnity + n * a;
                if (!IsOrientedCapsuleBoxClear(obstacles, testPos, desiredPortNormal, fp, 1.0f))
                {
                    anyBlockedAhead = true;
                    break;
                }
            }

            if (!anyBlockedAhead)
                return openFallback;

            float clearMin = -1f;
            float clearMax = -1f;
            float[] marginsToTry = { 1.0f, 0.55f };
            for (int mIdx = 0; mIdx < marginsToTry.Length && clearMax < 0f; mIdx++)
            {
                float margin = marginsToTry[mIdx];
                bool inRun = false;
                for (float a = probeMinAxial; a <= probeMaxAxial; a += 1.0f)
                {
                    Vector2 testPos = targetPort.WorldPosUnity + n * a;
                    bool ok = IsOrientedCapsuleBoxClear(obstacles, testPos, desiredPortNormal, fp, margin);
                    if (ok && !inRun)
                    {
                        inRun = true;
                        clearMin = a;
                        clearMax = a;
                    }
                    else if (ok && inRun)
                    {
                        clearMax = a;
                    }
                    else if (!ok && inRun)
                    {
                        break;
                    }
                }
                if (clearMax > 0f && clearMin > 14.0f)
                {
                    clearMin = -1f;
                    clearMax = -1f;
                }
            }

            if (clearMax < 0f || clearMax - clearMin < 0.5f)
                return openFallback;

            float pocketAxial = Mathf.Clamp(0.5f * (clearMin + clearMax), clearMin, Mathf.Min(clearMax, defaultStandoffDist));
            Vector2 pocketPos = targetPort.WorldPosUnity + n * pocketAxial;

            GetTargetPartsBoundingSphere(targetRocket, out Vector2 targetCenter, out float targetMaxPartDist);
            float maxGateSearch = Mathf.Clamp(targetMaxPartDist + fp.MaxHalfWidth + 18.0f, 25.0f, 120.0f);
            float minGateOffset = Mathf.Max(fp.MaxHalfWidth + 6.0f, 8.0f);
            float extraOutsideMargin = Mathf.Clamp(fp.BoundingRadius * 0.35f + 4.0f, 5.0f, 12.0f);

            bool foundGate = false;
            Vector2 bestGatePos = pocketPos;
            float bestGateScore = float.MaxValue;
            Vector2 myPortPos = myPort.IsValid ? myPort.WorldPosUnity : pocketPos;

            for (int signIdx = 0; signIdx < 2; signIdx++)
            {
                float sideSign = signIdx == 0 ? 1f : -1f;
                Vector2 gateDir = perpCCW * sideSign;
                bool channelBlocked = false;
                float clearGateS = -1f;

                for (float s = 2.0f; s <= maxGateSearch; s += 2.0f)
                {
                    Vector2 candPos = pocketPos + gateDir * s;
                    if (!IsOrientedCapsuleBoxClear(obstacles, candPos, desiredPortNormal, fp, 0.75f))
                    {
                        channelBlocked = true;
                        break;
                    }

                    if (s >= minGateOffset)
                    {
                        bool clearRadiusAtGate = IsSegmentClearOfTargetParts(
                            targetRocket,
                            candPos,
                            candPos + gateDir * 10.0f,
                            targetPort.WorldPosUnity,
                            Mathf.Clamp(fp.BoundingRadius + 2.0f, 5.0f, 14.0f));
                        bool clearFrontAtGate = IsSegmentClearOfTargetParts(
                            targetRocket,
                            candPos,
                            candPos + n * 14.0f,
                            targetPort.WorldPosUnity,
                            Mathf.Clamp(fp.MaxHalfWidth + 2.5f, 4.5f, 12.0f));
                        if (clearRadiusAtGate && clearFrontAtGate)
                        {
                            clearGateS = Mathf.Min(maxGateSearch, s + extraOutsideMargin);
                            break;
                        }
                    }
                }

                if (!channelBlocked && clearGateS > 0f)
                {
                    Vector2 gatePos = pocketPos + gateDir * clearGateS;
                    float distFromMe = Vector2.Distance(myPortPos, gatePos);
                    if (distFromMe < bestGateScore)
                    {
                        bestGateScore = distFromMe;
                        bestGatePos = gatePos;
                        foundGate = true;
                    }
                }
            }

            if (!foundGate)
                return openFallback;

            return new DockingBayPlan
            {
                IsValid = true,
                IsRecessedBay = true,
                FrontClearAxial = clearMax,
                PocketAxial = pocketAxial,
                PocketPos = pocketPos,
                BayGatePos = bestGatePos,
                SideSlideDir = (pocketPos - bestGatePos).sqrMagnitude > 1e-4f
                    ? (pocketPos - bestGatePos).normalized
                    : Vector2.zero,
                DesiredPortNormal = desiredPortNormal,
                PocketWidthEstimate = Mathf.Max(1.0f, clearMax - clearMin)
            };
        }

        public static Vector2 ComputeSafeFlyAroundWaypoint(
            Rocket myRocket,
            Rocket targetRocket,
            Vector2 myPortPos,
            Vector2 targetPortPos,
            Vector2 standoffPoint,
            Vector2 targetNormal,
            out bool isDirectToStandoff)
        {
            Vector2 n = targetNormal.sqrMagnitude > 1e-4f ? targetNormal.normalized : Vector2.up;
            float myHalfExtent = Mathf.Clamp(EstimateRocketBoundingRadius(myRocket), 3.0f, 18.0f);
            float capsuleClearance = Mathf.Clamp(myHalfExtent + 3.0f, 5.0f, 12.0f);

            bool clearOfParts = IsSegmentClearOfTargetParts(targetRocket, myPortPos, standoffPoint, targetPortPos, capsuleClearance);
            bool portMountClear = Vector2.Dot(myPortPos - targetPortPos, n) >= 0f ||
                                  PointToSegmentDistance(targetPortPos - n * 3.0f, myPortPos, standoffPoint) >= capsuleClearance;

            if (clearOfParts && portMountClear)
            {
                isDirectToStandoff = true;
                return standoffPoint;
            }

            isDirectToStandoff = false;
            GetTargetPartsBoundingSphere(targetRocket, out Vector2 targetCenter, out float targetMaxPartDist);
            float arcRadius = Mathf.Max(targetMaxPartDist + capsuleClearance + 8.0f, Vector2.Distance(standoffPoint, targetCenter) + 6.0f);

            Vector2 vSelf = myPortPos - targetCenter;
            float rSelf = vSelf.magnitude;
            float thetaSelf = rSelf > 1e-3f ? Mathf.Atan2(vSelf.y, vSelf.x) : Mathf.Atan2(-n.y, -n.x);

            Vector2 vStandoff = standoffPoint - targetCenter;
            float thetaStandoff = vStandoff.sqrMagnitude > 1e-4f ? Mathf.Atan2(vStandoff.y, vStandoff.x) : Mathf.Atan2(n.y, n.x);

            float dTheta = DeltaAngleRad(thetaSelf, thetaStandoff);
            if (Mathf.Abs(dTheta) <= 0.35f)
            {
                isDirectToStandoff = true;
                return standoffPoint;
            }

            float stepRad = Mathf.Sign(dTheta) * Mathf.Min(Mathf.Abs(dTheta), 0.55f);
            if (rSelf < targetMaxPartDist + capsuleClearance + 2.0f)
                stepRad *= 0.45f;

            float nextTheta = thetaSelf + stepRad;
            return targetCenter + new Vector2(Mathf.Cos(nextTheta), Mathf.Sin(nextTheta)) * arcRadius;
        }

        public static Vector2 ComputeSafeFlyAroundWaypoint(
            Vector2 myPos,
            Vector2 targetCenter,
            Vector2 targetPortPos,
            float safeOrbitRadius,
            Vector2 standoffPoint,
            Vector2 targetNormal,
            out bool isFlyAroundDetour)
        {
            Vector2 n = targetNormal.sqrMagnitude > 1e-4f ? targetNormal.normalized : Vector2.up;
            float forwardFromPort = Vector2.Dot(myPos - targetPortPos, n);
            float pathClearance = PointToSegmentDistance(targetCenter, myPos, standoffPoint);

            if (forwardFromPort >= 4.0f && pathClearance >= safeOrbitRadius)
            {
                isFlyAroundDetour = false;
                return standoffPoint;
            }

            isFlyAroundDetour = true;

            Vector2 perpCCW = new Vector2(-n.y, n.x);
            float sideSign = Vector2.Dot(myPos - targetCenter, perpCCW) >= 0f ? 1f : -1f;
            Vector2 sideDir = perpCCW * sideSign;

            Vector2 relFromTarget = myPos - targetCenter;
            float distFromCenter = relFromTarget.magnitude;
            float axialFromCenter = Vector2.Dot(relFromTarget, n);

            if (distFromCenter < safeOrbitRadius * 0.92f)
            {
                Vector2 pushDir = distFromCenter > 0.5f ? (relFromTarget / distFromCenter) : sideDir;
                if (Vector2.Dot(pushDir, sideDir) < 0.25f)
                    pushDir = (pushDir + sideDir * 0.6f).normalized;
                return targetCenter + pushDir * (safeOrbitRadius * 1.12f);
            }

            if (axialFromCenter < -0.15f * safeOrbitRadius)
            {
                return targetCenter + sideDir * (safeOrbitRadius * 1.10f) + n * (0.20f * safeOrbitRadius);
            }

            return targetCenter + sideDir * (0.85f * safeOrbitRadius) + n * (0.95f * safeOrbitRadius);
        }

        public static float ComputeDesiredRocketPitchForPortAlignment(
            Vector2 myRocketThrustAxisWorld,
            Vector2 myPortNormalWorld,
            Vector2 desiredMyPortNormalWorld,
            Vector2 localUpWorld,
            out float portAngleErrDeg)
        {
            Vector2 curPortN = myPortNormalWorld.sqrMagnitude > 1e-4f ? myPortNormalWorld.normalized : Vector2.up;
            Vector2 desPortN = desiredMyPortNormalWorld.sqrMagnitude > 1e-4f ? desiredMyPortNormalWorld.normalized : Vector2.up;
            Vector2 thrustAxis = myRocketThrustAxisWorld.sqrMagnitude > 1e-4f ? myRocketThrustAxisWorld.normalized : Vector2.up;
            Vector2 up = localUpWorld.sqrMagnitude > 1e-4f ? localUpWorld.normalized : Vector2.up;

            float signedDeltaDeg = Vector2.SignedAngle(curPortN, desPortN);
            portAngleErrDeg = Mathf.Abs(signedDeltaDeg);

            Vector2 desiredThrustAxis = Rotate2D(thrustAxis, signedDeltaDeg * Mathf.Deg2Rad).normalized;
            return Vector2.SignedAngle(desiredThrustAxis, up);
        }

        public static double ComputeSafeOrbitalFloor(Planet planet)
        {
            if (planet == null) return 10000.0;

            double atmoH = InterplanetaryMath.GetPlanetAtmosphereHeight(planet, out bool hasAtmo);
            if (hasAtmo && IsFinite(atmoH) && atmoH > 10.0)
            {
                double buf = Math.Max(4000.0, Math.Min(12000.0, atmoH * 0.20));
                return atmoH + buf;
            }

            double maxTerrain = 0.0;
            try
            {
                for (int i = 0; i < 36; i++)
                {
                    double ang = (i / 36.0) * (2.0 * Math.PI);
                    double th = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, ang);
                    if (IsFinite(th) && th > maxTerrain)
                        maxTerrain = th;
                }
            }
            catch { maxTerrain = 0.0; }

            return Math.Max(3000.0, maxTerrain + 2500.0);
        }

        public static bool GetOrbitalKinematics(
            Rocket r,
            out Planet planet,
            out Double2 pos,
            out Double2 vel,
            out double a,
            out double e,
            out double periodSec,
            out double apAlt,
            out double peAlt,
            out int dirSign)
        {
            planet = null;
            pos = Double2.zero;
            vel = Double2.zero;
            a = 0.0;
            e = 0.0;
            periodSec = 0.0;
            apAlt = 0.0;
            peAlt = 0.0;
            dirSign = 1;

            if (!TryGetRocketGlobalKinematics(r, out planet, out pos, out vel, out _) || planet == null)
                return false;

            double rMag = pos.magnitude;
            double vSq = vel.sqrMagnitude;
            double mu = InterplanetaryMath.GetPlanetMu(planet);
            double planetR = Math.Max(1.0, planet.Radius);
            if (!IsFinite(rMag) || rMag < 1.0 || !IsFinite(mu) || mu <= 1.0)
                return false;

            double hZ = pos.x * vel.y - pos.y * vel.x;
            dirSign = hZ >= 0.0 ? 1 : -1;

            double invA = (2.0 / rMag) - (vSq / mu);
            if (invA <= 1e-12)
            {
                a = double.PositiveInfinity;
                e = 1.0;
                periodSec = double.PositiveInfinity;
                apAlt = double.PositiveInfinity;
                peAlt = rMag - planetR;
                return false;
            }

            a = 1.0 / invA;
            double rDotV = pos.x * vel.x + pos.y * vel.y;
            double coeffPos = (vSq / mu) - (1.0 / rMag);
            double coeffVel = rDotV / mu;
            double ex = coeffPos * pos.x - coeffVel * vel.x;
            double ey = coeffPos * pos.y - coeffVel * vel.y;
            e = Math.Sqrt(ex * ex + ey * ey);
            if (!IsFinite(e)) e = 0.0;

            double rAp = a * (1.0 + e);
            double rPe = a * (1.0 - e);
            apAlt = rAp - planetR;
            peAlt = rPe - planetR;
            periodSec = 2.0 * Math.PI * Math.Sqrt((a * a * a) / mu);

            return IsFinite(a) && IsFinite(periodSec) && periodSec > 1.0;
        }

        public static bool SolveRendezvousPhaseWindow(
            Planet planet,
            Rocket self,
            Rocket target,
            double worldTimeNow,
            out RendezvousWindowPlan plan)
        {
            plan = default(RendezvousWindowPlan);
            if (planet == null || self == null || target == null)
                return false;

            if (!GetOrbitalKinematics(self, out Planet pSelf, out Double2 pos1, out _, out double a1, out _, out double t1, out _, out _, out int dir1) ||
                !GetOrbitalKinematics(target, out Planet pTgt, out Double2 pos2, out _, out double a2, out _, out double t2, out _, out _, out int dir2))
            {
                return false;
            }

            if (pSelf != planet || pTgt != planet || dir1 != dir2)
                return false;

            const double TwoPi = 2.0 * Math.PI;
            double mu = InterplanetaryMath.GetPlanetMu(planet);
            double planetR = Math.Max(1.0, planet.Radius);
            double safeFloor = ComputeSafeOrbitalFloor(planet);

            double r1 = Math.Max(planetR + 500.0, a1);
            double r2 = Math.Max(planetR + 500.0, a2);
            double omega1 = dir1 * (TwoPi / Math.Max(1.0, t1));
            double omega2 = dir2 * (TwoPi / Math.Max(1.0, t2));

            double aTrans = 0.5 * (r1 + r2);
            double tTrans = Math.PI * Math.Sqrt((aTrans * aTrans * aTrans) / mu);
            double dvTransfer = Math.Sqrt(mu * (2.0 / r1 - 1.0 / aTrans)) - Math.Sqrt(mu / r1);

            double curDist = (pos2 - pos1).magnitude;
            bool needsPhasing = (Math.Abs(t1 - t2) / Math.Max(t2, 1.0) < 0.035) && curDist > 8000.0;
            double phasingTargetAlt = 0.0;
            double phasingDv = 0.0;

            if (needsPhasing)
            {
                double deltaR = Math.Max(12000.0, Math.Min(60000.0, planetR * 0.06));
                double lowerR = r2 - deltaR;
                double phasingR = (lowerR >= planetR + safeFloor + 3000.0)
                    ? lowerR
                    : (r2 + deltaR);
                phasingTargetAlt = phasingR - planetR;
                double aPh = 0.5 * (r1 + phasingR);
                phasingDv = Math.Sqrt(mu * (2.0 / r1 - 1.0 / aPh)) - Math.Sqrt(mu / r1);
            }

            double selfAng = Math.Atan2(pos1.y, pos1.x);
            double tgtAng = Math.Atan2(pos2.y, pos2.x);
            double orbitDirSign = omega1 >= 0.0 ? 1.0 : -1.0;
            double curPhase = InterplanetaryMath.WrapAngle(tgtAng - selfAng);
            double idealPhase = InterplanetaryMath.WrapAngle(orbitDirSign * Math.PI - omega2 * tTrans);
            double dPhaseDt = omega2 - omega1;
            double phaseErr = InterplanetaryMath.WrapAngle(idealPhase - curPhase);

            double timeToWin;
            if (Math.Abs(phaseErr) <= 0.025)
            {
                timeToWin = 0.0;
            }
            else if (Math.Abs(dPhaseDt) < 1e-12)
            {
                timeToWin = 0.0;
            }
            else
            {
                double forwardAng = dPhaseDt > 0.0
                    ? InterplanetaryMath.PositiveMod(idealPhase - curPhase, TwoPi)
                    : InterplanetaryMath.PositiveMod(curPhase - idealPhase, TwoPi);
                timeToWin = forwardAng / Math.Abs(dPhaseDt);
            }

            plan = new RendezvousWindowPlan
            {
                Valid = IsFinite(timeToWin) && IsFinite(dvTransfer) && IsFinite(tTrans),
                NeedsPhasingOrbit = needsPhasing,
                PhasingTargetAltM = phasingTargetAlt,
                PhasingDvMs = phasingDv,
                TransferDvMs = dvTransfer,
                TransferTimeSec = tTrans,
                TimeToWindowSec = Math.Max(0.0, timeToWin),
                CurrentPhaseRad = curPhase,
                IdealPhaseRad = idealPhase,
                PhaseErrorRad = phaseErr,
                SelfPeriodSec = t1,
                TargetPeriodSec = t2,
                OrbitDirSign = dir1
            };
            return plan.Valid;
        }

        public static Double2 ComputeGravityAccel(Double2 pos, double mu)
        {
            double rSq = pos.sqrMagnitude;
            double r = Math.Sqrt(rSq);
            if (r < 1.0) return Double2.zero;
            double factor = -mu / (rSq * r);
            return new Double2(pos.x * factor, pos.y * factor);
        }

        static Double2 GravityAccel(Double2 pos, double mu) => ComputeGravityAccel(pos, mu);

        static void StepRK2Pair(
            ref Double2 p1, ref Double2 v1,
            ref Double2 p2, ref Double2 v2,
            double mu, double dt)
        {
            Double2 a1 = GravityAccel(p1, mu);
            Double2 a2 = GravityAccel(p2, mu);

            Double2 p1Mid = p1 + v1 * (0.5 * dt);
            Double2 v1Mid = v1 + a1 * (0.5 * dt);
            Double2 p2Mid = p2 + v2 * (0.5 * dt);
            Double2 v2Mid = v2 + a2 * (0.5 * dt);

            Double2 a1Mid = GravityAccel(p1Mid, mu);
            Double2 a2Mid = GravityAccel(p2Mid, mu);

            p1 += v1Mid * dt;
            v1 += a1Mid * dt;
            p2 += v2Mid * dt;
            v2 += a2Mid * dt;
        }

        static bool ComputeOrbitApPe(
            Double2 pos,
            Double2 vel,
            double mu,
            double planetR,
            out double apAlt,
            out double peAlt,
            out double semiMajorAxis)
        {
            apAlt = double.PositiveInfinity;
            peAlt = Math.Max(0.0, pos.magnitude - planetR);
            semiMajorAxis = double.PositiveInfinity;

            double rMag = pos.magnitude;
            double vSq = vel.sqrMagnitude;
            if (!IsFinite(rMag) || rMag < 1.0 || !IsFinite(vSq) || mu <= 1.0)
                return false;

            double invA = (2.0 / rMag) - (vSq / mu);
            if (invA <= 1e-12)
            {
                peAlt = rMag - planetR;
                return false;
            }

            double a = 1.0 / invA;
            double rDotV = pos.x * vel.x + pos.y * vel.y;
            double coeffPos = (vSq / mu) - (1.0 / rMag);
            double coeffVel = rDotV / mu;
            double ex = coeffPos * pos.x - coeffVel * vel.x;
            double ey = coeffPos * pos.y - coeffVel * vel.y;
            double e = Math.Sqrt(ex * ex + ey * ey);
            if (!IsFinite(e)) e = 0.0;

            semiMajorAxis = a;
            apAlt = a * (1.0 + e) - planetR;
            peAlt = a * (1.0 - e) - planetR;
            return IsFinite(apAlt) && IsFinite(peAlt);
        }

        static void PropagateRK2Single(
            Double2 p,
            Double2 v,
            double mu,
            double totalSec,
            out Double2 pEnd,
            out Double2 vEnd,
            out double minR)
        {
            pEnd = p;
            vEnd = v;
            minR = p.magnitude;
            if (totalSec <= 0.01 || mu <= 1.0)
                return;

            int steps = Math.Max(20, Math.Min(120, (int)Math.Ceiling(totalSec / 6.0)));
            double dt = totalSec / steps;
            for (int i = 0; i < steps; i++)
            {
                Double2 a1 = ComputeGravityAccel(pEnd, mu);
                Double2 pMid = pEnd + vEnd * (0.5 * dt);
                Double2 vMid = vEnd + a1 * (0.5 * dt);
                Double2 aMid = ComputeGravityAccel(pMid, mu);
                pEnd += vMid * dt;
                vEnd += aMid * dt;
                double rNow = pEnd.magnitude;
                if (rNow < minR) minR = rNow;
            }
        }

        public static bool SimulateOrbitalRendezvousIntercept(
            Planet planet,
            Double2 pSelf,
            Double2 vSelf,
            Double2 pTgt,
            Double2 vTgt,
            Double2 dvVec,
            double maxTimeSec,
            out double closestDistM,
            out double timeToClosestSec,
            out double minSelfAltM)
        {
            return SimulateOrbitalRendezvousIntercept(
                planet, pSelf, vSelf, pTgt, vTgt, dvVec, maxTimeSec,
                out closestDistM, out timeToClosestSec, out minSelfAltM, out _);
        }

        public static bool SimulateOrbitalRendezvousIntercept(
            Planet planet,
            Double2 pSelf,
            Double2 vSelf,
            Double2 pTgt,
            Double2 vTgt,
            Double2 dvVec,
            double maxTimeSec,
            out double closestDistM,
            out double timeToClosestSec,
            out double minSelfAltM,
            out double relSpeedAtCloseMs)
        {
            closestDistM = double.MaxValue;
            timeToClosestSec = 0.0;
            minSelfAltM = 0.0;
            relSpeedAtCloseMs = (vTgt - (vSelf + dvVec)).magnitude;

            if (planet == null || !IsFinite(pSelf) || !IsFinite(vSelf) || !IsFinite(pTgt) || !IsFinite(vTgt) || !IsFinite(dvVec))
                return false;

            double mu = InterplanetaryMath.GetPlanetMu(planet);
            double planetR = Math.Max(1.0, planet.Radius);
            double horizon = Math.Max(10.0, maxTimeSec);

            const int steps = 240;
            double dt = horizon / steps;

            Double2 p1 = pSelf;
            Double2 v1 = vSelf + dvVec;
            Double2 p2 = pTgt;
            Double2 v2 = vTgt;

            double minR1 = p1.magnitude;
            double bestD = (p2 - p1).magnitude;
            double bestT = 0.0;
            double bestRelSpd = (v2 - v1).magnitude;

            Double2 prevP1 = p1, prevV1 = v1, prevP2 = p2, prevV2 = v2;
            Double2 bestBracketP1 = p1, bestBracketV1 = v1, bestBracketP2 = p2, bestBracketV2 = v2;
            double bestBracketT = 0.0;

            for (int i = 1; i <= steps; i++)
            {
                StepRK2Pair(ref p1, ref v1, ref p2, ref v2, mu, dt);
                double r1 = p1.magnitude;
                if (r1 < minR1) minR1 = r1;

                double d = (p2 - p1).magnitude;
                double t = i * dt;
                if (d < bestD)
                {
                    bestD = d;
                    bestT = t;
                    bestRelSpd = (v2 - v1).magnitude;
                    bestBracketP1 = prevP1;
                    bestBracketV1 = prevV1;
                    bestBracketP2 = prevP2;
                    bestBracketV2 = prevV2;
                    bestBracketT = (i - 1) * dt;
                }

                prevP1 = p1; prevV1 = v1; prevP2 = p2; prevV2 = v2;
            }

            Double2 fp1 = bestBracketP1, fv1 = bestBracketV1, fp2 = bestBracketP2, fv2 = bestBracketV2;
            double fineSpan = Math.Min(horizon - bestBracketT, 2.0 * dt);
            if (fineSpan > 0.05)
            {
                const int fineSteps = 40;
                double fdt = fineSpan / fineSteps;
                for (int i = 1; i <= fineSteps; i++)
                {
                    StepRK2Pair(ref fp1, ref fv1, ref fp2, ref fv2, mu, fdt);
                    double d = (fp2 - fp1).magnitude;
                    if (d < bestD)
                    {
                        bestD = d;
                        bestT = bestBracketT + i * fdt;
                        bestRelSpd = (fv2 - fv1).magnitude;
                    }
                }
            }

            closestDistM = bestD;
            timeToClosestSec = bestT;
            minSelfAltM = minR1 - planetR;
            relSpeedAtCloseMs = IsFinite(bestRelSpd) ? bestRelSpd : 0.0;
            return IsFinite(closestDistM) && IsFinite(timeToClosestSec);
        }

        public static bool SolveRendezvousBurnDv(
            Planet planet,
            Double2 pSelf,
            Double2 vSelf,
            Double2 pTgt,
            Double2 vTgt,
            double hohmannDvGuess,
            double transferTimeSec,
            double safeFloorAltM,
            out double bestDvMs,
            out double closestDistM,
            out double timeToClosestSec)
        {
            bestDvMs = hohmannDvGuess;
            closestDistM = double.MaxValue;
            timeToClosestSec = transferTimeSec;

            if (planet == null || vSelf.sqrMagnitude < 1.0)
                return false;

            double mu = InterplanetaryMath.GetPlanetMu(planet);
            double planetR = Math.Max(1.0, planet.Radius);
            ComputeOrbitApPe(pTgt, vTgt, mu, planetR, out _, out _, out double tgtA);
            double targetAlt = (IsFinite(tgtA) && tgtA > planetR) ? (tgtA - planetR) : (pTgt.magnitude - planetR);
            double rTarget = planetR + targetAlt;
            double rNow = pSelf.magnitude;
            double selfAltNow = rNow - planetR;

            double aNeed = 0.5 * (rNow + rTarget);
            double vNeed = Math.Sqrt(Math.Max(1.0, mu * (2.0 / Math.Max(1.0, rNow) - 1.0 / Math.Max(1.0, aNeed))));
            double dvCross = vNeed - vSelf.magnitude;

            Double2 proUnit = vSelf / vSelf.magnitude;
            double horizon = Math.Max(120.0, transferTimeSec * 1.35);
            double lo, hi;
            if (hohmannDvGuess >= 0.0)
            {
                double crossPos = Math.Max(2.0, dvCross);
                double loGuess = Math.Min(hohmannDvGuess, crossPos);
                double hiGuess = Math.Max(hohmannDvGuess, crossPos);
                lo = Math.Max(2.0, loGuess * 0.65);
                hi = hiGuess * 1.45 + 18.0;
            }
            else
            {
                double crossNeg = Math.Min(-2.0, dvCross);
                double loGuess = Math.Min(hohmannDvGuess, crossNeg);
                double hiGuess = Math.Max(hohmannDvGuess, crossNeg);
                lo = loGuess * 1.45 - 18.0;
                hi = Math.Min(-2.0, hiGuess * 0.65);
            }

            double EvalDv(double dv, out double cDist, out double tClose)
            {
                Double2 dvVec = proUnit * dv;
                if (!SimulateOrbitalRendezvousIntercept(planet, pSelf, vSelf, pTgt, vTgt, dvVec, horizon, out cDist, out tClose, out double minAlt))
                    return 1e18;
                bool bound = ComputeOrbitApPe(pSelf, vSelf + dvVec, mu, planetR, out double apAlt, out double peAlt, out _);
                if (!bound)
                    return cDist + 1e12;
                if (minAlt <= safeFloorAltM || peAlt <= safeFloorAltM)
                    return cDist + 1e12 + (safeFloorAltM - Math.Min(minAlt, peAlt)) * 1000.0;
                if (hohmannDvGuess >= 0.0 && targetAlt > selfAltNow + 1000.0 && apAlt < targetAlt - 500.0)
                    return cDist + 1e9 + (targetAlt - 500.0 - apAlt) * 1000.0;
                if (hohmannDvGuess < 0.0 && targetAlt < selfAltNow - 1000.0 && peAlt > targetAlt + 500.0)
                    return cDist + 1e9 + (peAlt - (targetAlt + 500.0)) * 1000.0;
                return cDist;
            }

            double bestScore = double.MaxValue;
            double bestSampleDv = hohmannDvGuess;
            for (int i = 0; i <= 20; i++)
            {
                double dv = lo + (hi - lo) * (i / 20.0);
                double score = EvalDv(dv, out double cd, out double tc);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestSampleDv = dv;
                    closestDistM = cd;
                    timeToClosestSec = tc;
                }
            }

            double step = (hi - lo) / 10.0;
            double a = bestSampleDv - step;
            double b = bestSampleDv + step;
            const double phi = 0.6180339887498949;
            double x1 = b - phi * (b - a);
            double x2 = a + phi * (b - a);
            double f1 = EvalDv(x1, out _, out _);
            double f2 = EvalDv(x2, out _, out _);

            for (int iter = 0; iter < 14; iter++)
            {
                if (f1 < f2)
                {
                    b = x2; x2 = x1; f2 = f1;
                    x1 = b - phi * (b - a);
                    f1 = EvalDv(x1, out _, out _);
                }
                else
                {
                    a = x1; x1 = x2; f1 = f2;
                    x2 = a + phi * (b - a);
                    f2 = EvalDv(x2, out _, out _);
                }
            }

            bestDvMs = 0.5 * (a + b);
            SimulateOrbitalRendezvousIntercept(planet, pSelf, vSelf, pTgt, vTgt, proUnit * bestDvMs, horizon, out closestDistM, out timeToClosestSec, out _);
            return IsFinite(bestDvMs) && IsFinite(closestDistM);
        }

        public const double MaxTrimDvMs = 35.0;

        public static bool SolveRendezvousMidCourseTrim(
            Planet planet,
            Double2 pSelf,
            Double2 vSelf,
            Double2 pTgt,
            Double2 vTgt,
            double maxTimeSec,
            double safeFloorAltM,
            out Double2 bestDvVec,
            out double closestDistM,
            out double timeToClosestSec)
        {
            bestDvVec = Double2.zero;
            closestDistM = double.MaxValue;
            timeToClosestSec = maxTimeSec;

            if (planet == null || vSelf.sqrMagnitude < 1.0)
                return false;

            Double2 proUnit = vSelf / vSelf.magnitude;
            Double2 normUnit = new Double2(-proUnit.y, proUnit.x);
            double horizon = Math.Max(60.0, maxTimeSec * 1.30);

            double EvalVec(double dp, double dn, out double cDist, out double tClose)
            {
                Double2 dv = proUnit * dp + normUnit * dn;
                if (dv.magnitude > MaxTrimDvMs)
                {
                    cDist = double.MaxValue;
                    tClose = horizon;
                    return 1e18;
                }
                if (!SimulateOrbitalRendezvousIntercept(planet, pSelf, vSelf, pTgt, vTgt, dv, horizon, out cDist, out tClose, out double minAlt))
                    return 1e18;
                if (minAlt <= safeFloorAltM)
                    return cDist + 1e12 + (safeFloorAltM - minAlt) * 1000.0;
                return cDist;
            }

            double curP = 0.0, curN = 0.0;
            double bestScore = EvalVec(0.0, 0.0, out closestDistM, out timeToClosestSec);

            double[] steps = { 8.0, 3.0, 1.0, 0.3 };
            for (int s = 0; s < steps.Length; s++)
            {
                double h = steps[s];
                bool improved = true;
                int guard = 0;
                while (improved && guard++ < 8)
                {
                    improved = false;
                    double[,] dirs = { { h, 0 }, { -h, 0 }, { 0, h }, { 0, -h }, { h, h }, { h, -h }, { -h, h }, { -h, -h } };
                    for (int k = 0; k < 8; k++)
                    {
                        double np = curP + dirs[k, 0];
                        double nn = curN + dirs[k, 1];
                        double sc = EvalVec(np, nn, out double cd, out double tc);
                        if (sc < bestScore)
                        {
                            bestScore = sc;
                            curP = np;
                            curN = nn;
                            closestDistM = cd;
                            timeToClosestSec = tc;
                            improved = true;
                        }
                    }
                }
            }

            bestDvVec = proUnit * curP + normUnit * curN;
            double mag = bestDvVec.magnitude;
            if (mag > MaxTrimDvMs && mag > 1e-6)
                bestDvVec *= (MaxTrimDvMs / mag);

            if (!SimulateOrbitalRendezvousIntercept(planet, pSelf, vSelf, pTgt, vTgt, bestDvVec, horizon, out closestDistM, out timeToClosestSec, out double finalMinAlt))
                return false;
            if (finalMinAlt <= safeFloorAltM)
                return false;

            return IsFinite(bestDvVec) && IsFinite(closestDistM);
        }

        public static bool SolveShortArcOrbitalIntercept(
            Planet planet,
            Double2 pSelf,
            Double2 vSelf,
            Double2 pTgt,
            Double2 vTgt,
            double safeFloorAlt,
            double maxDvBudget,
            out Double2 bestDvVec,
            out double bestTofSec,
            out double predClosestDistM)
        {
            bestDvVec = Double2.zero;
            bestTofSec = 0.0;
            predClosestDistM = double.MaxValue;

            if (planet == null || !IsFinite(pSelf) || !IsFinite(vSelf) || !IsFinite(pTgt) || !IsFinite(vTgt) || vSelf.sqrMagnitude < 1.0)
                return false;

            double mu = InterplanetaryMath.GetPlanetMu(planet);
            double planetR = Math.Max(1.0, planet.Radius);
            if (!IsFinite(mu) || mu <= 1.0)
                return false;

            double rTgt = Math.Max(planetR + 500.0, pTgt.magnitude);
            double tOrb = 2.0 * Math.PI * Math.Sqrt((rTgt * rTgt * rTgt) / mu);
            if (ComputeOrbitApPe(pTgt, vTgt, mu, planetR, out _, out _, out double aTgt) && IsFinite(aTgt) && aTgt > planetR)
                tOrb = 2.0 * Math.PI * Math.Sqrt((aTgt * aTgt * aTgt) / mu);
            tOrb = Math.Max(300.0, tOrb);

            double dist = (pTgt - pSelf).magnitude;
            double[] candidateTofs;
            if (dist <= 25000.0)
            {
                double minT = Math.Min(55.0, 0.25 * tOrb);
                double maxT = Math.Max(minT + 10.0, 0.48 * tOrb);
                candidateTofs = new[]
                {
                    Math.Max(minT, Math.Min(maxT, 0.08 * tOrb)),
                    Math.Max(minT, Math.Min(maxT, 0.16 * tOrb)),
                    Math.Max(minT, Math.Min(maxT, 0.28 * tOrb)),
                    Math.Max(minT, Math.Min(maxT, 0.42 * tOrb))
                };
            }
            else
            {
                double minT = Math.Min(90.0, 0.30 * tOrb);
                double maxT = Math.Max(minT + 10.0, 0.55 * tOrb);
                candidateTofs = new[]
                {
                    Math.Max(minT, Math.Min(maxT, 0.25 * tOrb)),
                    Math.Max(minT, Math.Min(maxT, 0.38 * tOrb)),
                    Math.Max(minT, Math.Min(maxT, 0.50 * tOrb))
                };
            }

            Double2 e1 = vSelf / vSelf.magnitude;
            Double2 e2 = new Double2(-e1.y, e1.x);

            bool found = false;
            double bestScore = double.MaxValue;
            const double eps = 0.5;

            for (int c = 0; c < candidateTofs.Length; c++)
            {
                double tof = candidateTofs[c];
                PropagateRK2Single(pTgt, vTgt, mu, tof, out Double2 pTgtEnd, out _, out _);
                PropagateRK2Single(pSelf, vSelf, mu, tof, out Double2 pSelf0, out _, out _);

                Double2 dv = (pTgtEnd - pSelf0) / Math.Max(10.0, tof);
                double initCap = Math.Max(10.0, maxDvBudget * 1.2);
                if (dv.magnitude > initCap && dv.magnitude > 1e-6)
                    dv *= (initCap / dv.magnitude);

                for (int iter = 0; iter < 8; iter++)
                {
                    PropagateRK2Single(pSelf, vSelf + dv, mu, tof, out Double2 pEnd, out _, out _);
                    Double2 r = pTgtEnd - pEnd;
                    double err = r.magnitude;
                    if (!IsFinite(err) || err < 15.0)
                        break;

                    PropagateRK2Single(pSelf, vSelf + dv + e1 * eps, mu, tof, out Double2 pE1, out _, out _);
                    PropagateRK2Single(pSelf, vSelf + dv + e2 * eps, mu, tof, out Double2 pE2, out _, out _);

                    Double2 j1 = (pE1 - pEnd) / eps;
                    Double2 j2 = (pE2 - pEnd) / eps;
                    double det = j1.x * j2.y - j1.y * j2.x;
                    if (!IsFinite(det) || Math.Abs(det) < 1e-6)
                        break;

                    double d1 = (r.x * j2.y - r.y * j2.x) / det;
                    double d2 = (j1.x * r.y - j1.y * r.x) / det;
                    Double2 step = e1 * d1 + e2 * d2;
                    double stepMag = step.magnitude;
                    if (!IsFinite(stepMag) || stepMag < 1e-5)
                        break;
                    if (stepMag > 40.0)
                        step *= (40.0 / stepMag);

                    bool accepted = false;
                    double[] alphas = { 1.0, 0.5, 0.25 };
                    for (int aIdx = 0; aIdx < alphas.Length; aIdx++)
                    {
                        Double2 dvCand = dv + step * alphas[aIdx];
                        if (dvCand.magnitude > maxDvBudget * 1.35)
                            continue;
                        PropagateRK2Single(pSelf, vSelf + dvCand, mu, tof, out Double2 pCand, out _, out _);
                        double errCand = (pTgtEnd - pCand).magnitude;
                        if (IsFinite(errCand) && errCand < err)
                        {
                            dv = dvCand;
                            accepted = true;
                            break;
                        }
                    }
                    if (!accepted)
                        break;
                }

                double dvMag = dv.magnitude;
                if (!IsFinite(dvMag) || dvMag > maxDvBudget || dvMag < 0.05)
                    continue;

                if (!SimulateOrbitalRendezvousIntercept(planet, pSelf, vSelf, pTgt, vTgt, dv, tof * 1.15, out double cDist, out double tClose, out double minAlt))
                    continue;

                bool bound = ComputeOrbitApPe(pSelf, vSelf + dv, mu, planetR, out _, out double peAlt, out _);
                if (!bound || minAlt <= safeFloorAlt || peAlt <= safeFloorAlt)
                    continue;

                double score = cDist + dvMag * 8.0 + tClose * 0.15;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestDvVec = dv;
                    bestTofSec = tClose > 1.0 ? tClose : tof;
                    predClosestDistM = cDist;
                    found = true;
                }
            }

            return found && IsFinite(bestDvVec) && IsFinite(predClosestDistM);
        }

        public static void EstimateRelativeBraking(
            double relSpeed,
            double maxAccel,
            out double brakeTimeSec,
            out double brakeDistM)
        {
            double v = Math.Max(0.0, IsFinite(relSpeed) ? relSpeed : 0.0);
            double effAccel = Math.Max(0.25, (IsFinite(maxAccel) ? maxAccel : 0.0) * 0.75);
            brakeTimeSec = v / effAccel;
            brakeDistM = 0.5 * v * brakeTimeSec;
        }
    }
}

