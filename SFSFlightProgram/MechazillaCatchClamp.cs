using System;
using System.Collections.Generic;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    [DefaultExecutionOrder(10000)]
    public class MechazillaCatchClamp : MonoBehaviour
    {
        public const float PostReleaseGraceSeconds = 4.5f;
        public const float PostReleaseClearanceMeters = 15.0f;

        public static readonly List<MechazillaCatchClamp> ActiveClamps = new List<MechazillaCatchClamp>();

        public bool IsPassThroughActive { get; private set; }
        public bool IsClamped { get; private set; }
        public Rocket ClampedTower { get; private set; }
        public Rocket CatcherRocket => catcherRocket;
        public Rocket PassThroughTower => towerRocket;

        struct ColliderPair
        {
            public Collider2D A;
            public Collider2D B;
        }

        Rocket catcherRocket;
        Rocket towerRocket;
        Collider2D[] cachedCatcherCols;
        Collider2D[] cachedTowerCols;
        int cachedCatcherPartCount = -1;
        int cachedTowerPartCount = -1;
        const float SettleDurationSec = 0.45f;
        const float SettleVelTauSec = 0.11f;
        const float SettleMaxCushionMeters = 0.45f;

        Vector2 savedLocalOffsetInTower;
        Vector2 settleStartLocalInTower;
        Vector2 settleStartRbPos;
        Vector2 settleInitialRelVel;
        Vector2 settleCushionOffset;
        float settleStartRelAngleDeg;
        float savedRelAngleDeg;
        float targetUprightRelAngleDeg;
        float settleTimer = 0f;
        float lastSettleFixedTime = -999f;
        bool settleCompleted = false;
        double settleStartAGL = 0.0;
        bool hasSavedLockPose = false;
        SFS.WorldBase.Planet savedPlanet;
        double savedRelRightMeters;
        double savedRelUpMeters;
        float savedRelRotDeg;
        bool hasSavedGlobalPose = false;
        bool wasBothInPhysicsMode = false;
        bool needsReapplyPassThrough = false;
        bool needsPostReloadSnap = false;
        float savedGravityScale = 1f;
        bool hasSavedGravityScale = false;
        float manualThrottleReleaseTimer = 0f;
        float lastThrottleCheckUnscaledTime = -1f;
        float lastRailsTrajSyncUnscaledTime = -999f;
        bool postReleaseGraceActive = false;
        float releaseUnscaledTime = -999f;
        static MechazillaCatchClampRailsRunner railsRunner;

        readonly List<ColliderPair> ignoredPairs = new List<ColliderPair>();
        readonly HashSet<long> ignoredPairKeys = new HashSet<long>();

        static long MakePairKey(Collider2D a, Collider2D b)
        {
            return (((long)(uint)a.GetInstanceID()) << 32) | (uint)b.GetInstanceID();
        }

        static int GetPartCount(Rocket r)
        {
            return (r != null && r.partHolder != null && r.partHolder.parts != null)
                ? r.partHolder.parts.Count
                : -1;
        }

        static Double2 GetGlobalPos(Rocket r)
        {
            if (r == null || r.location == null) return Double2.zero;
            if (r.physics != null && r.physics.PhysicsMode && WorldView.main != null && r.rb2d != null)
                return WorldView.ToGlobalPosition(r.rb2d.worldCenterOfMass);
            return r.location.Value.position;
        }

        static Vector2 RotateVec2(Vector2 v, float deg)
        {
            float rad = deg * Mathf.Deg2Rad;
            float cosA = Mathf.Cos(rad);
            float sinA = Mathf.Sin(rad);
            return new Vector2(v.x * cosA - v.y * sinA, v.x * sinA + v.y * cosA);
        }

        static Double2 GetExactGlobalCoM(Rocket r, bool isPhys)
        {
            if (r == null) return Double2.zero;
            if (isPhys && WorldView.main != null && r.rb2d != null)
                return WorldView.ToGlobalPosition(((I_Physics)r).LocalPosition);
            if (r.location != null)
                return r.location.Value.position;
            return Double2.zero;
        }

        static double ComputeRocketApproxAGL(Rocket r)
        {
            if (r == null || r.location == null) return 0.0;
            try
            {
                bool isPhys = r.physics != null && r.physics.PhysicsMode && r.rb2d != null;
                Double2 pos = GetExactGlobalCoM(r, isPhys);
                SFS.WorldBase.Planet planet = r.location.Value.planet;
                if (planet == null || pos.magnitude <= 1.0) return 0.0;
                double terrainR = planet.Radius + SfsReflectionHelper.GetTerrainHeightAtAngle(planet, Math.Atan2(pos.y, pos.x));
                return pos.magnitude - terrainR;
            }
            catch
            {
                return 0.0;
            }
        }

        void ZeroCatcherGravityScale()
        {
            if (catcherRocket == null || catcherRocket.rb2d == null) return;
            if (!hasSavedGravityScale)
            {
                savedGravityScale = catcherRocket.rb2d.gravityScale;
                hasSavedGravityScale = true;
            }
            if (catcherRocket.rb2d.gravityScale != 0f)
                catcherRocket.rb2d.gravityScale = 0f;
        }

        void RestoreCatcherGravityScale()
        {
            if (!hasSavedGravityScale) return;
            if (catcherRocket != null && catcherRocket.rb2d != null)
                catcherRocket.rb2d.gravityScale = savedGravityScale;
            hasSavedGravityScale = false;
        }

        bool ShouldReleaseFromIntentionalPlayerThrottle()
        {
            float now = Time.unscaledTime;
            float dt = lastThrottleCheckUnscaledTime < 0f ? 0f : Math.Max(0f, Math.Min(0.1f, now - lastThrottleCheckUnscaledTime));
            lastThrottleCheckUnscaledTime = now;

            if (!IsClamped || catcherRocket == null || catcherRocket.throttle == null)
            {
                manualThrottleReleaseTimer = 0f;
                return false;
            }

            bool playerThrottlingUp = catcherRocket.throttle.throttleOn.Value &&
                                      catcherRocket.throttle.throttlePercent.Value > 0.15f &&
                                      FlightComputer.IsPlayerFocusedRocket(catcherRocket);
            if (!playerThrottlingUp)
            {
                manualThrottleReleaseTimer = 0f;
                return false;
            }

            manualThrottleReleaseTimer += dt;
            return manualThrottleReleaseTimer >= 0.25f;
        }

        static void EnsureRailsRunner()
        {
            if (railsRunner != null) return;
            GameObject go = new GameObject("SFSFlightProgram_CatchClampRunner");
            railsRunner = go.AddComponent<MechazillaCatchClampRailsRunner>();
        }

        public static void ClearAll()
        {
            for (int i = ActiveClamps.Count - 1; i >= 0; i--)
            {
                MechazillaCatchClamp clamp = ActiveClamps[i];
                if (clamp != null)
                {
                    clamp.CleanupImmediate();
                    UnityEngine.Object.Destroy(clamp);
                }
            }
            ActiveClamps.Clear();
            if (railsRunner != null)
            {
                UnityEngine.Object.Destroy(railsRunner.gameObject);
                railsRunner = null;
            }
        }

        public static bool IsRocketOrTowerClamped(Rocket rocket)
        {
            if (rocket == null) return false;
            for (int i = ActiveClamps.Count - 1; i >= 0; i--)
            {
                MechazillaCatchClamp c = ActiveClamps[i];
                if (c == null)
                {
                    ActiveClamps.RemoveAt(i);
                    continue;
                }
                if (c.IsClamped && (c.catcherRocket == rocket || c.ClampedTower == rocket || c.towerRocket == rocket))
                    return true;
            }
            return false;
        }

        public static bool TryGetActiveClamp(Rocket rocket, out MechazillaCatchClamp clamp)
        {
            clamp = null;
            if (rocket == null) return false;
            for (int i = ActiveClamps.Count - 1; i >= 0; i--)
            {
                MechazillaCatchClamp c = ActiveClamps[i];
                if (c == null)
                {
                    ActiveClamps.RemoveAt(i);
                    continue;
                }
                if (c.IsClamped && (c.catcherRocket == rocket || c.GetComponent<Rocket>() == rocket))
                {
                    clamp = c;
                    return true;
                }
            }
            return false;
        }

        public static bool HasAnyActiveClamp(out MechazillaCatchClamp activeClamp)
        {
            activeClamp = null;
            for (int i = ActiveClamps.Count - 1; i >= 0; i--)
            {
                MechazillaCatchClamp c = ActiveClamps[i];
                if (c == null)
                {
                    ActiveClamps.RemoveAt(i);
                    continue;
                }
                if (c.IsClamped && c.catcherRocket != null)
                {
                    activeClamp = c;
                    return true;
                }
            }
            return false;
        }

        public static bool IsTowerReferencedByActiveClamp(Rocket candidateTower, double maxRangeMeters)
        {
            if (candidateTower == null) return false;
            double maxRangeSqr = maxRangeMeters * maxRangeMeters;

            for (int i = ActiveClamps.Count - 1; i >= 0; i--)
            {
                MechazillaCatchClamp c = ActiveClamps[i];
                if (c == null)
                {
                    ActiveClamps.RemoveAt(i);
                    continue;
                }
                if (!c.IsClamped && !c.IsPassThroughActive) continue;
                if (c.ClampedTower != candidateTower && c.towerRocket != candidateTower) continue;
                Rocket catcher = c.catcherRocket;
                if (catcher == null || catcher.location == null || candidateTower.location == null) continue;
                if (catcher.location.Value.planet != candidateTower.location.Value.planet) continue;

                Double2 diff = GetGlobalPos(catcher) - GetGlobalPos(candidateTower);
                if (diff.sqrMagnitude <= maxRangeSqr)
                    return true;
            }
            return false;
        }

        internal static void CollectReferencedTowers(List<Rocket> output, double maxRangeMeters)
        {
            if (output == null) return;
            double maxRangeSqr = maxRangeMeters * maxRangeMeters;

            for (int i = ActiveClamps.Count - 1; i >= 0; i--)
            {
                MechazillaCatchClamp c = ActiveClamps[i];
                if (c == null)
                {
                    ActiveClamps.RemoveAt(i);
                    continue;
                }
                if (!c.IsClamped && !c.IsPassThroughActive) continue;
                Rocket t = c.ClampedTower != null ? c.ClampedTower : c.towerRocket;
                Rocket catcher = c.catcherRocket;
                if (t == null || catcher == null || catcher.location == null || t.location == null) continue;
                if (catcher.location.Value.planet != t.location.Value.planet) continue;

                Double2 diff = GetGlobalPos(catcher) - GetGlobalPos(t);
                if (diff.sqrMagnitude <= maxRangeSqr && !output.Contains(t))
                    output.Add(t);
            }
        }

        static MechazillaCatchClamp GetOrCreate(Rocket catcher)
        {
            if (catcher == null) return null;
            EnsureRailsRunner();
            MechazillaCatchClamp clamp = catcher.GetComponent<MechazillaCatchClamp>();
            if (clamp == null)
                clamp = catcher.gameObject.AddComponent<MechazillaCatchClamp>();
            if (!ActiveClamps.Contains(clamp))
                ActiveClamps.Add(clamp);
            return clamp;
        }

        public static MechazillaCatchClamp EnsurePassThrough(Rocket catcher, Rocket tower)
        {
            if (catcher == null || tower == null || catcher == tower)
                return null;
            MechazillaCatchClamp clamp = GetOrCreate(catcher);
            clamp?.EnablePassThrough(catcher, tower);
            return clamp;
        }

        public static MechazillaCatchClamp EngageClamp(Rocket catcher, Rocket tower)
        {
            if (catcher == null)
                return null;
            if (tower == null || tower == catcher)
                return null;

            MechazillaCatchClamp clamp = GetOrCreate(catcher);
            clamp?.EngageClampInternal(catcher, tower);
            return clamp;
        }

        void Awake()
        {
            EnsureRailsRunner();
            if (!ActiveClamps.Contains(this))
                ActiveClamps.Add(this);
        }

        void OnDisable()
        {
            wasBothInPhysicsMode = false;
            needsReapplyPassThrough = true;
            needsPostReloadSnap = IsClamped;
            manualThrottleReleaseTimer = 0f;
            lastThrottleCheckUnscaledTime = -1f;
        }

        void OnDestroy()
        {
            CleanupImmediate();
            ActiveClamps.Remove(this);
        }

        void CleanupImmediate()
        {
            RestoreCatcherGravityScale();
            RestoreIgnoredCollisions();
            IsClamped = false;
            IsPassThroughActive = false;
            postReleaseGraceActive = false;
            hasSavedLockPose = false;
            hasSavedGlobalPose = false;
            savedPlanet = null;
            savedRelRightMeters = 0.0;
            savedRelUpMeters = 0.0;
            savedRelRotDeg = 0f;
            wasBothInPhysicsMode = false;
            needsReapplyPassThrough = false;
            needsPostReloadSnap = false;
            manualThrottleReleaseTimer = 0f;
            lastThrottleCheckUnscaledTime = -1f;
            settleCompleted = false;
            settleTimer = 0f;
            lastSettleFixedTime = -999f;
            settleCushionOffset = Vector2.zero;
            settleInitialRelVel = Vector2.zero;
            settleStartRbPos = Vector2.zero;
            settleStartLocalInTower = Vector2.zero;
            settleStartRelAngleDeg = 0f;
            settleStartAGL = 0.0;
            ClampedTower = null;
            towerRocket = null;
        }

        public void EnablePassThrough(Rocket catcher, Rocket tower)
        {
            if (catcher == null || tower == null || catcher == tower)
                return;

            if ((catcherRocket != catcher || towerRocket != tower) &&
                (catcherRocket != null || towerRocket != null || ignoredPairs.Count > 0))
            {
                RestoreIgnoredCollisions();
            }

            catcherRocket = catcher;
            towerRocket = tower;
            postReleaseGraceActive = false;
            IsPassThroughActive = true;
            ApplyPassThroughOnce(catcherRocket, towerRocket);
        }

        void ApplyPassThroughOnce(Rocket c, Rocket t)
        {
            if (c == null || t == null)
                return;

            int cParts = GetPartCount(c);
            int tParts = GetPartCount(t);
            if (cachedCatcherCols != null && cachedTowerCols != null &&
                cParts == cachedCatcherPartCount && tParts == cachedTowerPartCount)
            {
                return;
            }

            Collider2D[] colsA = (cachedCatcherCols != null && cParts == cachedCatcherPartCount)
                ? cachedCatcherCols
                : c.GetComponentsInChildren<Collider2D>(true);
            Collider2D[] colsB = (cachedTowerCols != null && tParts == cachedTowerPartCount)
                ? cachedTowerCols
                : t.GetComponentsInChildren<Collider2D>(true);

            cachedCatcherCols = colsA;
            cachedTowerCols = colsB;
            cachedCatcherPartCount = cParts;
            cachedTowerPartCount = tParts;

            if (colsA == null || colsB == null || colsA.Length == 0 || colsB.Length == 0)
                return;

            for (int i = 0; i < colsA.Length; i++)
            {
                Collider2D cA = colsA[i];
                if (cA == null) continue;
                for (int j = 0; j < colsB.Length; j++)
                {
                    Collider2D cB = colsB[j];
                    if (cB == null) continue;
                    long key = MakePairKey(cA, cB);
                    if (ignoredPairKeys.Add(key))
                    {
                        Physics2D.IgnoreCollision(cA, cB, true);
                        ignoredPairs.Add(new ColliderPair { A = cA, B = cB });
                    }
                }
            }
        }

        void RestoreIgnoredCollisions()
        {
            for (int i = 0; i < ignoredPairs.Count; i++)
            {
                ColliderPair pair = ignoredPairs[i];
                if (pair.A != null && pair.B != null)
                {
                    try { Physics2D.IgnoreCollision(pair.A, pair.B, false); } catch { }
                }
            }
            ignoredPairs.Clear();
            ignoredPairKeys.Clear();
            cachedCatcherCols = null;
            cachedTowerCols = null;
            cachedCatcherPartCount = -1;
            cachedTowerPartCount = -1;
        }

        void ForceReapplyPassThrough()
        {
            ignoredPairs.Clear();
            ignoredPairKeys.Clear();
            cachedCatcherCols = null;
            cachedTowerCols = null;
            cachedCatcherPartCount = -1;
            cachedTowerPartCount = -1;
            if (catcherRocket != null && ClampedTower != null)
                ApplyPassThroughOnce(catcherRocket, ClampedTower);
            needsReapplyPassThrough = false;
        }

        void CaptureGlobalRelativePose(Rocket catcher, Rocket tower)
        {
            bool catcherPhys = catcher != null && catcher.physics != null && catcher.physics.PhysicsMode && catcher.rb2d != null;
            bool towerPhys = tower != null && tower.physics != null && tower.physics.PhysicsMode && tower.rb2d != null;
            Double2 towerPos = GetExactGlobalCoM(tower, towerPhys);
            Double2 catcherPos = GetExactGlobalCoM(catcher, catcherPhys);
            if (towerPos.magnitude <= 1.0 || catcherPos.magnitude <= 1.0)
                return;

            Double2 towerUpD = towerPos.normalized;
            Double2 towerRightD = new Double2(towerUpD.y, -towerUpD.x);
            Double2 rel = catcherPos - towerPos;
            if (double.IsNaN(rel.x) || double.IsNaN(rel.y) ||
                double.IsInfinity(rel.x) || double.IsInfinity(rel.y) ||
                rel.magnitude >= 500.0)
            {
                return;
            }

            savedPlanet = (tower != null && tower.location != null)
                ? tower.location.Value.planet
                : ((catcher != null && catcher.location != null) ? catcher.location.Value.planet : null);
            savedRelRightMeters = Double2.Dot(rel, towerRightD);
            savedRelUpMeters = Double2.Dot(rel, towerUpD);
            savedRelRotDeg = savedRelAngleDeg;
            hasSavedGlobalPose = true;
        }

        void EngageClampInternal(Rocket catcher, Rocket tower)
        {
            if (catcher == null || tower == null)
                return;

            EnsureRailsRunner();
            EnablePassThrough(catcher, tower);

            if (catcher.rb2d != null && tower.rb2d != null)
            {
                settleStartRbPos = catcher.rb2d.position;
                settleStartLocalInTower = RotateVec2(catcher.rb2d.position - tower.rb2d.position, -tower.rb2d.rotation);
                savedLocalOffsetInTower = settleStartLocalInTower;
                settleStartRelAngleDeg = Mathf.DeltaAngle(tower.rb2d.rotation, catcher.rb2d.rotation);
                savedRelAngleDeg = settleStartRelAngleDeg;
                settleInitialRelVel = catcher.rb2d.linearVelocity - tower.rb2d.linearVelocity;
                settleCushionOffset = Vector2.zero;
                settleTimer = 0f;
                lastSettleFixedTime = -999f;
                settleCompleted = false;
                settleStartAGL = ComputeRocketApproxAGL(catcher);

                Double2 globalPos = GetExactGlobalCoM(catcher, catcher.physics != null && catcher.physics.PhysicsMode);
                float uprightWorldDeg = (globalPos.magnitude > 10.0)
                    ? (float)(Math.Atan2(globalPos.y, globalPos.x) * Mathf.Rad2Deg - 90.0)
                    : tower.rb2d.rotation;
                targetUprightRelAngleDeg = Mathf.DeltaAngle(tower.rb2d.rotation, uprightWorldDeg);
                if (Mathf.Abs(Mathf.DeltaAngle(settleStartRelAngleDeg, targetUprightRelAngleDeg)) > 90f)
                    targetUprightRelAngleDeg = settleStartRelAngleDeg;

                hasSavedLockPose = true;

                catcher.rb2d.angularVelocity = 0f;
            }

            IsClamped = true;
            ClampedTower = tower;
            ZeroCatcherGravityScale();
            CaptureGlobalRelativePose(catcher, tower);
            wasBothInPhysicsMode = true;
            needsReapplyPassThrough = false;
            needsPostReloadSnap = false;
            manualThrottleReleaseTimer = 0f;
            lastThrottleCheckUnscaledTime = -1f;
        }

        void ApplyRigidLockPose(bool allowAdvanceSettle = false)
        {
            if (catcherRocket == null)
            {
                CleanupImmediate();
                return;
            }

            if (ClampedTower == null)
            {
                ReleaseClamp();
                return;
            }

            bool catcherPhys = catcherRocket.physics != null && catcherRocket.physics.PhysicsMode && catcherRocket.rb2d != null && catcherRocket.rb2d.simulated;
            bool towerPhys = ClampedTower.physics != null && ClampedTower.physics.PhysicsMode && ClampedTower.rb2d != null && ClampedTower.rb2d.simulated;

            if (catcherPhys && towerPhys)
            {
                Vector2 towerBasePos = ClampedTower.rb2d.position;
                float towerBaseRot = ClampedTower.rb2d.rotation;

                if (!hasSavedLockPose)
                {
                    settleStartRbPos = catcherRocket.rb2d.position;
                    settleStartLocalInTower = RotateVec2(catcherRocket.rb2d.position - towerBasePos, -towerBaseRot);
                    savedLocalOffsetInTower = settleStartLocalInTower;
                    settleStartRelAngleDeg = Mathf.DeltaAngle(towerBaseRot, catcherRocket.rb2d.rotation);
                    savedRelAngleDeg = settleStartRelAngleDeg;
                    settleInitialRelVel = Vector2.zero;
                    settleCushionOffset = Vector2.zero;
                    settleTimer = SettleDurationSec;
                    lastSettleFixedTime = Time.fixedTime;
                    settleCompleted = true;
                    settleStartAGL = ComputeRocketApproxAGL(catcherRocket);

                    Double2 globalPos = GetExactGlobalCoM(catcherRocket, true);
                    float uprightWorldDeg = (globalPos.magnitude > 10.0)
                        ? (float)(Math.Atan2(globalPos.y, globalPos.x) * Mathf.Rad2Deg - 90.0)
                        : towerBaseRot;
                    targetUprightRelAngleDeg = Mathf.DeltaAngle(towerBaseRot, uprightWorldDeg);
                    if (Mathf.Abs(Mathf.DeltaAngle(settleStartRelAngleDeg, targetUprightRelAngleDeg)) > 90f)
                        targetUprightRelAngleDeg = settleStartRelAngleDeg;
                    savedRelAngleDeg = targetUprightRelAngleDeg;
                    hasSavedLockPose = true;
                }

                Vector2 targetRbPos;
                float targetRot;
                if (!settleCompleted)
                {
                    if (allowAdvanceSettle && Time.fixedTime > lastSettleFixedTime + 1e-5f)
                    {
                        lastSettleFixedTime = Time.fixedTime;
                        float stepDt = Mathf.Max(0.002f, Time.fixedDeltaTime);
                        settleTimer = Mathf.Min(SettleDurationSec, settleTimer + stepDt);
                        float decay = Mathf.Exp(-settleTimer / SettleVelTauSec);
                        Vector2 dampedVel = settleInitialRelVel * decay;
                        settleCushionOffset += dampedVel * stepDt;
                        if (settleCushionOffset.magnitude > SettleMaxCushionMeters)
                            settleCushionOffset = settleCushionOffset.normalized * SettleMaxCushionMeters;
                    }

                    float t = Mathf.Clamp01(settleTimer / SettleDurationSec);
                    float s = t * t * (3.0f - 2.0f * t);
                    float rotDelta = Mathf.DeltaAngle(settleStartRelAngleDeg, targetUprightRelAngleDeg);
                    savedRelAngleDeg = settleStartRelAngleDeg + rotDelta * s;
                    savedRelRotDeg = savedRelAngleDeg;

                    Vector2 baseOffset = RotateVec2(settleStartLocalInTower, towerBaseRot);
                    if (float.IsNaN(baseOffset.x) || float.IsNaN(baseOffset.y) ||
                        float.IsInfinity(baseOffset.x) || float.IsInfinity(baseOffset.y) ||
                        baseOffset.magnitude >= 500f)
                    {
                        return;
                    }

                    targetRbPos = towerBasePos + baseOffset + settleCushionOffset;
                    targetRot = towerBaseRot + savedRelAngleDeg;
                    if (float.IsNaN(targetRbPos.x) || float.IsNaN(targetRbPos.y) || float.IsNaN(targetRot))
                        return;

                    float curDecay = Mathf.Exp(-settleTimer / SettleVelTauSec);
                    Vector2 curDampedVel = settleInitialRelVel * curDecay;

                    ZeroCatcherGravityScale();
                    catcherRocket.rb2d.linearVelocity = ClampedTower.rb2d.linearVelocity + curDampedVel;
                    catcherRocket.rb2d.angularVelocity = 0f;
                    catcherRocket.rb2d.position = targetRbPos;
                    catcherRocket.rb2d.rotation = targetRot;
                    catcherRocket.rb2d.transform.position = new Vector3(targetRbPos.x, targetRbPos.y, catcherRocket.rb2d.transform.position.z);
                    catcherRocket.rb2d.transform.eulerAngles = new Vector3(0f, 0f, targetRot);

                    if (settleTimer >= SettleDurationSec)
                    {
                        settleCompleted = true;
                        savedLocalOffsetInTower = RotateVec2(targetRbPos - towerBasePos, -towerBaseRot);
                        savedRelAngleDeg = targetUprightRelAngleDeg;
                        savedRelRotDeg = savedRelAngleDeg;
                        catcherRocket.rb2d.linearVelocity = ClampedTower.rb2d.linearVelocity;
                        CaptureGlobalRelativePose(catcherRocket, ClampedTower);

                        double finalAGL = ComputeRocketApproxAGL(catcherRocket);
                        double deltaPosM = (targetRbPos - settleStartRbPos).magnitude;
                        Debug.Log($"[SFSFlightProgram][Clamp] Settled: startAGL={settleStartAGL:F2}m -> finalAGL={finalAGL:F2}m | deltaPosM={deltaPosM:F2}m | relRight={savedRelRightMeters:F2}m | relUp={savedRelUpMeters:F2}m");
                    }
                }
                else
                {
                    if (!hasSavedGlobalPose)
                        CaptureGlobalRelativePose(catcherRocket, ClampedTower);

                    Vector2 worldOffset = RotateVec2(savedLocalOffsetInTower, towerBaseRot);
                    if (float.IsNaN(worldOffset.x) || float.IsNaN(worldOffset.y) ||
                        float.IsInfinity(worldOffset.x) || float.IsInfinity(worldOffset.y) ||
                        worldOffset.magnitude >= 500f)
                    {
                        return;
                    }

                    targetRbPos = towerBasePos + worldOffset;
                    targetRot = towerBaseRot + savedRelAngleDeg;
                    if (float.IsNaN(targetRbPos.x) || float.IsNaN(targetRbPos.y) || float.IsNaN(targetRot))
                        return;

                    ZeroCatcherGravityScale();
                    catcherRocket.rb2d.linearVelocity = ClampedTower.rb2d.linearVelocity;
                    catcherRocket.rb2d.angularVelocity = 0f;
                    catcherRocket.rb2d.position = targetRbPos;
                    catcherRocket.rb2d.rotation = targetRot;
                    catcherRocket.rb2d.transform.position = new Vector3(targetRbPos.x, targetRbPos.y, catcherRocket.rb2d.transform.position.z);
                    catcherRocket.rb2d.transform.eulerAngles = new Vector3(0f, 0f, targetRot);
                }

                if (WorldView.main != null && catcherRocket.location != null && !object.ReferenceEquals(catcherRocket.location.position, null))
                {
                    catcherRocket.location.position.Value = WorldView.ToGlobalPosition(((I_Physics)catcherRocket).LocalPosition);
                }

                if (catcherRocket.location != null && !object.ReferenceEquals(catcherRocket.location.velocity, null) &&
                    ClampedTower.location != null && !object.ReferenceEquals(ClampedTower.location.velocity, null))
                {
                    catcherRocket.location.velocity.Value = ClampedTower.location.velocity.Value;
                }
            }
        }

        void RestoreClampAfterPhysicsReload()
        {
            if (catcherRocket == null || ClampedTower == null)
                return;

            ForceReapplyPassThrough();

            if (WorldView.main != null && hasSavedGlobalPose &&
                ClampedTower.rb2d != null && catcherRocket.rb2d != null &&
                !double.IsNaN(savedRelRightMeters) && !double.IsNaN(savedRelUpMeters) &&
                !double.IsInfinity(savedRelRightMeters) && !double.IsInfinity(savedRelUpMeters) &&
                Math.Abs(savedRelRightMeters) < 500.0 && Math.Abs(savedRelUpMeters) < 500.0)
            {
                Double2 towerGlobalCoM = GetExactGlobalCoM(ClampedTower, true);
                if (towerGlobalCoM.magnitude > 1.0 &&
                    !double.IsNaN(towerGlobalCoM.x) && !double.IsNaN(towerGlobalCoM.y) &&
                    !double.IsInfinity(towerGlobalCoM.x) && !double.IsInfinity(towerGlobalCoM.y))
                {
                    Double2 towerUpD = towerGlobalCoM.normalized;
                    Double2 towerRightD = new Double2(towerUpD.y, -towerUpD.x);
                    Double2 desiredGlobalCoM = towerGlobalCoM + towerRightD * savedRelRightMeters + towerUpD * savedRelUpMeters;
                    if (!double.IsNaN(desiredGlobalCoM.x) && !double.IsNaN(desiredGlobalCoM.y) &&
                        !double.IsInfinity(desiredGlobalCoM.x) && !double.IsInfinity(desiredGlobalCoM.y))
                    {
                        float targetRot = ClampedTower.rb2d.rotation + savedRelAngleDeg;
                        Vector2 targetLocalCoM = WorldView.ToLocalPosition(desiredGlobalCoM);
                        if (!float.IsNaN(targetLocalCoM.x) && !float.IsNaN(targetLocalCoM.y) &&
                            !float.IsInfinity(targetLocalCoM.x) && !float.IsInfinity(targetLocalCoM.y) &&
                            !float.IsNaN(targetRot) && !float.IsInfinity(targetRot))
                        {
                            ZeroCatcherGravityScale();
                            catcherRocket.rb2d.rotation = targetRot;
                            catcherRocket.rb2d.transform.eulerAngles = new Vector3(0f, 0f, targetRot);
                            ((I_Physics)catcherRocket).LocalPosition = targetLocalCoM;
                            catcherRocket.rb2d.linearVelocity = ClampedTower.rb2d.linearVelocity;
                            catcherRocket.rb2d.angularVelocity = 0f;

                            Vector2 delta = catcherRocket.rb2d.position - ClampedTower.rb2d.position;
                            if (delta.magnitude < 500f)
                            {
                                savedLocalOffsetInTower = RotateVec2(delta, -ClampedTower.rb2d.rotation);
                                settleCompleted = true;
                                hasSavedLockPose = true;
                            }

                            if (catcherRocket.location != null)
                            {
                                if (!object.ReferenceEquals(catcherRocket.location.position, null))
                                    catcherRocket.location.position.Value = desiredGlobalCoM;
                                if (!object.ReferenceEquals(catcherRocket.location.velocity, null) &&
                                    ClampedTower.location != null && !object.ReferenceEquals(ClampedTower.location.velocity, null))
                                    catcherRocket.location.velocity.Value = ClampedTower.location.velocity.Value;
                            }

                            needsPostReloadSnap = false;
                            wasBothInPhysicsMode = true;
                            Debug.Log("[SFSFlightProgram][MechazillaCatchClamp] Restored clamp after physics reload.");
                            return;
                        }
                    }
                }
            }

            settleCompleted = true;
            ApplyRigidLockPose(false);
            needsPostReloadSnap = false;
            wasBothInPhysicsMode = true;
            Debug.Log("[SFSFlightProgram][MechazillaCatchClamp] Restored clamp after physics reload.");
        }

        void ApplyRailsOrUnloadedLock(bool catcherPhys, bool towerPhys)
        {
            if (!hasSavedGlobalPose || catcherRocket == null || ClampedTower == null ||
                catcherRocket.location == null || ClampedTower.location == null)
            {
                return;
            }

            if (double.IsNaN(savedRelRightMeters) || double.IsNaN(savedRelUpMeters) ||
                double.IsInfinity(savedRelRightMeters) || double.IsInfinity(savedRelUpMeters) ||
                Math.Abs(savedRelRightMeters) >= 500.0 || Math.Abs(savedRelUpMeters) >= 500.0)
            {
                return;
            }

            SFS.WorldBase.Planet planet = ClampedTower.location.Value.planet;
            if (savedPlanet != null && planet != null && savedPlanet != planet)
                return;
            if (planet == null)
                planet = savedPlanet;

            Double2 towerGlobalPos = GetExactGlobalCoM(ClampedTower, towerPhys);
            if (towerGlobalPos.magnitude <= 1.0 ||
                double.IsNaN(towerGlobalPos.x) || double.IsNaN(towerGlobalPos.y) ||
                double.IsInfinity(towerGlobalPos.x) || double.IsInfinity(towerGlobalPos.y))
            {
                return;
            }

            Double2 towerUpD = towerGlobalPos.normalized;
            Double2 towerRightD = new Double2(towerUpD.y, -towerUpD.x);
            Double2 desiredGlobalPos = towerGlobalPos + towerRightD * savedRelRightMeters + towerUpD * savedRelUpMeters;
            if (double.IsNaN(desiredGlobalPos.x) || double.IsNaN(desiredGlobalPos.y) ||
                double.IsInfinity(desiredGlobalPos.x) || double.IsInfinity(desiredGlobalPos.y))
            {
                return;
            }

            Double2 towerVel = ClampedTower.location.Value.velocity;
            Double2 desiredVel = towerVel.magnitude < 0.25 ? Double2.zero : towerVel;

            Double2 curPos = catcherRocket.location.position.Value;
            Double2 curVel = catcherRocket.location.velocity.Value;

            if (!object.ReferenceEquals(catcherRocket.location.position, null))
                catcherRocket.location.position.Value = desiredGlobalPos;
            if (!object.ReferenceEquals(catcherRocket.location.velocity, null))
                catcherRocket.location.velocity.Value = desiredVel;

            bool isStationaryTraj = catcherRocket.physics != null &&
                                    catcherRocket.physics.trajectory != null &&
                                    catcherRocket.physics.trajectory.paths != null &&
                                    catcherRocket.physics.trajectory.paths.Count == 1 &&
                                    catcherRocket.physics.trajectory.paths[0] is Stationary;

            bool needsTrajAnchor = !isStationaryTraj ||
                                   (curPos - desiredGlobalPos).sqrMagnitude > 0.0025 ||
                                   (curVel - desiredVel).sqrMagnitude > 0.0025 ||
                                   (Time.unscaledTime - lastRailsTrajSyncUnscaledTime) >= 0.25f;
            if (needsTrajAnchor && catcherRocket.physics != null && planet != null)
            {
                try
                {
                    Location statLoc = new Location(planet, desiredGlobalPos, desiredVel);
                    catcherRocket.physics.trajectory = new Trajectory(Stationary.CreatePath(statLoc));
                    lastRailsTrajSyncUnscaledTime = Time.unscaledTime;
                }
                catch { }
            }

            if (catcherPhys && !towerPhys && WorldView.main != null && catcherRocket.rb2d != null)
            {
                Vector2 targetLocalCoM = WorldView.ToLocalPosition(desiredGlobalPos);
                float uprightDeg = (float)(Math.Atan2(desiredGlobalPos.y, desiredGlobalPos.x) * Mathf.Rad2Deg - 90.0);
                if (!float.IsNaN(targetLocalCoM.x) && !float.IsInfinity(targetLocalCoM.x) &&
                    !float.IsNaN(targetLocalCoM.y) && !float.IsInfinity(targetLocalCoM.y) &&
                    !float.IsNaN(uprightDeg) && !float.IsInfinity(uprightDeg))
                {
                    ZeroCatcherGravityScale();
                    catcherRocket.rb2d.rotation = uprightDeg;
                    catcherRocket.rb2d.transform.eulerAngles = new Vector3(0f, 0f, uprightDeg);
                    ((I_Physics)catcherRocket).LocalPosition = targetLocalCoM;
                    catcherRocket.rb2d.linearVelocity = Vector2.zero;
                    catcherRocket.rb2d.angularVelocity = 0f;
                }
            }
        }

        public static void SyncClampedRocketsOnRails()
        {
            for (int i = ActiveClamps.Count - 1; i >= 0; i--)
            {
                MechazillaCatchClamp c = ActiveClamps[i];
                if (c == null)
                {
                    ActiveClamps.RemoveAt(i);
                    continue;
                }
                if (!c.IsClamped)
                    continue;

                if (c.catcherRocket == null)
                {
                    c.CleanupImmediate();
                    continue;
                }

                if (c.ClampedTower == null)
                {
                    c.ReleaseClamp();
                    continue;
                }

                bool realtimePhys = WorldTime.main == null || WorldTime.main.realtimePhysics.Value;
                bool catcherPhys = c.catcherRocket.gameObject.activeInHierarchy &&
                                   c.catcherRocket.physics != null &&
                                   c.catcherRocket.physics.PhysicsMode &&
                                   c.catcherRocket.rb2d != null &&
                                   c.catcherRocket.rb2d.simulated;
                bool towerPhys = c.ClampedTower.gameObject.activeInHierarchy &&
                                 c.ClampedTower.physics != null &&
                                 c.ClampedTower.physics.PhysicsMode &&
                                 c.ClampedTower.rb2d != null &&
                                 c.ClampedTower.rb2d.simulated;
                bool bothPhys = realtimePhys && catcherPhys && towerPhys;

                if (bothPhys)
                {
                    if (c.ShouldReleaseFromIntentionalPlayerThrottle())
                    {
                        c.ReleaseClamp();
                        continue;
                    }

                    if (c.needsPostReloadSnap || !c.wasBothInPhysicsMode || c.needsReapplyPassThrough)
                    {
                        c.RestoreClampAfterPhysicsReload();
                    }
                    else
                    {
                        c.ApplyRigidLockPose(false);
                    }
                    c.wasBothInPhysicsMode = true;
                }
                else
                {
                    c.wasBothInPhysicsMode = false;
                    c.needsReapplyPassThrough = true;
                    c.needsPostReloadSnap = true;
                    c.manualThrottleReleaseTimer = 0f;
                    c.lastThrottleCheckUnscaledTime = -1f;
                    c.ApplyRailsOrUnloadedLock(catcherPhys, towerPhys);
                }
            }
        }

        public void ReleaseClamp()
        {
            RestoreCatcherGravityScale();

            Vector2 releaseVel = (ClampedTower != null && ClampedTower.rb2d != null)
                ? ClampedTower.rb2d.linearVelocity
                : Vector2.zero;

            if (catcherRocket != null && catcherRocket.rb2d != null)
            {
                catcherRocket.rb2d.linearVelocity = releaseVel;
                catcherRocket.rb2d.angularVelocity = 0f;
            }

            IsClamped = false;
            hasSavedLockPose = false;
            hasSavedGlobalPose = false;
            savedPlanet = null;
            savedRelRightMeters = 0.0;
            savedRelUpMeters = 0.0;
            savedRelRotDeg = 0f;
            wasBothInPhysicsMode = false;
            needsReapplyPassThrough = false;
            needsPostReloadSnap = false;
            manualThrottleReleaseTimer = 0f;
            lastThrottleCheckUnscaledTime = -1f;
            settleCompleted = false;
            settleTimer = 0f;
            lastSettleFixedTime = -999f;
            settleCushionOffset = Vector2.zero;
            settleInitialRelVel = Vector2.zero;
            settleStartRbPos = Vector2.zero;
            settleStartLocalInTower = Vector2.zero;
            settleStartRelAngleDeg = 0f;
            settleStartAGL = 0.0;
            ClampedTower = null;

            if (ignoredPairs.Count > 0)
            {
                postReleaseGraceActive = true;
                releaseUnscaledTime = Time.unscaledTime;
                IsPassThroughActive = true;
            }
            else
            {
                IsPassThroughActive = false;
                cachedCatcherCols = null;
                cachedTowerCols = null;
                cachedCatcherPartCount = -1;
                cachedTowerPartCount = -1;
            }
        }

        void FixedUpdate()
        {
            if (catcherRocket == null)
            {
                CleanupImmediate();
                return;
            }

            if (IsClamped)
            {
                bool realtimePhys = WorldTime.main == null || WorldTime.main.realtimePhysics.Value;
                bool catcherPhys = catcherRocket.gameObject.activeInHierarchy &&
                                   catcherRocket.physics != null &&
                                   catcherRocket.physics.PhysicsMode &&
                                   catcherRocket.rb2d != null &&
                                   catcherRocket.rb2d.simulated;
                bool towerPhys = ClampedTower != null &&
                                 ClampedTower.gameObject.activeInHierarchy &&
                                 ClampedTower.physics != null &&
                                 ClampedTower.physics.PhysicsMode &&
                                 ClampedTower.rb2d != null &&
                                 ClampedTower.rb2d.simulated;
                bool bothPhys = realtimePhys && catcherPhys && towerPhys;

                if (bothPhys)
                {
                    if (ShouldReleaseFromIntentionalPlayerThrottle())
                    {
                        ReleaseClamp();
                        return;
                    }

                    if (needsPostReloadSnap || !wasBothInPhysicsMode || needsReapplyPassThrough)
                    {
                        RestoreClampAfterPhysicsReload();
                    }
                    else
                    {
                        ApplyRigidLockPose(true);
                    }
                    wasBothInPhysicsMode = true;
                }
                else
                {
                    wasBothInPhysicsMode = false;
                    needsReapplyPassThrough = true;
                    needsPostReloadSnap = true;
                    manualThrottleReleaseTimer = 0f;
                    lastThrottleCheckUnscaledTime = -1f;
                    ApplyRailsOrUnloadedLock(catcherPhys, towerPhys);
                }

                if (IsClamped && ClampedTower != null &&
                    (GetPartCount(catcherRocket) != cachedCatcherPartCount || GetPartCount(ClampedTower) != cachedTowerPartCount))
                {
                    ApplyPassThroughOnce(catcherRocket, ClampedTower);
                }
                return;
            }

            if (postReleaseGraceActive)
            {
                bool expired = (Time.unscaledTime - releaseUnscaledTime) >= PostReleaseGraceSeconds;
                bool farApart = false;
                if (!expired && towerRocket != null)
                {
                    if (catcherRocket.location != null && towerRocket.location != null &&
                        catcherRocket.location.Value.planet == towerRocket.location.Value.planet)
                    {
                        Double2 diff = GetGlobalPos(catcherRocket) - GetGlobalPos(towerRocket);
                        farApart = diff.magnitude > PostReleaseClearanceMeters;
                    }
                    else
                    {
                        farApart = true;
                    }
                }
                else if (towerRocket == null)
                {
                    expired = true;
                }

                if (expired || farApart)
                {
                    RestoreIgnoredCollisions();
                    postReleaseGraceActive = false;
                    IsPassThroughActive = false;
                    towerRocket = null;
                }
                return;
            }

            if (IsPassThroughActive && towerRocket != null &&
                (GetPartCount(catcherRocket) != cachedCatcherPartCount || GetPartCount(towerRocket) != cachedTowerPartCount))
            {
                ApplyPassThroughOnce(catcherRocket, towerRocket);
            }
        }

        void LateUpdate()
        {
            if (!IsClamped || catcherRocket == null || ClampedTower == null)
                return;

            bool realtimePhys = WorldTime.main == null || WorldTime.main.realtimePhysics.Value;
            bool catcherPhys = catcherRocket.gameObject.activeInHierarchy &&
                               catcherRocket.physics != null &&
                               catcherRocket.physics.PhysicsMode &&
                               catcherRocket.rb2d != null &&
                               catcherRocket.rb2d.simulated;
            bool towerPhys = ClampedTower.gameObject.activeInHierarchy &&
                             ClampedTower.physics != null &&
                             ClampedTower.physics.PhysicsMode &&
                             ClampedTower.rb2d != null &&
                             ClampedTower.rb2d.simulated;
            if (realtimePhys && catcherPhys && towerPhys && !needsPostReloadSnap)
            {
                ApplyRigidLockPose(false);
            }
        }
    }

    [DefaultExecutionOrder(10050)]
    sealed class MechazillaCatchClampRailsRunner : MonoBehaviour
    {
        void FixedUpdate()
        {
            MechazillaCatchClamp.SyncClampedRocketsOnRails();
        }

        void Update()
        {
            MechazillaCatchClamp.SyncClampedRocketsOnRails();
        }

        void LateUpdate()
        {
            MechazillaCatchClamp.SyncClampedRocketsOnRails();
        }
    }
}
