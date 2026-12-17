using System;
using System.IO;
using FistVR;
using UnityEngine;

namespace H3MPWeaponSync.State
{
    /// <summary>
    /// Game-logic state of a weapon type that H3MP does not sync. Captured on the controller,
    /// applied on everyone else. Each handler is isolated with try/catch by the caller.
    /// </summary>
    internal abstract class Handler
    {
        public abstract byte Code { get; }
        public abstract string Name { get; }
        public abstract bool Enabled { get; }
        public abstract bool Matches(FVRFireArm fa);
        public abstract void Capture(FVRFireArm fa, BinaryWriter w);
        /// <param name="prev">previously applied payload for this weapon, null if none</param>
        public abstract void Apply(FVRFireArm fa, BinaryReader r, BinaryReader prev, RemoteState rs);
    }

    internal static class Semantics
    {
        internal static readonly Handler[] Handlers = { new RevolverHandler(), new HandgunHandler(), new ClosedBoltHandler() };

        internal static Handler For(FVRFireArm fa)
        {
            for (int i = 0; i < Handlers.Length; ++i)
            {
                if (Handlers[i].Enabled && Handlers[i].Matches(fa)) return Handlers[i];
            }
            return null;
        }

        internal static Handler ByCode(byte code)
        {
            for (int i = 0; i < Handlers.Length; ++i)
            {
                if (Handlers[i].Code == code) return Handlers[i];
            }
            return null;
        }

        /// <summary>
        /// Spring-driven parts (slide, bolt, charging handle) are positioned by the semantic layer
        /// (freeze + place while held / locked) instead of the transform mirror, so the weapon's own
        /// physics keeps animating shots normally.
        /// </summary>
        internal static bool IsDrivenBySemantics(Component c)
        {
            if (c == null) return false;
            if (StateSync.CfgHandgun.Value && c.GetComponent<HandgunSlide>() != null) return true;
            if (StateSync.CfgClosedBolt.Value && (c.GetComponent<ClosedBolt>() != null || c.GetComponent<ClosedBoltHandle>() != null)) return true;
            return false;
        }

        internal static void Sound(FVRFireArm fa, FirearmAudioEventType t)
        {
            if (!StateSync.CfgSounds.Value) return;
            try { fa.PlayAudioEvent(t, 1f); }
            catch (Exception) { }
        }

        /// <summary>Same position classification the game uses for slides/bolts/handles.</summary>
        internal static int ClassifyPos(float cur, float fwd, float lockZ, float rear)
        {
            if (Mathf.Abs(cur - fwd) < 0.001f) return 0; // Forward
            if (Mathf.Abs(cur - lockZ) < 0.001f) return 2; // Locked
            if (Mathf.Abs(cur - rear) < 0.001f) return 4; // Rear
            return cur > lockZ ? 1 : 3; // ForwardToMid : LockedToRear
        }

        internal static float Smooth(float cur, float target, float dt)
        {
            float s = StateSync.CfgSmoothing.Value;
            if (s <= 0f) return target;
            float v = Mathf.Lerp(cur, target, 1f - Mathf.Exp(-dt * s));
            if (Mathf.Abs(v - target) < 0.0002f) v = target;
            return v;
        }
    }

    // ------------------------------------------------------------------ Revolver

    internal class RevolverHandler : Handler
    {
        public override byte Code { get { return 1; } }
        public override string Name { get { return "Revolver"; } }
        public override bool Enabled { get { return StateSync.CfgRevolver.Value; } }
        public override bool Matches(FVRFireArm fa) { return fa is Revolver; }

        public override void Capture(FVRFireArm fa, BinaryWriter w)
        {
            Revolver rev = (Revolver)fa;
            w.Write(rev.m_isCylinderArmLocked);
            w.Write(rev.CylinderArmRot);
            w.Write(rev.m_isHammerLocked);
            w.Write(rev.m_hammerCurrentRot);
        }

        public override void Apply(FVRFireArm fa, BinaryReader r, BinaryReader prev, RemoteState rs)
        {
            Revolver rev = (Revolver)fa;
            bool locked = r.ReadBoolean();
            float armRot = r.ReadSingle();
            bool hammer = r.ReadBoolean();
            float hammerRot = r.ReadSingle();

            if (prev != null)
            {
                bool pLocked = prev.ReadBoolean();
                prev.ReadSingle();
                bool pHammer = prev.ReadBoolean();
                if (pLocked != locked) Semantics.Sound(fa, locked ? FirearmAudioEventType.BreachClose : FirearmAudioEventType.BreachOpen);
                if (!pHammer && hammer) Semantics.Sound(fa, FirearmAudioEventType.Prefire);
            }

            // Logic state, so the revolver behaves right if someone else grabs it next
            rev.m_isCylinderArmLocked = locked;
            rev.m_wasCylinderArmLocked = locked;
            rev.CylinderArmRot = locked ? 0f : armRot;
            if (!locked) rev.m_hasEjectedSinceOpening = true; // controller already ejected when opening
            rev.m_isHammerLocked = hammer;
            rev.m_hammerCurrentRot = hammerRot;

            // Visuals (also covered by the part mirror, but keep it right if that is switched off)
            if (rev.CylinderArm != null)
            {
                float a = locked ? 0f : armRot;
                if (rev.IsCylinderArmZ) rev.CylinderArm.localEulerAngles = new Vector3(a, 0f, 0f);
                else if (rev.IsCylinderArmY) rev.CylinderArm.localEulerAngles = new Vector3(0f, a, 0f);
                else rev.CylinderArm.localEulerAngles = new Vector3(0f, 0f, a);
            }
            if (rev.Hammer != null && !rev.isChiappaHammer)
            {
                rev.Hammer.localEulerAngles = new Vector3(hammerRot, 0f, 0f);
            }
            bool accessible = !locked && Mathf.Abs(armRot) > 15f;
            if (rev.Chambers != null)
            {
                for (int i = 0; i < rev.Chambers.Length; ++i)
                {
                    if (rev.Chambers[i] != null) rev.Chambers[i].IsAccessible = accessible;
                }
            }
        }
    }

    // ------------------------------------------------------------------ Handgun

    internal class HandgunHandler : Handler
    {
        public override byte Code { get { return 2; } }
        public override string Name { get { return "Handgun"; } }
        public override bool Enabled { get { return StateSync.CfgHandgun.Value; } }
        public override bool Matches(FVRFireArm fa) { return fa is Handgun; }

        public override void Capture(FVRFireArm fa, BinaryWriter w)
        {
            Handgun hg = (Handgun)fa;
            HandgunSlide s = hg.Slide;
            bool held = s != null && s.IsHeld;
            bool lockUp = hg.IsSlideLockUp;
            byte pos = s == null ? (byte)0 : (byte)s.CurPos;
            bool overrideSlide = s != null && (held || (lockUp && s.CurPos >= HandgunSlide.SlidePos.Locked));

            w.Write(hg.m_isSafetyEngaged);
            w.Write(lockUp);
            w.Write(hg.m_isSlideLockMechanismEngaged);
            w.Write(hg.IsMagReleaseHeldDown);
            w.Write(overrideSlide);
            // Only send the exact slide position while it is overridden, otherwise shots would make the state "change" every tick
            w.Write(overrideSlide && s != null ? s.m_slideZ_current : 0f);
            w.Write(overrideSlide ? pos : (byte)0);
        }

        public override void Apply(FVRFireArm fa, BinaryReader r, BinaryReader prev, RemoteState rs)
        {
            Handgun hg = (Handgun)fa;
            bool safety = r.ReadBoolean();
            bool lockUp = r.ReadBoolean();
            bool mech = r.ReadBoolean();
            bool magRel = r.ReadBoolean();
            bool overrideSlide = r.ReadBoolean();
            float z = r.ReadSingle();
            r.ReadByte();

            if (hg.m_isSafetyEngaged != safety && hg.HasSafety)
            {
                hg.m_isSafetyEngaged = safety;
                hg.UpdateSafetyPos();
                Semantics.Sound(fa, FirearmAudioEventType.Safety);
            }
            if (hg.IsSlideLockUp && !lockUp && prev != null)
            {
                Semantics.Sound(fa, FirearmAudioEventType.BoltRelease);
            }
            hg.IsSlideLockUp = lockUp;
            if (hg.m_isSlideLockMechanismEngaged != mech)
            {
                hg.m_isSlideLockMechanismEngaged = mech;
                Semantics.Sound(fa, FirearmAudioEventType.FireSelector);
            }
            hg.IsMagReleaseHeldDown = magRel;

            rs.SlideOverride = overrideSlide;
            rs.SlideZ = z;
            rs.SlideLockUp = lockUp;
        }

        /// <summary>Replaces HandgunSlide.UpdateSlide for a remote weapon whose slide is held / locked by its controller.</summary>
        internal static void PlaceSlide(HandgunSlide s, RemoteState rs)
        {
            float z = Semantics.Smooth(s.m_slideZ_current, rs.SlideZ, Time.deltaTime);
            s.m_curSlideSpeed = 0f;
            if (Mathf.Abs(z - s.m_slideZ_current) > Mathf.Epsilon)
            {
                s.m_slideZ_current = z;
                Vector3 lp = s.transform.localPosition;
                s.transform.localPosition = new Vector3(lp.x, lp.y, z);
            }
            s.CurPos = (HandgunSlide.SlidePos)Semantics.ClassifyPos(s.m_slideZ_current, s.m_slideZ_forward, s.m_slideZ_lock, s.m_slideZ_rear);
            s.LastPos = s.CurPos; // no slide events (ejecting/chambering) on remote copies, H3MP syncs rounds
            if (s.Handgun != null) s.Handgun.IsSlideLockUp = rs.SlideLockUp;
        }
    }

    // ------------------------------------------------------------------ ClosedBoltWeapon (most rifles / SMGs)

    internal class ClosedBoltHandler : Handler
    {
        public override byte Code { get { return 3; } }
        public override string Name { get { return "ClosedBolt"; } }
        public override bool Enabled { get { return StateSync.CfgClosedBolt.Value; } }
        public override bool Matches(FVRFireArm fa) { return fa is ClosedBoltWeapon; }

        public override void Capture(FVRFireArm fa, BinaryWriter w)
        {
            ClosedBoltWeapon cbw = (ClosedBoltWeapon)fa;
            ClosedBolt b = cbw.Bolt;
            ClosedBoltHandle h = cbw.HasHandle ? cbw.Handle : null;

            bool boltLocked = b != null && b.m_isBoltLocked;
            bool boltHeld = b != null && (b.IsHeld || b.m_isHandleHeld);
            bool boltOverride = b != null && (boltHeld || (boltLocked && b.CurPos >= ClosedBolt.BoltPos.Locked));

            bool handleHeld = h != null && h.IsHeld;
            bool handleOverride = h != null && (handleHeld || (h.m_isAtLockAngle && h.CurPos != ClosedBoltHandle.HandlePos.Forward));

            w.Write(boltLocked);
            w.Write(boltOverride);
            w.Write(boltOverride ? b.m_boltZ_current : 0f);
            w.Write(h != null);
            w.Write(handleOverride);
            w.Write(handleOverride ? h.m_posZ_current : 0f);
            w.Write(h != null ? h.m_currentRot : 0f);
            w.Write(h != null && h.m_isAtLockAngle);
            w.Write(cbw.IsMagReleaseButtonHeld);
        }

        public override void Apply(FVRFireArm fa, BinaryReader r, BinaryReader prev, RemoteState rs)
        {
            ClosedBoltWeapon cbw = (ClosedBoltWeapon)fa;
            bool boltLocked = r.ReadBoolean();
            bool boltOverride = r.ReadBoolean();
            float boltZ = r.ReadSingle();
            bool hasHandle = r.ReadBoolean();
            bool handleOverride = r.ReadBoolean();
            float handleZ = r.ReadSingle();
            float handleRot = r.ReadSingle();
            bool atLock = r.ReadBoolean();
            bool magRel = r.ReadBoolean();

            if (cbw.Bolt != null)
            {
                if (cbw.Bolt.m_isBoltLocked && !boltLocked && prev != null) Semantics.Sound(fa, FirearmAudioEventType.BoltRelease);
                cbw.Bolt.m_isBoltLocked = boltLocked;
            }
            ClosedBoltHandle h = cbw.HasHandle ? cbw.Handle : null;
            if (h != null && hasHandle)
            {
                h.m_isAtLockAngle = atLock;
                if (h.UsesRotation && Mathf.Abs(h.m_currentRot - handleRot) > 0.1f)
                {
                    h.m_currentRot = handleRot;
                    h.transform.localEulerAngles = new Vector3(0f, 0f, handleRot);
                }
            }
            cbw.IsMagReleaseButtonHeld = magRel;

            rs.BoltOverride = boltOverride;
            rs.BoltZ = boltZ;
            rs.HandleOverride = handleOverride && h != null;
            rs.HandleZ = handleZ;
        }

        internal static void PlaceBolt(ClosedBolt b, RemoteState rs)
        {
            float z = Semantics.Smooth(b.m_boltZ_current, rs.BoltZ, Time.deltaTime);
            b.m_curBoltSpeed = 0f;
            if (Mathf.Abs(z - b.m_boltZ_current) > Mathf.Epsilon)
            {
                b.m_boltZ_current = z;
                Vector3 lp = b.transform.localPosition;
                b.transform.localPosition = new Vector3(lp.x, lp.y, z);
            }
            b.CurPos = (ClosedBolt.BoltPos)Semantics.ClassifyPos(b.m_boltZ_current, b.m_boltZ_forward, b.m_boltZ_lock, b.m_boltZ_rear);
            b.LastPos = b.CurPos;
            if (b.Weapon != null) b.Weapon.IsBreachOpenForGasOut = b.CurPos >= ClosedBolt.BoltPos.ForwardToMid;
        }

        internal static void PlaceHandle(ClosedBoltHandle h, RemoteState rs)
        {
            float z = Semantics.Smooth(h.m_posZ_current, rs.HandleZ, Time.deltaTime);
            h.m_curSpeed = 0f;
            if (Mathf.Abs(z - h.m_posZ_current) > Mathf.Epsilon)
            {
                h.m_posZ_current = z;
                Vector3 lp = h.transform.localPosition;
                h.transform.localPosition = new Vector3(lp.x, lp.y, z);
            }
            h.CurPos = (ClosedBoltHandle.HandlePos)Semantics.ClassifyPos(h.m_posZ_current, h.m_posZ_forward, h.m_posZ_lock, h.m_posZ_rear);
            h.LastPos = h.CurPos;
        }
    }
}
