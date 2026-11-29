using System;
using System.Collections.Generic;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    [DefaultExecutionOrder(500)]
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
        Vector2 savedLocalOffsetInTower;
        float savedRelAngleDeg;
        bool hasSavedLockPose = false;
        float nextCollisionRefreshUnscaledTime = 0f;
        bool postReleaseGraceActive = false;
        float releaseUnscaledTime = -999f;

        readonly List<ColliderPair> ignoredPairs = new List<ColliderPair>();
        readonly HashSet<long> ignoredPairKeys = new HashSet<long>();

        static long MakePairKey(Collider2D a, Collider2D b)
        {
            int idA = a.GetInstanceID();
            int idB = b.GetInstanceID();
            return (((long)idA) << 32) ^ (uint)idB;
        }

        static Double2 GetGlobalPos(Rocket r)
        {
            if (r == null || r.location == null) return Double2.zero;
            if (r.physics != null && r.physics.PhysicsMode && WorldView.main != null && r.rb2d != null)
                return WorldView.ToGlobalPosition(r.rb2d.worldCenterOfMass);
            return r.location.Value.position;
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
            if (!ActiveClamps.Contains(this))
                ActiveClamps.Add(this);
        }

        void OnDisable()
        {
            CleanupImmediate();
        }

        void OnDestroy()
        {
            CleanupImmediate();
            ActiveClamps.Remove(this);
        }

        void CleanupImmediate()
        {
            RestoreIgnoredCollisions();
            IsClamped = false;
            IsPassThroughActive = false;
            postReleaseGraceActive = false;
            hasSavedLockPose = false;
            ClampedTower = null;
        }

        public void EnablePassThrough(Rocket catcher, Rocket tower)
        {
            if (catcher == null || tower == null || catcher == tower)
                return;

            if (towerRocket != null && towerRocket != tower)
                RestoreIgnoredCollisions();

            catcherRocket = catcher;
            towerRocket = tower;
            postReleaseGraceActive = false;
            IsPassThroughActive = true;
            RefreshIgnoredCollisions();
            nextCollisionRefreshUnscaledTime = Time.unscaledTime + 0.5f;
        }

        void RefreshIgnoredCollisions()
        {
            if (catcherRocket == null || towerRocket == null)
                return;

            Collider2D[] colsA = catcherRocket.GetComponentsInChildren<Collider2D>(true);
            Collider2D[] colsB = towerRocket.GetComponentsInChildren<Collider2D>(true);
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
                    Physics2D.IgnoreCollision(cA, cB, true);
                    long key = MakePairKey(cA, cB);
                    if (ignoredPairKeys.Add(key))
                        ignoredPairs.Add(new ColliderPair { A = cA, B = cB });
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
        }

        void EngageClampInternal(Rocket catcher, Rocket tower)
        {
            if (catcher == null || tower == null)
                return;

            EnablePassThrough(catcher, tower);

            if (catcher.rb2d != null && tower.rb2d != null)
            {
                Vector2 delta = catcher.rb2d.position - tower.rb2d.position;
                float invRad = -tower.rb2d.rotation * Mathf.Deg2Rad;
                float cosA = Mathf.Cos(invRad);
                float sinA = Mathf.Sin(invRad);
                savedLocalOffsetInTower = new Vector2(delta.x * cosA - delta.y * sinA, delta.x * sinA + delta.y * cosA);
                savedRelAngleDeg = Mathf.DeltaAngle(tower.rb2d.rotation, catcher.rb2d.rotation);
                hasSavedLockPose = true;

                catcher.rb2d.linearVelocity = tower.rb2d.linearVelocity;
                catcher.rb2d.angularVelocity = 0f;
            }

            IsClamped = true;
            ClampedTower = tower;
        }

        void ApplyRigidLockPose()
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
                if (!hasSavedLockPose)
                {
                    Vector2 delta = catcherRocket.rb2d.position - ClampedTower.rb2d.position;
                    float invRad = -ClampedTower.rb2d.rotation * Mathf.Deg2Rad;
                    float invCos = Mathf.Cos(invRad);
                    float invSin = Mathf.Sin(invRad);
                    savedLocalOffsetInTower = new Vector2(delta.x * invCos - delta.y * invSin, delta.x * invSin + delta.y * invCos);
                    savedRelAngleDeg = Mathf.DeltaAngle(ClampedTower.rb2d.rotation, catcherRocket.rb2d.rotation);
                    hasSavedLockPose = true;
                }

                float rad = ClampedTower.rb2d.rotation * Mathf.Deg2Rad;
                float cosA = Mathf.Cos(rad);
                float sinA = Mathf.Sin(rad);
                Vector2 worldOffset = new Vector2(
                    savedLocalOffsetInTower.x * cosA - savedLocalOffsetInTower.y * sinA,
                    savedLocalOffsetInTower.x * sinA + savedLocalOffsetInTower.y * cosA);
                Vector2 targetRbPos = ClampedTower.rb2d.position + worldOffset;
                float targetRot = ClampedTower.rb2d.rotation + savedRelAngleDeg;

                catcherRocket.rb2d.linearVelocity = ClampedTower.rb2d.linearVelocity;
                catcherRocket.rb2d.angularVelocity = 0f;
                catcherRocket.rb2d.position = targetRbPos;
                catcherRocket.rb2d.rotation = targetRot;
            }
        }

        public void ReleaseClamp()
        {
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
                ApplyRigidLockPose();
                if (IsClamped && ClampedTower != null && Time.unscaledTime >= nextCollisionRefreshUnscaledTime)
                {
                    RefreshIgnoredCollisions();
                    nextCollisionRefreshUnscaledTime = Time.unscaledTime + 0.5f;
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

            if (IsPassThroughActive && towerRocket != null && Time.unscaledTime >= nextCollisionRefreshUnscaledTime)
            {
                RefreshIgnoredCollisions();
                nextCollisionRefreshUnscaledTime = Time.unscaledTime + 0.5f;
            }
        }
    }
}
