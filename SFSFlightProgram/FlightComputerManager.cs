using System;
using System.Collections;
using System.Collections.Generic;
using SFS.Parts;
using SFS.UI;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public class FlightComputerManager : MonoBehaviour
    {
        public static FlightComputerManager Instance { get; private set; }
        public static readonly List<FlightComputer> ActiveComputers = new List<FlightComputer>();

        Coroutine initRoutine;
        double lastObservedWorldTime = double.NaN;
        Rocket lastObservedPlayerRocket;
        bool hasCompletedInitialLaunchObservation = false;
        int lastRevertHandledFrame = -1;
        float uiRefreshTimer = 0f;
        float visualCullTimer = 0f;
        static int globalSeparationEventLogCounter = 0;
        static int lastGlobalSepLogFrame = -1;

        readonly List<ProbeProgramLink> pendingUnmatchedLinks = new List<ProbeProgramLink>();
        Rocket pendingLaunchReferenceRocket;
        float launchBindStartTime = -999f;
        float nextDeferredBindCheckTime = -999f;
        int lastLaunchpadPartTotal = -1;
        int lastLaunchpadRocketCount = -1;

        struct LaunchpadProbeEntry
        {
            public Part ProbePart;
            public Rocket OwnerRocket;
            public float StackRelX;
            public float StackRelY;
            public float OwnRelX;
            public float OwnRelY;
            public bool IsOnLaunchedRocket;
        }

        struct SavedRendererState
        {
            public Renderer Renderer;
            public bool WasEnabled;
        }

        struct SavedParticleState
        {
            public ParticleSystem Particle;
            public bool WasEmissionEnabled;
        }

        struct SavedAudioState
        {
            public AudioSource Audio;
            public bool WasMuted;
        }

        class CachedRemoteVisuals
        {
            public bool VisualsHidden;
            public readonly List<SavedRendererState> Renderers = new List<SavedRendererState>();
            public readonly List<SavedParticleState> Particles = new List<SavedParticleState>();
            public readonly List<SavedAudioState> AudioSources = new List<SavedAudioState>();
        }

        readonly Dictionary<Rocket, CachedRemoteVisuals> remoteCulledVisuals = new Dictionary<Rocket, CachedRemoteVisuals>();

        public static bool IsRocketVisuallyCulled(Rocket rocket)
        {
            return Instance != null && rocket != null &&
                   Instance.remoteCulledVisuals.TryGetValue(rocket, out CachedRemoteVisuals cache) &&
                   cache != null && cache.VisualsHidden;
        }

        public static void SyncPiPVisualExclusion()
        {
            if (Instance == null || Instance.remoteCulledVisuals.Count == 0)
                return;

            foreach (var kvp in Instance.remoteCulledVisuals)
            {
                Rocket r = kvp.Key;
                CachedRemoteVisuals cache = kvp.Value;
                if (r == null || cache == null) continue;
                bool wantHidden = !DualCamWindow.IsObservingRocket(r);
                if (cache.VisualsHidden != wantHidden)
                    SetCachedRenderAndParticlesHidden(cache, wantHidden);
            }
        }
        readonly HashSet<Rocket> keepAliveTrackedRockets = new HashSet<Rocket>();

        struct ProbeMatchCandidate
        {
            public int LinkIndex;
            public int ProbeIndex;
            public float Distance;
        }

        public static int ActiveComputerCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < ActiveComputers.Count; i++)
                {
                    if (ActiveComputers[i] != null)
                        count++;
                }
                return count;
            }
        }

        public static void GetComputerCounts(out int totalCount, out int armedCount)
        {
            totalCount = 0;
            armedCount = 0;
            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null) continue;
                totalCount++;
                if (fc.IsArmedWaiting)
                    armedCount++;
            }
        }

        public static bool HasControlAuthority(FlightComputer requester, Rocket rocket)
        {
            if (requester == null || rocket == null || requester.IsArmedWaiting || !requester.IsRunning)
                return false;

            int requesterIndex = ActiveComputers.IndexOf(requester);
            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer other = ActiveComputers[i];
                if (other == null || other == requester) continue;
                if (!other.IsRunning || other.IsArmedWaiting) continue;
                if (other.GetControlledRocket() != rocket) continue;

                if (!other.HasFinishedProgram && requester.HasFinishedProgram)
                    return false;
                if (other.HasFinishedProgram && !requester.HasFinishedProgram)
                    continue;

                if (other.IsPrimaryComputer && !requester.IsPrimaryComputer)
                    return false;
                if (other.IsPrimaryComputer == requester.IsPrimaryComputer && requesterIndex >= 0 && i < requesterIndex)
                    return false;
            }

            return true;
        }

        public static FlightComputer GetComputerForRocket(Rocket rocket)
        {
            if (rocket == null) return null;

            FlightComputer bestRunningActive = null;
            FlightComputer bestRunningHold = null;
            FlightComputer bestNonArmed = null;
            FlightComputer bestArmed = null;
            FlightComputer bestFallback = null;

            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null) continue;
                Rocket controlled = fc.GetControlledRocket();
                if (controlled != rocket) continue;

                if (!fc.IsArmedWaiting)
                {
                    if (fc.IsRunning && !fc.HasFinishedProgram)
                    {
                        if (bestRunningActive == null || (!bestRunningActive.IsPrimaryComputer && fc.IsPrimaryComputer))
                            bestRunningActive = fc;
                    }
                    else if (fc.StatusState == FlightComputer.MonitorStatusState.Running ||
                             fc.StatusState == FlightComputer.MonitorStatusState.Hold)
                    {
                        if (bestRunningHold == null || (!bestRunningHold.IsPrimaryComputer && fc.IsPrimaryComputer))
                            bestRunningHold = fc;
                    }
                    else if (bestNonArmed == null)
                    {
                        bestNonArmed = fc;
                    }
                }
                else if (bestArmed == null)
                {
                    bestArmed = fc;
                }

                if (bestFallback == null)
                    bestFallback = fc;
            }

            if (bestRunningActive != null) return bestRunningActive;
            if (bestRunningHold != null) return bestRunningHold;
            if (bestNonArmed != null) return bestNonArmed;
            if (bestArmed != null) return bestArmed;
            return bestFallback;
        }

        public static FlightComputer GetOrCreateAdHocComputerForRocket(Rocket rocket)
        {
            if (rocket == null) return null;
            FlightComputer existing = GetComputerForRocket(rocket);
            if (existing != null) return existing;

            GameObject go = new GameObject("SFSFlightComputer_ManualWP");
            FlightComputer fc = go.AddComponent<FlightComputer>();
            ActiveComputers.Add(fc);
            fc.InitializeAdHocForRocket(rocket);
            return fc;
        }

        public static bool AnyActiveComputerNeedsRealtime()
        {
            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc != null && fc.NeedsRealtimePhysics())
                    return true;
            }
            return false;
        }

        static bool IsComputerFinishedForTimewarp(FlightComputer fc)
        {
            if (fc == null || fc.HasFinishedProgram)
                return true;

            Rocket r = fc.GetControlledRocket();
            if (r == null)
                return true;

            if (fc.IsAutoLandCompleted &&
                (!fc.IsRunning || fc.RemoteTouchdownCompleted || FlightComputer.IsRocketStationaryOnSurfaceStatic(r)))
            {
                return true;
            }

            if (!fc.IsArmedWaiting &&
                FlightComputer.IsRocketStationaryOnSurfaceStatic(r) &&
                (!fc.IsRunning || fc.HasFinishedProgram))
            {
                return true;
            }

            return false;
        }

        public static bool AnyOtherComputerNeedsRealtime(FlightComputer caller)
        {
            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null || fc == caller)
                    continue;
                if (IsComputerFinishedForTimewarp(fc))
                    continue;
                if (fc.NeedsBackgroundPhysicsKeepAliveForSelf() || fc.NeedsRealtimePhysics())
                    return true;
            }
            return false;
        }

        public static bool ShouldClampTimewarpToPhysics3x()
        {
            int physActiveCount = 0;

            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (IsComputerFinishedForTimewarp(fc))
                    continue;

                Rocket r = fc.GetControlledRocket();
                if (r == null)
                    continue;

                bool needsRealtime = fc.NeedsRealtimePhysics();
                if (needsRealtime)
                    return true;

                bool needsPhys = fc.NeedsBackgroundPhysicsKeepAliveForSelf();
                if (!FlightComputer.IsPlayerFocusedRocket(r) && needsPhys)
                    return true;

                if (needsPhys)
                {
                    physActiveCount++;
                    if (physActiveCount >= 2)
                        return true;
                }
            }

            return false;
        }

        public static bool NeedsBackgroundPhysicsKeepAlive(Rocket rocket)
        {
            if (rocket == null)
                return false;

            if (MechazillaCatchCoordinator.IsTowerNeededInPhysics(rocket))
                return true;

            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null)
                    continue;

                if (fc.GetNeededLandingPadRocket() == rocket)
                    return true;

                if (!fc.NeedsBackgroundPhysicsKeepAliveForSelf())
                    continue;

                if (fc.GetControlledRocket() == rocket)
                    return true;
            }

            return false;
        }

        internal static bool TryGetKeepAliveRocketForLoader(WorldLoader loader, out Rocket rocket)
        {
            rocket = null;
            if (loader == null)
                return false;

            if (MechazillaCatchCoordinator.TryGetNeededTowerForLoader(loader, out rocket))
                return true;

            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null)
                    continue;

                Rocket neededPad = fc.GetNeededLandingPadRocket();
                if (neededPad != null && neededPad.physics != null && neededPad.physics.loader == loader)
                {
                    rocket = neededPad;
                    return true;
                }

                if (!fc.NeedsBackgroundPhysicsKeepAliveForSelf())
                    continue;

                Rocket r = fc.GetControlledRocket();
                if (r != null && r.physics != null && r.physics.loader == loader)
                {
                    rocket = r;
                    return true;
                }
            }

            return false;
        }

        public static void NotifySeparationEvent(
            Rocket sourceRocket,
            Part triggerPart = null,
            bool isFairingSplit = false,
            bool isRocketSplit = false,
            string source = "Unknown")
        {
            try
            {
                if (ActiveComputers.Count == 0)
                    return;

                if (!isFairingSplit && lastGlobalSepLogFrame != Time.frameCount)
                {
                    lastGlobalSepLogFrame = Time.frameCount;
                    globalSeparationEventLogCounter++;
                    int rCount = (GameManager.main != null && GameManager.main.rockets != null)
                        ? GameManager.main.rockets.Count
                        : 0;
                    Debug.Log($"[SFSFlightProgram][Sep] Event #{globalSeparationEventLogCounter}: source={source} | rockets={rCount}");
                }

                Rocket effectiveSource = sourceRocket;
                if (effectiveSource == null && triggerPart != null)
                    effectiveSource = FlightComputer.ResolveRocketForPartStatic(triggerPart);

                for (int i = 0; i < ActiveComputers.Count; i++)
                {
                    FlightComputer fc = ActiveComputers[i];
                    if (fc == null) continue;

                    fc.RefreshSeparationStatus(null);
                    if (effectiveSource == null || fc.WasInvolvedWithRocketOrSeparated(effectiveSource))
                        fc.MarkSeparationEventDetected(isFairingSplit, isRocketSplit);
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FCM_NotifySep", "FlightComputerManager.NotifySeparationEvent error", ex);
            }
        }

        public static void NotifyPureFairingSplit(Rocket sourceRocket)
        {
            try
            {
                for (int i = 0; i < ActiveComputers.Count; i++)
                {
                    FlightComputer fc = ActiveComputers[i];
                    if (fc == null) continue;
                    if (sourceRocket == null || fc.WasInvolvedWithRocketOrSeparated(sourceRocket))
                        fc.MarkPureFairingSplitDetected();
                }
            }
            catch { }
        }

        void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Instance.CleanupAllComputers();
                UnityEngine.Object.Destroy(Instance.gameObject);
            }
            Instance = this;
        }

        void Start()
        {
            try
            {
                lastObservedWorldTime = FlightComputer.GetCurrentWorldTimeStatic();
                lastObservedPlayerRocket = FlightComputer.GetActivePlayerRocket();
                if (lastObservedPlayerRocket != null)
                    hasCompletedInitialLaunchObservation = true;

                if (GetComponent<DualCamWindow>() == null)
                    gameObject.AddComponent<DualCamWindow>();

                BeginInitializeForLaunch();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FCM_Start", "FlightComputerManager.Start error", ex);
            }
        }

        void OnDestroy()
        {
            try
            {
                CleanupAllComputers();
                if (Instance == this)
                    Instance = null;
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FCM_OnDestroy", "FlightComputerManager.OnDestroy error", ex);
            }
        }

        void CleanupAllComputers()
        {
            if (initRoutine != null)
            {
                StopCoroutine(initRoutine);
                initRoutine = null;
            }

            RestoreAllRocketVisuals();
            DualCamWindow.ResetForNewFlight();
            AutoLandWaypointUI.CloseGUI();
            AutoLandWaypointScanner.ClearCaches();
            MechazillaCatchCoordinator.ClearAll();
            MechazillaCatchClamp.ClearAll();

            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null) continue;
                try { fc.ShutdownCleanly(); } catch { }
                try { UnityEngine.Object.Destroy(fc.gameObject); } catch { }
            }
            ActiveComputers.Clear();
            keepAliveTrackedRockets.Clear();
            pendingUnmatchedLinks.Clear();
            pendingLaunchReferenceRocket = null;
            launchBindStartTime = -999f;
            nextDeferredBindCheckTime = -999f;
            lastLaunchpadPartTotal = -1;
            lastLaunchpadRocketCount = -1;
            globalSeparationEventLogCounter = 0;
            lastGlobalSepLogFrame = -1;
        }

        public void BeginInitializeForLaunch()
        {
            CleanupAllComputers();
            initRoutine = StartCoroutine(InitializeForLaunchCoroutine());
        }

        IEnumerator InitializeForLaunchCoroutine()
        {
            float waitElapsed = 0f;
            bool loggedWaitWarn = false;
            bool loggedUnboundDiag = false;

            while (FlightComputer.GetActivePlayerRocket() == null)
            {
                waitElapsed += Time.unscaledDeltaTime;
                if (waitElapsed > 1.5f && !loggedWaitWarn)
                {
                    loggedWaitWarn = true;
                    Debug.LogWarning("[SFSFlightProgram] FlightComputerManager waiting for active rocket (PlayerController.main.player.Value is null)");
                }
                if (waitElapsed > 2.5f && !loggedUnboundDiag)
                {
                    loggedUnboundDiag = true;
                    try
                    {
                        if (GameManager.main != null && GameManager.main.rockets != null && GameManager.main.rockets.Count == 1)
                        {
                            Rocket candidate = GameManager.main.rockets[0];
                            string rName = candidate != null
                                ? (!string.IsNullOrEmpty(candidate.rocketName) ? candidate.rocketName : candidate.name)
                                : "null";
                            int pCount = (candidate != null && candidate.partHolder != null && candidate.partHolder.parts != null)
                                ? candidate.partHolder.parts.Count
                                : -1;
                            Debug.LogWarning($"[SFSFlightProgram] Diagnostic: GameManager.main.rockets.Count == 1 ('{rName}', {pCount} parts) while PlayerController.main.player.Value is unbound.");
                        }
                    }
                    catch { }
                }
                yield return null;
            }

            Rocket launchedRocket = FlightComputer.GetActivePlayerRocket();
            lastObservedPlayerRocket = launchedRocket;
            lastObservedWorldTime = FlightComputer.GetCurrentWorldTimeStatic();
            if (launchedRocket != null)
                hasCompletedInitialLaunchObservation = true;

            SpawnComputersForLaunchedRocket(launchedRocket);
            initRoutine = null;
            FlightMonitorUI.RefreshDisplay();
        }

        void SpawnComputersForLaunchedRocket(Rocket launchedRocket)
        {
            if (launchedRocket == null) return;

            List<ProbeProgramLink> validLinks = new List<ProbeProgramLink>();
            for (int i = 0; i < ProbeLinkManager.Links.Count; i++)
            {
                ProbeProgramLink link = ProbeLinkManager.Links[i];
                if (link != null && ProbeLinkManager.CountCommands(link.ProgramGroups) > 0)
                    validLinks.Add(link);
            }

            if (validLinks.Count > 0)
            {
                SpawnProbeLinkedComputers(launchedRocket, validLinks);
            }
            else if (ProgramStorage.GetTotalCommandCount() > 0)
            {
                SpawnLegacyComputer(launchedRocket);
            }
        }

        static bool TryGetRocketDistanceBetween(Rocket a, Rocket b, out double distanceMeters)
        {
            distanceMeters = double.MaxValue;
            if (a == null || b == null) return false;
            if (a == b)
            {
                distanceMeters = 0.0;
                return true;
            }

            try
            {
                if (a.location != null && b.location != null &&
                    !object.ReferenceEquals(a.location.planet, null) &&
                    !object.ReferenceEquals(b.location.planet, null) &&
                    !object.ReferenceEquals(a.location.position, null) &&
                    !object.ReferenceEquals(b.location.position, null))
                {
                    var pA = a.location.planet.Value;
                    var pB = b.location.planet.Value;
                    if (pA != null && pB != null && pA != pB)
                        return false;

                    Double2 posA = (a.physics != null && a.physics.PhysicsMode && a.rb2d != null && WorldView.main != null)
                        ? WorldView.ToGlobalPosition(a.rb2d.worldCenterOfMass)
                        : a.location.position.Value;
                    Double2 posB = (b.physics != null && b.physics.PhysicsMode && b.rb2d != null && WorldView.main != null)
                        ? WorldView.ToGlobalPosition(b.rb2d.worldCenterOfMass)
                        : b.location.position.Value;
                    distanceMeters = (posA - posB).magnitude;
                    return !double.IsNaN(distanceMeters) && !double.IsInfinity(distanceMeters);
                }
            }
            catch { }

            try
            {
                if (a.transform != null && b.transform != null)
                {
                    distanceMeters = Vector2.Distance(a.transform.position, b.transform.position);
                    return !double.IsNaN(distanceMeters) && !double.IsInfinity(distanceMeters);
                }
            }
            catch { }

            return false;
        }

        static List<Rocket> CollectLaunchpadRockets(Rocket launchedRocket, out int totalParts)
        {
            List<Rocket> result = new List<Rocket>();
            totalParts = 0;
            if (launchedRocket == null)
                return result;

            result.Add(launchedRocket);
            if (launchedRocket.partHolder != null && launchedRocket.partHolder.parts != null)
                totalParts += launchedRocket.partHolder.parts.Count;

            if (GameManager.main != null && GameManager.main.rockets != null)
            {
                var allRockets = GameManager.main.rockets;
                for (int i = 0; i < allRockets.Count; i++)
                {
                    Rocket r = allRockets[i];
                    if (r == null || r == launchedRocket) continue;
                    if (r.partHolder == null || r.partHolder.parts == null || r.partHolder.parts.Count == 0) continue;
                    if (TryGetRocketDistanceBetween(launchedRocket, r, out double distM) && distM <= 250.0)
                    {
                        result.Add(r);
                        totalParts += r.partHolder.parts.Count;
                    }
                }
            }

            return result;
        }

        static List<LaunchpadProbeEntry> CollectLaunchpadProbes(
            Rocket launchedRocket,
            List<Rocket> launchpadRockets,
            HashSet<Part> excludedProbes)
        {
            List<LaunchpadProbeEntry> entries = new List<LaunchpadProbeEntry>();
            if (launchedRocket == null || launchpadRockets == null || launchpadRockets.Count == 0)
                return entries;

            Transform stackRefTransform = launchedRocket.partHolder != null
                ? launchedRocket.partHolder.transform
                : launchedRocket.transform;

            float ownMinX = float.MaxValue;
            float ownMinY = float.MaxValue;
            if (launchedRocket.partHolder != null && launchedRocket.partHolder.parts != null)
            {
                var ownParts = launchedRocket.partHolder.parts;
                for (int i = 0; i < ownParts.Count; i++)
                {
                    Part p = ownParts[i];
                    if (p == null || p.transform == null) continue;
                    Vector3 lp = p.transform.localPosition;
                    if (!float.IsNaN(lp.x) && !float.IsInfinity(lp.x) && lp.x < ownMinX) ownMinX = lp.x;
                    if (!float.IsNaN(lp.y) && !float.IsInfinity(lp.y) && lp.y < ownMinY) ownMinY = lp.y;
                }
            }
            if (ownMinX == float.MaxValue) ownMinX = 0f;
            if (ownMinY == float.MaxValue) ownMinY = 0f;

            float stackMinX = float.MaxValue;
            float stackMinY = float.MaxValue;
            for (int rIdx = 0; rIdx < launchpadRockets.Count; rIdx++)
            {
                Rocket r = launchpadRockets[rIdx];
                if (r == null || r.partHolder == null || r.partHolder.parts == null) continue;
                var parts = r.partHolder.parts;
                for (int i = 0; i < parts.Count; i++)
                {
                    Part p = parts[i];
                    if (p == null || p.transform == null) continue;
                    Vector3 sp = stackRefTransform != null
                        ? stackRefTransform.InverseTransformPoint(p.transform.position)
                        : p.transform.localPosition;
                    if (!float.IsNaN(sp.x) && !float.IsInfinity(sp.x) && sp.x < stackMinX) stackMinX = sp.x;
                    if (!float.IsNaN(sp.y) && !float.IsInfinity(sp.y) && sp.y < stackMinY) stackMinY = sp.y;
                }
            }
            if (stackMinX == float.MaxValue) stackMinX = 0f;
            if (stackMinY == float.MaxValue) stackMinY = 0f;

            for (int rIdx = 0; rIdx < launchpadRockets.Count; rIdx++)
            {
                Rocket r = launchpadRockets[rIdx];
                if (r == null || r.partHolder == null || r.partHolder.parts == null) continue;
                bool isLaunched = (r == launchedRocket);
                var parts = r.partHolder.parts;
                for (int i = 0; i < parts.Count; i++)
                {
                    Part p = parts[i];
                    if (p == null || p.transform == null) continue;
                    if (excludedProbes != null && excludedProbes.Contains(p)) continue;
                    if (!ProbeLinkManager.IsControllableProbePart(p)) continue;

                    Vector3 sp = stackRefTransform != null
                        ? stackRefTransform.InverseTransformPoint(p.transform.position)
                        : p.transform.localPosition;
                    if (float.IsNaN(sp.x) || float.IsNaN(sp.y) || float.IsInfinity(sp.x) || float.IsInfinity(sp.y))
                        continue;

                    Vector3 lp = p.transform.localPosition;
                    float ownRelX = (!float.IsNaN(lp.x) && !float.IsInfinity(lp.x)) ? (lp.x - ownMinX) : (sp.x - stackMinX);
                    float ownRelY = (!float.IsNaN(lp.y) && !float.IsInfinity(lp.y)) ? (lp.y - ownMinY) : (sp.y - stackMinY);

                    entries.Add(new LaunchpadProbeEntry
                    {
                        ProbePart = p,
                        OwnerRocket = r,
                        StackRelX = sp.x - stackMinX,
                        StackRelY = sp.y - stackMinY,
                        OwnRelX = ownRelX,
                        OwnRelY = ownRelY,
                        IsOnLaunchedRocket = isLaunched
                    });
                }
            }

            return entries;
        }

        static void AssignLaunchpadProbeLinksPass(
            List<ProbeProgramLink> links,
            List<LaunchpadProbeEntry> probes,
            bool launchedOnly,
            bool useOwnRel,
            bool requireNameMatch,
            float maxDist,
            int[] matchedProbeIndexByLink,
            bool[] usedProbe)
        {
            List<ProbeMatchCandidate> candidates = new List<ProbeMatchCandidate>();

            for (int l = 0; l < links.Count; l++)
            {
                if (matchedProbeIndexByLink[l] >= 0) continue;
                ProbeProgramLink link = links[l];
                if (link == null) continue;
                string linkNorm = ProbeLinkManager.NormalizePartName(link.PartName);

                for (int p = 0; p < probes.Count; p++)
                {
                    if (usedProbe[p]) continue;
                    LaunchpadProbeEntry entry = probes[p];
                    if (entry.ProbePart == null) continue;
                    if (launchedOnly && !entry.IsOnLaunchedRocket) continue;

                    if (requireNameMatch && !string.IsNullOrEmpty(linkNorm))
                    {
                        string probeNorm = ProbeLinkManager.NormalizePartName(entry.ProbePart.name);
                        if (!string.Equals(probeNorm, linkNorm, StringComparison.OrdinalIgnoreCase))
                            continue;
                    }

                    float px = useOwnRel ? entry.OwnRelX : entry.StackRelX;
                    float py = useOwnRel ? entry.OwnRelY : entry.StackRelY;
                    float dx = px - link.RelX;
                    float dy = py - link.RelY;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    if (!float.IsNaN(dist) && !float.IsInfinity(dist) && dist <= maxDist)
                    {
                        candidates.Add(new ProbeMatchCandidate
                        {
                            LinkIndex = l,
                            ProbeIndex = p,
                            Distance = dist
                        });
                    }
                }
            }

            candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));

            for (int c = 0; c < candidates.Count; c++)
            {
                ProbeMatchCandidate cand = candidates[c];
                if (matchedProbeIndexByLink[cand.LinkIndex] >= 0 || usedProbe[cand.ProbeIndex])
                    continue;

                matchedProbeIndexByLink[cand.LinkIndex] = cand.ProbeIndex;
                usedProbe[cand.ProbeIndex] = true;
            }
        }

        static void MatchLaunchpadProbeLinksMultiPass(
            List<ProbeProgramLink> links,
            List<LaunchpadProbeEntry> probes,
            int[] matchedProbeIndexByLink,
            bool[] usedProbe)
        {
            AssignLaunchpadProbeLinksPass(links, probes, launchedOnly: true, useOwnRel: true, requireNameMatch: true, maxDist: 0.6f, matchedProbeIndexByLink, usedProbe);
            AssignLaunchpadProbeLinksPass(links, probes, launchedOnly: true, useOwnRel: true, requireNameMatch: true, maxDist: 1.5f, matchedProbeIndexByLink, usedProbe);

            AssignLaunchpadProbeLinksPass(links, probes, launchedOnly: false, useOwnRel: false, requireNameMatch: true, maxDist: 2.0f, matchedProbeIndexByLink, usedProbe);
            AssignLaunchpadProbeLinksPass(links, probes, launchedOnly: false, useOwnRel: false, requireNameMatch: true, maxDist: 6.5f, matchedProbeIndexByLink, usedProbe);
            AssignLaunchpadProbeLinksPass(links, probes, launchedOnly: false, useOwnRel: false, requireNameMatch: false, maxDist: 6.5f, matchedProbeIndexByLink, usedProbe);

            AssignLaunchpadProbeLinksPass(links, probes, launchedOnly: false, useOwnRel: false, requireNameMatch: true, maxDist: 20.0f, matchedProbeIndexByLink, usedProbe);
        }

        void SyncSiblingProbesAcrossActiveComputers()
        {
            List<Part> allBoundProbes = new List<Part>();
            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc != null && fc.BoundProbePart != null && !allBoundProbes.Contains(fc.BoundProbePart))
                    allBoundProbes.Add(fc.BoundProbePart);
            }

            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null) continue;
                List<Part> siblings = new List<Part>();
                for (int j = 0; j < allBoundProbes.Count; j++)
                {
                    Part p = allBoundProbes[j];
                    if (p != null && p != fc.BoundProbePart)
                        siblings.Add(p);
                }
                fc.UpdateSiblingLinkedProbes(siblings);
            }
        }

        void SpawnProbeLinkedComputers(Rocket launchedRocket, List<ProbeProgramLink> validLinks)
        {
            pendingUnmatchedLinks.Clear();
            pendingLaunchReferenceRocket = launchedRocket;

            List<Rocket> launchpadRockets = CollectLaunchpadRockets(launchedRocket, out int totalStackParts);
            List<LaunchpadProbeEntry> probeEntries = CollectLaunchpadProbes(launchedRocket, launchpadRockets, null);

            int[] matchedProbeIndexByLink = new int[validLinks.Count];
            for (int i = 0; i < matchedProbeIndexByLink.Length; i++)
                matchedProbeIndexByLink[i] = -1;
            bool[] usedProbe = new bool[probeEntries.Count];

            MatchLaunchpadProbeLinksMultiPass(validLinks, probeEntries, matchedProbeIndexByLink, usedProbe);

            List<int> matchedLinkIndices = new List<int>();
            List<Part> allMatchedProbes = new List<Part>();
            for (int i = 0; i < validLinks.Count; i++)
            {
                if (matchedProbeIndexByLink[i] >= 0)
                {
                    matchedLinkIndices.Add(i);
                    allMatchedProbes.Add(probeEntries[matchedProbeIndexByLink[i]].ProbePart);
                }
                else
                {
                    ProbeProgramLink missed = validLinks[i];
                    pendingUnmatchedLinks.Add(missed);
                    CompatLog.WarnThrottled(
                        $"ProbeMatchDeferred_{missed.LinkId}",
                        $"Deferring unmatched linked probe '{missed.PartName}' ({missed.ProgramName}) at ({missed.RelX:0.0}, {missed.RelY:0.0}) — will retry for 4s as launchpad rockets finish spawning/docking.");
                }
            }

            if (pendingUnmatchedLinks.Count > 0)
            {
                launchBindStartTime = Time.unscaledTime;
                nextDeferredBindCheckTime = Time.unscaledTime + 0.20f;
                lastLaunchpadPartTotal = totalStackParts;
                lastLaunchpadRocketCount = launchpadRockets.Count;
            }
            else
            {
                launchBindStartTime = -999f;
                nextDeferredBindCheckTime = -999f;
            }

            if (matchedLinkIndices.Count == 0)
            {
                if (pendingUnmatchedLinks.Count == 0)
                {
                    string warn = Localization.T(
                        "Tidak ada Probe yang cocok dengan link di roket ini!",
                        "No Probes on this rocket matched any linked program!");
                    Debug.LogWarning("[SFSFlightProgram] " + warn);
                    try { MsgDrawer.main?.Log(warn); } catch { }
                }
                return;
            }

            int primarySlot = 0;
            for (int k = 0; k < matchedLinkIndices.Count; k++)
            {
                ProbeProgramLink cand = validLinks[matchedLinkIndices[k]];
                if (cand.StartTrigger == ProbeStartTrigger.OnLaunch)
                {
                    primarySlot = k;
                    break;
                }
            }

            List<FlightComputer> createdComputers = new List<FlightComputer>(matchedLinkIndices.Count);
            for (int k = 0; k < matchedLinkIndices.Count; k++)
            {
                ProbeProgramLink link = validLinks[matchedLinkIndices[k]];
                GameObject go = new GameObject($"SFSFlightComputer_{k}_{link.PartName}");
                FlightComputer fc = go.AddComponent<FlightComputer>();
                ActiveComputers.Add(fc);
                createdComputers.Add(fc);
            }

            FlightComputer primaryComputer = createdComputers[primarySlot];
            LaunchpadProbeEntry primaryEntry = probeEntries[matchedProbeIndexByLink[matchedLinkIndices[primarySlot]]];
            Part masterProbePart = primaryEntry.ProbePart;
            ProbeProgramLink primaryLink = validLinks[matchedLinkIndices[primarySlot]];

            for (int k = 0; k < matchedLinkIndices.Count; k++)
            {
                int linkIdx = matchedLinkIndices[k];
                ProbeProgramLink link = validLinks[linkIdx];
                LaunchpadProbeEntry entry = probeEntries[matchedProbeIndexByLink[linkIdx]];
                Part matchedProbe = entry.ProbePart;
                Rocket ownerRocket = entry.OwnerRocket ?? launchedRocket;
                int ownerPartCount = (ownerRocket != null && ownerRocket.partHolder != null && ownerRocket.partHolder.parts != null)
                    ? ownerRocket.partHolder.parts.Count
                    : 0;
                FlightComputer fc = createdComputers[k];
                bool isPrimary = (k == primarySlot);

                ProbeStartTrigger effectiveTrigger = link.StartTrigger;
                if (!isPrimary && effectiveTrigger == ProbeStartTrigger.OnLaunch)
                {
                    effectiveTrigger = ProbeStartTrigger.OnSeparation;
                    Debug.LogWarning(
                        $"[SFSFlightProgram] Auto-Guard Anti-Conflict: '{link.ProgramName}' on '{link.PartName}' was also set to OnLaunch alongside primary '{primaryLink.ProgramName}'. Forcing runtime mode to OnSeparation (ARMED).");
                }

                List<Part> siblings = new List<Part>();
                for (int j = 0; j < allMatchedProbes.Count; j++)
                {
                    Part p = allMatchedProbes[j];
                    if (p != null && p != matchedProbe)
                        siblings.Add(p);
                }

                string ownerName = ownerRocket != null
                    ? (!string.IsNullOrEmpty(ownerRocket.rocketName) ? ownerRocket.rocketName : ownerRocket.name)
                    : "null";
                Debug.Log($"[SFSFlightProgram] Matched linked probe '{link.PartName}' ({link.ProgramName}) on launchpad rocket '{ownerName}' (parts={ownerPartCount}).");

                fc.InitializeProbeLinked(
                    matchedProbe,
                    ProbeLinkManager.DeepCloneGroups(link.ProgramGroups),
                    link.ProgramName,
                    effectiveTrigger,
                    isPrimary,
                    isPrimary ? null : primaryComputer,
                    isPrimary ? null : masterProbePart,
                    ownerRocket,
                    ownerPartCount,
                    siblings);
            }

            CompatLog.Info($"Spawned {createdComputers.Count} probe-linked FlightComputer(s) (Primary: '{primaryLink.ProgramName}').");
        }

        void TryDeferredBindPendingLinks()
        {
            if (pendingUnmatchedLinks.Count == 0)
                return;

            float elapsed = Time.unscaledTime - launchBindStartTime;
            if (elapsed > 4.0f)
            {
                for (int i = 0; i < pendingUnmatchedLinks.Count; i++)
                {
                    ProbeProgramLink missed = pendingUnmatchedLinks[i];
                    if (missed == null) continue;
                    CompatLog.WarnThrottled(
                        $"ProbeMatchMiss_{missed.LinkId}",
                        $"Could not match linked probe '{missed.PartName}' ({missed.ProgramName}) at ({missed.RelX:0.0}, {missed.RelY:0.0}) after 4.0s launchpad retry.");
                }
                pendingUnmatchedLinks.Clear();
                return;
            }

            Rocket refRocket = pendingLaunchReferenceRocket;
            if (refRocket == null)
                refRocket = FlightComputer.GetActivePlayerRocket();
            if (refRocket == null)
                return;

            List<Rocket> launchpadRockets = CollectLaunchpadRockets(refRocket, out int curPartTotal);
            bool stackChanged = (curPartTotal != lastLaunchpadPartTotal) || (launchpadRockets.Count != lastLaunchpadRocketCount);
            if (!stackChanged && Time.unscaledTime < nextDeferredBindCheckTime)
                return;

            lastLaunchpadPartTotal = curPartTotal;
            lastLaunchpadRocketCount = launchpadRockets.Count;
            nextDeferredBindCheckTime = Time.unscaledTime + 0.20f;

            HashSet<Part> alreadyBound = new HashSet<Part>();
            FlightComputer existingPrimary = null;
            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null) continue;
                if (fc.BoundProbePart != null)
                    alreadyBound.Add(fc.BoundProbePart);
                if (fc.IsPrimaryComputer && existingPrimary == null)
                    existingPrimary = fc;
            }

            List<LaunchpadProbeEntry> probeEntries = CollectLaunchpadProbes(refRocket, launchpadRockets, alreadyBound);
            if (probeEntries.Count == 0)
                return;

            int[] matchedProbeIndexByLink = new int[pendingUnmatchedLinks.Count];
            for (int i = 0; i < matchedProbeIndexByLink.Length; i++)
                matchedProbeIndexByLink[i] = -1;
            bool[] usedProbe = new bool[probeEntries.Count];

            MatchLaunchpadProbeLinksMultiPass(pendingUnmatchedLinks, probeEntries, matchedProbeIndexByLink, usedProbe);

            bool anyBound = false;
            for (int i = pendingUnmatchedLinks.Count - 1; i >= 0; i--)
            {
                int probeIdx = matchedProbeIndexByLink[i];
                if (probeIdx < 0) continue;

                ProbeProgramLink link = pendingUnmatchedLinks[i];
                LaunchpadProbeEntry entry = probeEntries[probeIdx];
                Part matchedProbe = entry.ProbePart;
                Rocket ownerRocket = entry.OwnerRocket ?? refRocket;
                int ownerPartCount = (ownerRocket != null && ownerRocket.partHolder != null && ownerRocket.partHolder.parts != null)
                    ? ownerRocket.partHolder.parts.Count
                    : 0;

                bool isPrimary = existingPrimary == null && link.StartTrigger == ProbeStartTrigger.OnLaunch;
                ProbeStartTrigger effectiveTrigger = link.StartTrigger;
                if (!isPrimary && existingPrimary != null && effectiveTrigger == ProbeStartTrigger.OnLaunch)
                {
                    effectiveTrigger = ProbeStartTrigger.OnSeparation;
                    Debug.LogWarning(
                        $"[SFSFlightProgram] Auto-Guard Anti-Conflict (Deferred): '{link.ProgramName}' on '{link.PartName}' was set to OnLaunch alongside primary '{existingPrimary.LinkedProgramName}'. Forcing runtime mode to OnSeparation (ARMED).");
                }

                GameObject go = new GameObject($"SFSFlightComputer_Def_{ActiveComputers.Count}_{link.PartName}");
                FlightComputer fc = go.AddComponent<FlightComputer>();
                ActiveComputers.Add(fc);
                if (isPrimary)
                    existingPrimary = fc;

                Part masterProbe = (!isPrimary && existingPrimary != null) ? existingPrimary.BoundProbePart : null;
                string ownerName = ownerRocket != null
                    ? (!string.IsNullOrEmpty(ownerRocket.rocketName) ? ownerRocket.rocketName : ownerRocket.name)
                    : "null";
                Debug.Log($"[SFSFlightProgram] Matched linked probe '{link.PartName}' ({link.ProgramName}) on launchpad rocket '{ownerName}' (parts={ownerPartCount}).");

                fc.InitializeProbeLinked(
                    matchedProbe,
                    ProbeLinkManager.DeepCloneGroups(link.ProgramGroups),
                    link.ProgramName,
                    effectiveTrigger,
                    isPrimary,
                    isPrimary ? null : existingPrimary,
                    masterProbe,
                    ownerRocket,
                    ownerPartCount,
                    new List<Part>());

                pendingUnmatchedLinks.RemoveAt(i);
                anyBound = true;
            }

            if (anyBound)
            {
                SyncSiblingProbesAcrossActiveComputers();
                FlightMonitorUI.RefreshDisplay();
            }
        }

        void SpawnLegacyComputer(Rocket launchedRocket)
        {
            Part firstProbe = null;
            if (launchedRocket.partHolder != null && launchedRocket.partHolder.parts != null)
            {
                var parts = launchedRocket.partHolder.parts;
                for (int i = 0; i < parts.Count; i++)
                {
                    if (ProbeLinkManager.IsControllableProbePart(parts[i]))
                    {
                        firstProbe = parts[i];
                        break;
                    }
                }
            }

            GameObject go = new GameObject("SFSFlightComputer");
            FlightComputer fc = go.AddComponent<FlightComputer>();
            ActiveComputers.Add(fc);
            fc.InitializeLegacyDefault(
                launchedRocket,
                firstProbe,
                ProbeLinkManager.DeepCloneGroups(ProgramStorage.Groups),
                ProgramStorage.CurrentProgramName);
        }

        public void OnBeforeWorldSaveLoad()
        {
            try
            {
                if (!hasCompletedInitialLaunchObservation)
                    return;
                CleanupAllComputers();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FCM_BeforeLoadSave", "FlightComputerManager.OnBeforeWorldSaveLoad error", ex);
            }
        }

        public void OnAfterWorldSaveLoad(bool forLaunch)
        {
            try
            {
                Rocket currentRocket = FlightComputer.GetActivePlayerRocket();
                double wt = FlightComputer.GetCurrentWorldTimeStatic();
                if (!hasCompletedInitialLaunchObservation)
                {
                    lastObservedWorldTime = wt;
                    lastObservedPlayerRocket = currentRocket;
                    if (currentRocket != null)
                        hasCompletedInitialLaunchObservation = true;
                    return;
                }

                lastObservedWorldTime = wt;
                lastObservedPlayerRocket = currentRocket;
                HandleRevertOrQuickload(currentRocket, forLaunch);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FCM_AfterLoadSave", "FlightComputerManager.OnAfterWorldSaveLoad error", ex);
            }
        }

        void HandleRevertOrQuickload(Rocket rocket, bool isForLaunchHint)
        {
            if (Time.frameCount == lastRevertHandledFrame)
                return;
            lastRevertHandledFrame = Time.frameCount;

            bool isRevertToLaunch = isForLaunchHint || FlightComputer.IsRocketRestingNearLaunchpadStatic(rocket, 1.5);
            if (isRevertToLaunch)
            {
                BeginInitializeForLaunch();
            }
            else
            {
                CleanupAllComputers();
                FlightMonitorUI.RefreshDisplay();
                try
                {
                    MsgDrawer.main?.Log(Localization.T(
                        "Revert terdeteksi -> Program direset (Standby).",
                        "Revert detected -> Program reset (Standby)."));
                }
                catch { }
            }
        }

        bool CheckForRevertOrQuickload()
        {
            double curWt = FlightComputer.GetCurrentWorldTimeStatic();
            Rocket curRocket = FlightComputer.GetActivePlayerRocket();

            if (double.IsNaN(lastObservedWorldTime))
            {
                lastObservedWorldTime = curWt;
                if (curRocket != null)
                {
                    lastObservedPlayerRocket = curRocket;
                    hasCompletedInitialLaunchObservation = true;
                }
                return false;
            }

            Rocket prevRocket = lastObservedPlayerRocket;
            bool timeJumpedBack = curWt < lastObservedWorldTime - 0.05;
            bool prevDestroyed = !object.ReferenceEquals(prevRocket, null) && prevRocket == null;
            bool replacedFreshOnPad = curRocket != null &&
                                      !object.ReferenceEquals(curRocket, prevRocket) &&
                                      prevDestroyed &&
                                      FlightComputer.IsRocketRestingNearLaunchpadStatic(curRocket, 1.5);

            lastObservedWorldTime = curWt;
            if (curRocket != null)
            {
                lastObservedPlayerRocket = curRocket;
                hasCompletedInitialLaunchObservation = true;
            }

            if (timeJumpedBack || replacedFreshOnPad)
            {
                HandleRevertOrQuickload(curRocket, replacedFreshOnPad && !timeJumpedBack);
                return true;
            }

            if (curRocket != null &&
                prevRocket != null &&
                !object.ReferenceEquals(curRocket, prevRocket) &&
                !NeedsBackgroundPhysicsKeepAlive(prevRocket))
            {
                keepAliveTrackedRockets.Remove(prevRocket);
                RestoreRocketVisuals(prevRocket);
                MultiRocketPhysicsPatch.RefreshLoaderVanillaState(prevRocket);
            }

            return false;
        }

        void EnsureFocusedRocketVisualsRestored(Rocket focused)
        {
            if (focused == null)
                return;

            if (focused.physics != null &&
                focused.physics.loader != null &&
                focused.physics.loader.Loaded &&
                !focused.physics.PhysicsMode &&
                WorldTime.main != null &&
                WorldTime.main.realtimePhysics.Value)
            {
                bool hasSaved = MultiRocketPhysicsPatch.TryCaptureTrueGlobalLocation(
                    focused, false, out Location savedLoc, out _, out _, out _);
                focused.physics.PhysicsMode = true;
                if (hasSaved)
                    MultiRocketPhysicsPatch.SyncRocketVelocityFromLocation(focused, savedLoc);
            }

            if (remoteCulledVisuals.Count == 0)
                return;

            if (remoteCulledVisuals.ContainsKey(focused))
                RestoreRocketVisuals(focused);
        }

        void UpdateRemoteVisualCulling()
        {
            if (WorldView.main == null)
            {
                RestoreAllRocketVisuals();
            DualCamWindow.ResetForNewFlight();
            AutoLandWaypointUI.CloseGUI();
            AutoLandWaypointScanner.ClearCaches();
            MechazillaCatchCoordinator.ClearAll();
            MechazillaCatchClamp.ClearAll();
                return;
            }

            Location viewLoc = WorldView.main.ViewLocation;

            if (remoteCulledVisuals.Count > 0)
            {
                List<Rocket> toRestore = null;
                foreach (var kvp in remoteCulledVisuals)
                {
                    Rocket r = kvp.Key;
                    bool shouldRestore = r == null ||
                                         FlightComputer.IsPlayerFocusedRocket(r) ||
                                         !NeedsBackgroundPhysicsKeepAlive(r);
                    if (!shouldRestore)
                    {
                        if (!TryGetRocketDistanceMeters(r, viewLoc, out bool samePlanet, out double distM) ||
                            !samePlanet ||
                            distM < 1200.0)
                        {
                            shouldRestore = true;
                        }
                    }

                    if (shouldRestore)
                    {
                        if (toRestore == null) toRestore = new List<Rocket>();
                        toRestore.Add(r);
                    }
                }

                if (toRestore != null)
                {
                    for (int i = 0; i < toRestore.Count; i++)
                        RestoreRocketVisuals(toRestore[i]);
                }
            }

            SyncKeepAliveLoaderTransitions();
            SyncPiPVisualExclusion();

            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null) continue;

                Rocket r = fc.GetControlledRocket();
                if (r == null) continue;

                if (NeedsBackgroundPhysicsKeepAlive(r) &&
                    !FlightComputer.IsPlayerFocusedRocket(r) &&
                    !remoteCulledVisuals.ContainsKey(r) &&
                    TryGetRocketDistanceMeters(r, viewLoc, out bool samePlanet, out double distM) &&
                    samePlanet &&
                    distM > 1500.0 &&
                    distM <= MultiRocketPhysicsPatch.MaxKeepAliveDistanceMeters)
                {
                    CullRocketVisuals(r);
                }
            }
        }

        void SyncKeepAliveLoaderTransitions()
        {
            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null) continue;

                Rocket r = fc.GetControlledRocket();
                if (r == null) continue;

                if (NeedsBackgroundPhysicsKeepAlive(r))
                {
                    keepAliveTrackedRockets.Add(r);
                    if (!FlightComputer.IsPlayerFocusedRocket(r) &&
                        r.physics != null &&
                        r.physics.loader != null &&
                        !r.physics.loader.Loaded)
                    {
                        MultiRocketPhysicsPatch.EnsureLoaderLoaded(r);
                    }
                }
            }

            List<Rocket> neededTowers = new List<Rocket>();
            MechazillaCatchCoordinator.CollectNeededPhysicsTowers(neededTowers);
            for (int i = 0; i < neededTowers.Count; i++)
            {
                Rocket tr = neededTowers[i];
                if (tr == null) continue;
                keepAliveTrackedRockets.Add(tr);
                if (!FlightComputer.IsPlayerFocusedRocket(tr) &&
                    tr.physics != null &&
                    tr.physics.loader != null &&
                    !tr.physics.loader.Loaded)
                {
                    MultiRocketPhysicsPatch.EnsureLoaderLoaded(tr);
                }
            }

            for (int i = 0; i < ActiveComputers.Count; i++)
            {
                FlightComputer fc = ActiveComputers[i];
                if (fc == null) continue;
                Rocket pad = fc.GetNeededLandingPadRocket();
                if (pad == null) continue;
                keepAliveTrackedRockets.Add(pad);
                if (!FlightComputer.IsPlayerFocusedRocket(pad) &&
                    pad.physics != null &&
                    pad.physics.loader != null &&
                    !pad.physics.loader.Loaded)
                {
                    MultiRocketPhysicsPatch.EnsureLoaderLoaded(pad);
                }
            }

            if (keepAliveTrackedRockets.Count > 0)
            {
                List<Rocket> released = null;
                foreach (Rocket r in keepAliveTrackedRockets)
                {
                    if (r == null || !NeedsBackgroundPhysicsKeepAlive(r))
                    {
                        if (released == null) released = new List<Rocket>();
                        released.Add(r);
                    }
                }

                if (released != null)
                {
                    for (int i = 0; i < released.Count; i++)
                    {
                        Rocket r = released[i];
                        keepAliveTrackedRockets.Remove(r);
                        if (r != null)
                        {
                            RestoreRocketVisuals(r);
                            MultiRocketPhysicsPatch.RefreshLoaderVanillaState(r);
                        }
                    }
                }
            }
        }

        static bool TryGetRocketDistanceMeters(Rocket rocket, Location viewLoc, out bool samePlanet, out double distanceMeters)
        {
            samePlanet = false;
            distanceMeters = double.MaxValue;
            if (rocket == null || rocket.location == null ||
                object.ReferenceEquals(rocket.location.planet, null) ||
                object.ReferenceEquals(rocket.location.position, null))
            {
                return false;
            }

            var rPlanet = rocket.location.planet.Value;
            samePlanet = rPlanet != null && viewLoc.planet != null && rPlanet == viewLoc.planet;
            if (!samePlanet)
                return true;

            Double2 rPos = (rocket.physics != null && rocket.physics.PhysicsMode && rocket.rb2d != null)
                ? WorldView.ToGlobalPosition(rocket.rb2d.worldCenterOfMass)
                : rocket.location.position.Value;
            distanceMeters = (rPos - viewLoc.position).magnitude;
            return true;
        }

        static void SetCachedRenderAndParticlesHidden(CachedRemoteVisuals cache, bool hidden)
        {
            if (cache == null) return;
            cache.VisualsHidden = hidden;

            for (int i = 0; i < cache.Renderers.Count; i++)
            {
                try
                {
                    var item = cache.Renderers[i];
                    if (item.Renderer != null)
                        item.Renderer.enabled = hidden ? false : item.WasEnabled;
                }
                catch { }
            }

            for (int i = 0; i < cache.Particles.Count; i++)
            {
                try
                {
                    var item = cache.Particles[i];
                    if (item.Particle != null)
                    {
                        var em = item.Particle.emission;
                        if (hidden)
                        {
                            em.enabled = false;
                            item.Particle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                        }
                        else
                        {
                            em.enabled = item.WasEmissionEnabled;
                        }
                    }
                }
                catch { }
            }
        }

        void CullRocketVisuals(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null || remoteCulledVisuals.ContainsKey(rocket))
                return;

            var cache = new CachedRemoteVisuals();
            bool hideVisuals = !DualCamWindow.IsObservingRocket(rocket);
            cache.VisualsHidden = hideVisuals;
            try
            {
                Renderer[] renderers = rocket.partHolder.GetComponentsInChildren<Renderer>(true);
                if (renderers != null)
                {
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        Renderer rend = renderers[i];
                        if (rend == null || rend.GetComponentInParent<Canvas>() != null)
                            continue;
                        cache.Renderers.Add(new SavedRendererState { Renderer = rend, WasEnabled = rend.enabled });
                        if (hideVisuals)
                            rend.enabled = false;
                    }
                }

                ParticleSystem[] particles = rocket.partHolder.GetComponentsInChildren<ParticleSystem>(true);
                if (particles != null)
                {
                    for (int i = 0; i < particles.Length; i++)
                    {
                        ParticleSystem ps = particles[i];
                        if (ps == null) continue;
                        var em = ps.emission;
                        cache.Particles.Add(new SavedParticleState { Particle = ps, WasEmissionEnabled = em.enabled });
                        if (hideVisuals)
                        {
                            em.enabled = false;
                            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                        }
                    }
                }

                AudioSource[] audios = rocket.partHolder.GetComponentsInChildren<AudioSource>(true);
                if (audios != null)
                {
                    for (int i = 0; i < audios.Length; i++)
                    {
                        AudioSource audio = audios[i];
                        if (audio == null) continue;
                        cache.AudioSources.Add(new SavedAudioState { Audio = audio, WasMuted = audio.mute });
                        audio.mute = true;
                    }
                }

                remoteCulledVisuals[rocket] = cache;
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FCM_CullVisuals", "CullRocketVisuals error", ex);
            }
        }

        void RestoreRocketVisuals(Rocket rocket)
        {
            if (!remoteCulledVisuals.TryGetValue(rocket, out CachedRemoteVisuals cache))
                return;

            remoteCulledVisuals.Remove(rocket);
            if (cache == null) return;

            for (int i = 0; i < cache.Renderers.Count; i++)
            {
                try
                {
                    var item = cache.Renderers[i];
                    if (item.Renderer != null)
                        item.Renderer.enabled = item.WasEnabled;
                }
                catch { }
            }

            for (int i = 0; i < cache.Particles.Count; i++)
            {
                try
                {
                    var item = cache.Particles[i];
                    if (item.Particle != null)
                    {
                        var em = item.Particle.emission;
                        em.enabled = item.WasEmissionEnabled;
                    }
                }
                catch { }
            }

            for (int i = 0; i < cache.AudioSources.Count; i++)
            {
                try
                {
                    var item = cache.AudioSources[i];
                    if (item.Audio != null)
                        item.Audio.mute = item.WasMuted;
                }
                catch { }
            }
        }

        void RestoreAllRocketVisuals()
        {
            if (remoteCulledVisuals.Count == 0)
                return;

            var keys = new List<Rocket>(remoteCulledVisuals.Keys);
            for (int i = 0; i < keys.Count; i++)
                RestoreRocketVisuals(keys[i]);
            remoteCulledVisuals.Clear();
        }

        void Update()
        {
            try
            {
                for (int i = ActiveComputers.Count - 1; i >= 0; i--)
                {
                    if (ActiveComputers[i] == null)
                        ActiveComputers.RemoveAt(i);
                }

                if (CheckForRevertOrQuickload())
                    return;

                if (pendingUnmatchedLinks.Count > 0)
                    TryDeferredBindPendingLinks();

                if (ShouldClampTimewarpToPhysics3x() && WorldTime.main != null &&
                    (!WorldTime.main.realtimePhysics.Value || WorldTime.main.timewarpSpeed > 3.01))
                {
                    DualFlightTimewarpPatch.SyncPhysicsWarpIndex(WorldTime.main, 3.0);
                    WorldTime.main.SetState(3.0, true, false);
                }

                EnsureFocusedRocketVisualsRestored(FlightComputer.GetActivePlayerRocket());
                SyncKeepAliveLoaderTransitions();
                MechazillaCatchClamp.SyncClampedRocketsOnRails();

                visualCullTimer += Time.unscaledDeltaTime;
                if (visualCullTimer >= 0.25f)
                {
                    visualCullTimer = 0f;
                    UpdateRemoteVisualCulling();
                }

                uiRefreshTimer += Time.unscaledDeltaTime;
                if (uiRefreshTimer >= 0.15f)
                {
                    uiRefreshTimer = 0f;
                    FlightMonitorUI.RefreshDisplay();
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FCM_Update", "FlightComputerManager.Update error", ex);
            }
        }

        void FixedUpdate()
        {
            try
            {
                MechazillaCatchClamp.SyncClampedRocketsOnRails();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FCM_FixedUpdate", "FlightComputerManager.FixedUpdate error", ex);
            }
        }
    }
}
