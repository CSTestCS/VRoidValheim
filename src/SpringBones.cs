using System.Collections.Generic;
using UnityEngine;

namespace VRoidValheim
{
    /// <summary>VRM style spring bones (hair, skirt, accessories) – a port of the reference algorithm.</summary>
    internal sealed class SpringBones
    {
        private sealed class Joint
        {
            public Transform T;
            public Transform Tail;
            public Vector3 TailLocal;       // tail position in T's local space at rest
            public Quaternion RestLocalRot;
            public Vector3 BoneAxis;
            public float LocalLength;
            public Vector3 CurrentTail, PrevTail;
            public SpringJointDef Def;
            public List<Collider> Colliders;
        }

        private sealed class Collider
        {
            public Transform T;
            public ColliderDef Def;
            public Vector3 WorldPos, WorldTail;
            public float WorldRadius;
        }

        private readonly List<Joint> joints = new List<Joint>();
        private readonly List<Collider> allColliders = new List<Collider>();
        private Transform root;
        private Vector3 lastRootPos;
        private bool initialized;

        public SpringBones(Transform root, LoadedAvatar avatar)
        {
            this.root = root;
            var groups = new List<List<Collider>>();
            foreach (var g in avatar.ColliderGroups)
            {
                var list = new List<Collider>();
                foreach (var c in g)
                {
                    var t = root.Find(c.Path);
                    if (t == null) continue;
                    var col = new Collider { T = t, Def = c };
                    list.Add(col);
                    allColliders.Add(col);
                }
                groups.Add(list);
            }

            var seen = new HashSet<Transform>();
            foreach (var chain in avatar.Springs)
            {
                var cols = new List<Collider>();
                foreach (var gi in chain.ColliderGroups)
                    if (gi >= 0 && gi < groups.Count) cols.AddRange(groups[gi]);
                foreach (var def in chain.Joints)
                {
                    var t = root.Find(def.Path);
                    if (t == null || !seen.Add(t)) continue;
                    Transform tail = def.TailPath != null ? root.Find(def.TailPath) : null;
                    Vector3 tailLocal = tail != null ? t.InverseTransformPoint(tail.position) : def.VirtualTailLocal;
                    if (tailLocal.sqrMagnitude < 1e-10f) continue;
                    joints.Add(new Joint
                    {
                        T = t,
                        Tail = tail,
                        TailLocal = tailLocal,
                        RestLocalRot = t.localRotation,
                        BoneAxis = tailLocal.normalized,
                        LocalLength = tailLocal.magnitude,
                        Def = def,
                        Colliders = cols,
                    });
                }
            }
            // Parents must be simulated before their children.
            joints.Sort((a, b) => Depth(a.T).CompareTo(Depth(b.T)));
        }

        private int Depth(Transform t)
        {
            int d = 0;
            while (t != null && t != root) { d++; t = t.parent; }
            return d;
        }

        public void Reset()
        {
            foreach (var j in joints)
            {
                j.T.localRotation = j.RestLocalRot;
                j.CurrentTail = j.PrevTail = j.T.TransformPoint(j.TailLocal);
            }
            lastRootPos = root.position;
            initialized = true;
        }

        public void Update(float dt)
        {
            if (joints.Count == 0) return;
            if (!initialized || (root.position - lastRootPos).sqrMagnitude > 4f || dt <= 0f)
            {
                Reset();
                return;
            }
            lastRootPos = root.position;
            dt = Mathf.Min(dt, 0.05f);
            float scale = root.lossyScale.x;

            foreach (var c in allColliders)
            {
                c.WorldPos = c.T.TransformPoint(c.Def.Offset);
                c.WorldTail = c.Def.IsCapsule ? c.T.TransformPoint(c.Def.Tail) : c.WorldPos;
                c.WorldRadius = c.Def.Radius * Mathf.Abs(c.T.lossyScale.x);
            }

            foreach (var j in joints)
            {
                var t = j.T;
                var d = j.Def;
                var parentRot = t.parent != null ? t.parent.rotation : Quaternion.identity;
                var restRot = parentRot * j.RestLocalRot;
                float length = j.LocalLength * Mathf.Abs(t.lossyScale.x);
                Vector3 pos = t.position;

                Vector3 inertia = (j.CurrentTail - j.PrevTail) * (1f - d.Drag);
                Vector3 stiffness = restRot * j.BoneAxis * (d.Stiffness * dt * scale);
                Vector3 external = d.GravityDir.normalized * (d.GravityPower * dt * scale);
                Vector3 next = j.CurrentTail + inertia + stiffness + external;
                next = pos + (next - pos).normalized * length;

                float hit = d.HitRadius * scale;
                foreach (var c in j.Colliders)
                {
                    Vector3 cp = c.WorldPos;
                    if (c.Def.IsCapsule) cp = ClosestOnSegment(c.WorldPos, c.WorldTail, next);
                    float r = hit + c.WorldRadius;
                    Vector3 diff = next - cp;
                    if (diff.sqrMagnitude <= r * r && diff.sqrMagnitude > 1e-12f)
                    {
                        Vector3 pushed = cp + diff.normalized * r;
                        next = pos + (pushed - pos).normalized * length;
                    }
                }

                j.PrevTail = j.CurrentTail;
                j.CurrentTail = next;

                Vector3 from = restRot * j.BoneAxis;
                Vector3 to = next - pos;
                t.rotation = Quaternion.FromToRotation(from, to) * restRot;
            }
        }

        private static Vector3 ClosestOnSegment(Vector3 a, Vector3 b, Vector3 p)
        {
            Vector3 ab = b - a;
            float len = ab.sqrMagnitude;
            if (len < 1e-10f) return a;
            float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / len);
            return a + ab * t;
        }
    }
}
