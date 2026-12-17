using System;
using System.Collections.Generic;
using System.IO;
using FistVR;
using H3MP;
using H3MP.Networking;
using H3MP.Tracking;
using UnityEngine;

namespace H3MPWeaponSync.State
{
    /// <summary>State of a weapon WE control: what we last sent.</summary>
    internal class LocalState
    {
        public FVRFireArm Fa;
        public int TrackedID;
        public PartSet Set;
        public Vector3[] SentPos;
        public Quaternion[] SentRot;
        public byte SemCode;
        public byte[] SentSemantic;
        public bool Touched;
        public float LastFull;
        public int SeenTick;
    }

    /// <summary>State of a weapon SOMEONE ELSE controls: what we received and apply.</summary>
    internal class RemoteState
    {
        public int TrackedID;
        public int Sender;
        public FVRFireArm Fa;
        public PartSet Set;
        public Dictionary<int, PartPose> Targets = new Dictionary<int, PartPose>();
        public byte SemCode;
        public byte[] Semantic;

        // Spring-driven parts placed by the semantic layer
        public bool SlideOverride;
        public float SlideZ;
        public bool SlideLockUp;
        public bool BoltOverride;
        public float BoltZ;
        public bool HandleOverride;
        public float HandleZ;
    }

    internal static class Sync
    {
        private const float PosEpsilon = 0.0003f; // 0.3 mm
        private const float AngleEpsilon = 0.3f; // degrees

        private static readonly Dictionary<FVRFireArm, LocalState> locals = new Dictionary<FVRFireArm, LocalState>();
        private static readonly Dictionary<int, RemoteState> remotes = new Dictionary<int, RemoteState>();
        private static readonly Dictionary<FVRFireArm, RemoteState> remoteByFa = new Dictionary<FVRFireArm, RemoteState>();
        private static readonly List<FVRFireArm> tmpFa = new List<FVRFireArm>();
        private static readonly List<int> tmpIds = new List<int>();
        private static readonly HashSet<string> failedOnce = new HashSet<string>();
        private static int tick;

        internal static void Reset()
        {
            locals.Clear();
            remotes.Clear();
            remoteByFa.Clear();
        }

        internal static bool TryGetRemote(FVRFireArm fa, out RemoteState rs)
        {
            rs = null;
            if (fa == null || remoteByFa.Count == 0) return false;
            return remoteByFa.TryGetValue(fa, out rs) && rs != null;
        }

        private static void LogFailOnce(string key, Exception e)
        {
            if (failedOnce.Add(key)) StateSync.Log.LogError(key + " failed (further errors of this kind are not logged): " + e);
        }

        // ------------------------------------------------------------------ sending

        internal static void SendTick()
        {
            ++tick;
            float now = Time.realtimeSinceStartup;
            float keepalive = Mathf.Max(1f, StateSync.CfgKeepalive.Value);
            bool mirror = StateSync.CfgMirror.Value;

            foreach (KeyValuePair<FVRPhysicalObject, TrackedItem> kv in GameManager.trackedItemByItem)
            {
                FVRFireArm fa = kv.Key as FVRFireArm;
                TrackedItem ti = kv.Value;
                if (fa == null || ti == null || ti.data == null) continue;
                if (ti.data.controller != GameManager.ID || ti.data.trackedID < 0) continue;

                try
                {
                    SendWeapon(fa, ti.data.trackedID, now, keepalive, mirror);
                }
                catch (Exception e)
                {
                    LogFailOnce("Send " + fa.GetType().Name, e);
                }
            }

            // Forget weapons we no longer control
            tmpFa.Clear();
            foreach (KeyValuePair<FVRFireArm, LocalState> kv in locals)
            {
                if (kv.Key == null || kv.Value.SeenTick != tick) tmpFa.Add(kv.Key);
            }
            for (int i = 0; i < tmpFa.Count; ++i) locals.Remove(tmpFa[i]);
        }

        private static void SendWeapon(FVRFireArm fa, int trackedID, float now, float keepalive, bool mirror)
        {
            LocalState ls;
            Handler handler = Semantics.For(fa);
            if (!locals.TryGetValue(fa, out ls) || ls.TrackedID != trackedID)
            {
                // First time we control this weapon: remember its current pose as "already known" by everyone
                ls = new LocalState();
                ls.Fa = fa;
                ls.TrackedID = trackedID;
                ls.Set = GetSet(fa);
                ls.SentPos = new Vector3[ls.Set.Parts.Length];
                ls.SentRot = new Quaternion[ls.Set.Parts.Length];
                for (int i = 0; i < ls.Set.Parts.Length; ++i)
                {
                    if (ls.Set.Parts[i] == null) continue;
                    ls.SentPos[i] = ls.Set.Parts[i].localPosition;
                    ls.SentRot[i] = ls.Set.Parts[i].localRotation;
                }
                ls.SemCode = handler == null ? (byte)0 : handler.Code;
                ls.SentSemantic = handler == null ? null : Capture(handler, fa);
                // If we take over a weapon somebody else already operated, push its state once
                RemoteState prevRemote;
                if (remoteByFa.TryGetValue(fa, out prevRemote) || remotes.ContainsKey(trackedID)) ls.Touched = true;
                ls.LastFull = now;
                locals[fa] = ls;
                RemoveRemote(trackedID);
                StateSync.Debug("Now controlling " + fa.name + " (id " + trackedID + "), " + ls.Set.Parts.Length + " moving parts, semantic=" + (handler == null ? "none" : handler.Name));
            }
            ls.SeenTick = tick;

            StateMsg msg = null;
            bool full = ls.Touched && now - ls.LastFull >= keepalive;

            // Semantic state
            byte[] sem = null;
            byte semCode = handler == null ? (byte)0 : handler.Code;
            if (handler != null)
            {
                sem = Capture(handler, fa);
            }
            bool semChanged = semCode != ls.SemCode || !Same(sem, ls.SentSemantic);
            if (semChanged || (full && sem != null))
            {
                msg = NewMsg(trackedID, full);
                msg.SemanticType = semCode;
                msg.Semantic = sem;
                if (semChanged) StateSync.Debug("Send " + (handler == null ? "?" : handler.Name) + " state of " + fa.name + " (id " + trackedID + "): " + Hex(sem));
            }

            // Moving parts
            if (mirror)
            {
                Transform[] parts = ls.Set.Parts;
                for (int i = 0; i < parts.Length; ++i)
                {
                    Transform t = parts[i];
                    if (t == null) continue;
                    Vector3 p = t.localPosition;
                    Quaternion q = t.localRotation;
                    bool changed = (p - ls.SentPos[i]).sqrMagnitude > PosEpsilon * PosEpsilon || Quaternion.Angle(q, ls.SentRot[i]) > AngleEpsilon;
                    if (changed || full)
                    {
                        if (msg == null) msg = NewMsg(trackedID, full);
                        PartPose pp;
                        pp.Hash = ls.Set.Hashes[i];
                        pp.Pos = p;
                        pp.Rot = q;
                        msg.Parts.Add(pp);
                        ls.SentPos[i] = p;
                        ls.SentRot[i] = q;
                    }
                }
            }

            if (msg == null) return;

            ls.Touched = true;
            ls.SemCode = semCode;
            ls.SentSemantic = sem;
            if (full) ls.LastFull = now;
            Net.Send(msg);
        }

        private static StateMsg NewMsg(int trackedID, bool full)
        {
            StateMsg m = new StateMsg();
            m.Sender = GameManager.ID;
            m.TrackedID = trackedID;
            m.Full = full;
            return m;
        }

        private static byte[] Capture(Handler h, FVRFireArm fa)
        {
            try
            {
                MemoryStream ms = new MemoryStream(32);
                BinaryWriter w = new BinaryWriter(ms);
                h.Capture(fa, w);
                w.Flush();
                return ms.ToArray();
            }
            catch (Exception e)
            {
                LogFailOnce("Capture " + h.Name, e);
                return null;
            }
        }

        // ------------------------------------------------------------------ receiving

        private static FVRFireArm Resolve(int trackedID, out TrackedItemData data)
        {
            data = null;
            TrackedObjectData[] arr = ThreadManager.host ? Server.objects : Client.objects;
            if (arr == null || trackedID < 0 || trackedID >= arr.Length) return null;
            data = arr[trackedID] as TrackedItemData;
            if (data == null) return null;
            TrackedItem ti = data.physicalItem;
            if (ti == null) return null;
            FVRPhysicalObject po = ti.physicalItem;
            if (po == null) return null;
            return po as FVRFireArm;
        }

        internal static void Receive(StateMsg m)
        {
            TrackedItemData data;
            FVRFireArm fa = Resolve(m.TrackedID, out data);
            if (fa == null) return;
            if (data.controller == GameManager.ID) return; // we control it, ignore stale packets

            RemoteState rs;
            if (!remotes.TryGetValue(m.TrackedID, out rs) || rs.Fa != fa)
            {
                if (rs != null && rs.Fa != null) remoteByFa.Remove(rs.Fa);
                rs = new RemoteState();
                rs.TrackedID = m.TrackedID;
                rs.Fa = fa;
                remotes[m.TrackedID] = rs;
                remoteByFa[fa] = rs;
            }
            rs.Sender = m.Sender;

            for (int i = 0; i < m.Parts.Count; ++i)
            {
                rs.Targets[m.Parts[i].Hash] = m.Parts[i];
            }

            if (m.SemanticType != 0 && m.Semantic != null)
            {
                Handler h = Semantics.ByCode(m.SemanticType);
                if (h != null && h.Enabled && h.Matches(fa))
                {
                    try
                    {
                        BinaryReader prev = null;
                        if (rs.Semantic != null && rs.SemCode == m.SemanticType) prev = new BinaryReader(new MemoryStream(rs.Semantic));
                        h.Apply(fa, new BinaryReader(new MemoryStream(m.Semantic)), prev, rs);
                        if (!Same(rs.Semantic, m.Semantic)) StateSync.Debug("Applied " + h.Name + " state to " + fa.name + " (id " + m.TrackedID + ", from player " + m.Sender + "): " + Hex(m.Semantic));
                        rs.SemCode = m.SemanticType;
                        rs.Semantic = m.Semantic;
                    }
                    catch (Exception e)
                    {
                        LogFailOnce("Apply " + h.Name, e);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ applying every frame

        internal static void ApplyTick(float dt)
        {
            if (remotes.Count == 0) return;
            bool mirror = StateSync.CfgMirror.Value;
            float s = StateSync.CfgSmoothing.Value;
            float k = s <= 0f ? 1f : 1f - Mathf.Exp(-dt * s);

            tmpIds.Clear();
            foreach (KeyValuePair<int, RemoteState> kv in remotes)
            {
                RemoteState rs = kv.Value;
                TrackedItemData data;
                FVRFireArm fa = Resolve(rs.TrackedID, out data);
                if (fa == null || fa != rs.Fa || data.controller == GameManager.ID)
                {
                    tmpIds.Add(kv.Key);
                    continue;
                }
                if (!mirror || rs.Targets.Count == 0) continue;

                try
                {
                    if (rs.Set == null) rs.Set = GetSet(fa);
                    foreach (KeyValuePair<int, PartPose> t in rs.Targets)
                    {
                        Transform tr;
                        if (!rs.Set.ByHash.TryGetValue(t.Key, out tr) || tr == null) continue;
                        if (k >= 1f)
                        {
                            tr.localPosition = t.Value.Pos;
                            tr.localRotation = t.Value.Rot;
                        }
                        else
                        {
                            tr.localPosition = Vector3.Lerp(tr.localPosition, t.Value.Pos, k);
                            tr.localRotation = Quaternion.Slerp(tr.localRotation, t.Value.Rot, k);
                        }
                    }
                }
                catch (Exception e)
                {
                    LogFailOnce("Mirror " + fa.GetType().Name, e);
                }
            }
            for (int i = 0; i < tmpIds.Count; ++i) RemoveRemote(tmpIds[i]);
        }

        private static void RemoveRemote(int trackedID)
        {
            RemoteState rs;
            if (remotes.TryGetValue(trackedID, out rs))
            {
                remotes.Remove(trackedID);
                if (rs.Fa != null) remoteByFa.Remove(rs.Fa);
                else
                {
                    // Destroyed weapon: clean up dead keys
                    tmpFa.Clear();
                    foreach (KeyValuePair<FVRFireArm, RemoteState> kv in remoteByFa) if (kv.Key == null) tmpFa.Add(kv.Key);
                    for (int i = 0; i < tmpFa.Count; ++i) remoteByFa.Remove(tmpFa[i]);
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        private static readonly Dictionary<FVRFireArm, PartSet> sets = new Dictionary<FVRFireArm, PartSet>();
        private static int setsCleanupCounter;

        private static PartSet GetSet(FVRFireArm fa)
        {
            PartSet set;
            if (sets.TryGetValue(fa, out set)) return set;
            if (++setsCleanupCounter > 64)
            {
                setsCleanupCounter = 0;
                tmpFa.Clear();
                foreach (KeyValuePair<FVRFireArm, PartSet> kv in sets) if (kv.Key == null) tmpFa.Add(kv.Key);
                for (int i = 0; i < tmpFa.Count; ++i) sets.Remove(tmpFa[i]);
            }
            try
            {
                set = MovingParts.Collect(fa);
            }
            catch (Exception e)
            {
                LogFailOnce("Collect parts of " + fa.GetType().Name, e);
                set = new PartSet { Parts = new Transform[0], Hashes = new int[0], ByHash = new Dictionary<int, Transform>() };
            }
            sets[fa] = set;
            return set;
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a == b) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; ++i) if (a[i] != b[i]) return false;
            return true;
        }

        private static string Hex(byte[] b)
        {
            if (b == null) return "-";
            return BitConverter.ToString(b);
        }
    }
}
