using System;
using System.Collections.Generic;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.UI;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public static class FlightTerminationSystem
    {
        const int MinExplosions = 6;
        const int MaxExplosions = 10;

        static bool IsFuelOrTankPart(Part part)
        {
            if (part == null) return false;
            try
            {
                if (part.HasModule<ResourceModule>())
                    return true;
                string name = part.name ?? "";
                return name.IndexOf("fuel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       name.IndexOf("tank", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        static Vector3 GetPartWorldPos(Part part, Rocket fallbackRocket)
        {
            if (part != null && part.transform != null)
            {
                try
                {
                    if (part.centerOfMass != null)
                        return part.transform.TransformPoint((Vector3)part.centerOfMass.Value);
                }
                catch { }
                return part.transform.position;
            }

            if (fallbackRocket != null)
            {
                if (fallbackRocket.rb2d != null)
                    return (Vector3)fallbackRocket.rb2d.worldCenterOfMass;
                if (fallbackRocket.transform != null)
                    return fallbackRocket.transform.position;
            }
            return Vector3.zero;
        }

        public static bool TriggerFlightTerminationSystem(Rocket targetRocket)
        {
            if (targetRocket == null)
                return false;

            try
            {
                string rocketName = !string.IsNullOrEmpty(targetRocket.rocketName)
                    ? targetRocket.rocketName
                    : (!string.IsNullOrEmpty(targetRocket.name) ? targetRocket.name : "Rocket");

                double alt = 0.0;
                double spd = 0.0;
                try
                {
                    SfsReflectionHelper.ComputeOrbitalTelemetry(targetRocket, out alt, out _, out _, out _);
                    if (targetRocket.physics != null && targetRocket.physics.PhysicsMode && targetRocket.rb2d != null && WorldView.main != null)
                        spd = WorldView.ToGlobalVelocity(targetRocket.rb2d.linearVelocity).magnitude;
                    else if (targetRocket.location != null && !object.ReferenceEquals(targetRocket.location.velocity, null))
                        spd = targetRocket.location.velocity.Value.magnitude;
                }
                catch { }

                int partCount = (targetRocket.partHolder != null && targetRocket.partHolder.parts != null)
                    ? targetRocket.partHolder.parts.Count
                    : 0;

                for (int i = FlightComputerManager.ActiveComputers.Count - 1; i >= 0; i--)
                {
                    FlightComputer fc = FlightComputerManager.ActiveComputers[i];
                    if (fc == null) continue;
                    try
                    {
                        if (fc.GetControlledRocket() == targetRocket)
                            fc.AbortForFts(targetRocket);
                    }
                    catch { }
                }
                if (FlightComputer.ActiveInstance != null)
                {
                    try
                    {
                        if (FlightComputer.ActiveInstance.GetControlledRocket() == targetRocket)
                            FlightComputer.ActiveInstance.AbortForFts(targetRocket);
                    }
                    catch { }
                }

                try
                {
                    if (targetRocket.throttle != null)
                    {
                        targetRocket.throttle.throttlePercent.Value = 0f;
                        targetRocket.throttle.throttleOn.Value = false;
                    }
                    if (targetRocket.arrowkeys != null)
                    {
                        targetRocket.arrowkeys.turnAxis.Value = 0f;
                        targetRocket.arrowkeys.rcs.Value = false;
                    }
                }
                catch { }

                try
                {
                    if (MechazillaCatchClamp.TryGetActiveClamp(targetRocket, out MechazillaCatchClamp directClamp) && directClamp != null)
                        directClamp.ReleaseClamp();

                    for (int i = MechazillaCatchClamp.ActiveClamps.Count - 1; i >= 0; i--)
                    {
                        MechazillaCatchClamp c = MechazillaCatchClamp.ActiveClamps[i];
                        if (c == null) continue;
                        if (c.CatcherRocket == targetRocket || c.ClampedTower == targetRocket || c.PassThroughTower == targetRocket)
                            c.ReleaseClamp();
                    }
                }
                catch { }

                try
                {
                    List<Part> fuelParts = new List<Part>();
                    List<Part> otherParts = new List<Part>();

                    if (targetRocket.partHolder != null && targetRocket.partHolder.parts != null)
                    {
                        var allParts = targetRocket.partHolder.parts;
                        for (int i = 0; i < allParts.Count; i++)
                        {
                            Part p = allParts[i];
                            if (p == null) continue;
                            if (IsFuelOrTankPart(p))
                                fuelParts.Add(p);
                            else
                                otherParts.Add(p);
                        }
                    }

                    List<Part> candidateParts = new List<Part>(fuelParts);
                    if (candidateParts.Count < MinExplosions)
                    {
                        for (int i = 0; i < otherParts.Count; i++)
                            candidateParts.Add(otherParts[i]);
                    }

                    Vector2 spineAxis = (targetRocket.partHolder != null && targetRocket.partHolder.transform != null)
                        ? ((Vector2)targetRocket.partHolder.transform.up).normalized
                        : Vector2.up;
                    if (spineAxis.sqrMagnitude < 1e-4f)
                        spineAxis = Vector2.up;

                    candidateParts.Sort((a, b) =>
                    {
                        Vector2 pa = (Vector2)GetPartWorldPos(a, targetRocket);
                        Vector2 pb = (Vector2)GetPartWorldPos(b, targetRocket);
                        return Vector2.Dot(pa, spineAxis).CompareTo(Vector2.Dot(pb, spineAxis));
                    });

                    int spawned = 0;
                    if (candidateParts.Count > 0)
                    {
                        int desiredCount = Math.Min(MaxExplosions, Math.Max(MinExplosions, candidateParts.Count));
                        int sampleCount = Math.Min(desiredCount, candidateParts.Count);
                        for (int i = 0; i < sampleCount; i++)
                        {
                            int idx = sampleCount <= 1
                                ? 0
                                : (int)Math.Round(i * (candidateParts.Count - 1.0) / (sampleCount - 1.0));
                            idx = Math.Max(0, Math.Min(candidateParts.Count - 1, idx));
                            Part p = candidateParts[idx];
                            Vector3 worldPos = GetPartWorldPos(p, targetRocket);
                            float partMass = (p != null && p.mass != null) ? Math.Max(0.5f, p.mass.Value) : 4.0f;
                            float size = Mathf.Clamp(partMass * 0.25f + 2.0f, 1.8f, 5.5f);
                            try
                            {
                                EffectManager.CreateExplosion(worldPos, size);
                                spawned++;
                            }
                            catch { }
                        }
                    }

                    Vector3 centerFallback = targetRocket.rb2d != null
                        ? (Vector3)targetRocket.rb2d.worldCenterOfMass
                        : (targetRocket.transform != null ? targetRocket.transform.position : Vector3.zero);
                    while (spawned < MinExplosions)
                    {
                        float offsetAlong = (spawned - (MinExplosions - 1) * 0.5f) * 1.4f;
                        Vector3 jitter = new Vector3(spineAxis.x * offsetAlong, spineAxis.y * offsetAlong, 0f);
                        try { EffectManager.CreateExplosion(centerFallback + jitter, 2.4f); } catch { }
                        spawned++;
                    }
                }
                catch { }

                try
                {
                    RocketManager.DestroyRocket(targetRocket, DestructionReason.Intentional);
                }
                catch
                {
                    if (targetRocket != null && targetRocket.gameObject != null)
                        UnityEngine.Object.Destroy(targetRocket.gameObject);
                }

                Debug.Log($"[SFSFlightProgram][FTS] Flight Termination System triggered on '{rocketName}' | Alt={alt:0}m | Spd={spd:0.0}m/s | Parts={partCount}");
                try
                {
                    MsgDrawer.main?.Log(Localization.T(
                        $"FTS DIAKTIFKAN: {rocketName} dihancurkan!",
                        $"FTS TERMINATED: {rocketName}"));
                }
                catch { }

                FlightMonitorUI.RefreshDisplay();
                return true;
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FTS_Trigger", "FlightTerminationSystem.TriggerFlightTerminationSystem error", ex);
                return false;
            }
        }
    }
}

