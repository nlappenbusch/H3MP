using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using FistVR;
using UnityEngine;

namespace H3MPWeaponSync.State
{
    /// <summary>
    /// Finds the moving parts of a firearm: every Transform that the weapon's own scripts reference
    /// (hammer, trigger, cylinder arm, safety lever, fire selector, ejector, latch, cover ...) plus the
    /// transforms of its interactive sub-objects (slide, bolt, charging handle, cylinder, pump ...).
    /// Parts are identified across clients by a hash of their path below the weapon root.
    /// </summary>
    internal class PartSet
    {
        public Transform[] Parts;
        public int[] Hashes;
        public Dictionary<int, Transform> ByHash;
    }

    internal static class MovingParts
    {
        private const int MaxParts = 96;

        // Base types whose own fields are not interesting (grab poses, muzzle points, QB slots ...)
        private static readonly HashSet<Type> StopTypes = new HashSet<Type>
        {
            typeof(FVRFireArm), typeof(FVRPhysicalObject), typeof(FVRInteractiveObject),
            typeof(FVRAlternateGrip), typeof(MonoBehaviour), typeof(Behaviour), typeof(Component), typeof(UnityEngine.Object), typeof(object)
        };

        private static readonly string[] ExcludedNameParts = { "pose", "grab", "muzzle", "qbslot", "holster", "spawnpoint" };

        private static readonly Dictionary<Type, List<FieldInfo>> fieldCache = new Dictionary<Type, List<FieldInfo>>();

        internal static PartSet Collect(FVRFireArm fa)
        {
            Transform root = fa.transform;
            List<Transform> found = new List<Transform>();
            HashSet<Transform> seen = new HashSet<Transform>();

            // Interactive sub-objects that belong to this weapon (not to an attachment / magazine / round)
            FVRInteractiveObject[] interactives = fa.GetComponentsInChildren<FVRInteractiveObject>(true);
            List<Component> sources = new List<Component>();
            sources.Add(fa);
            for (int i = 0; i < interactives.Length; ++i)
            {
                FVRInteractiveObject io = interactives[i];
                if (io == null || io == fa) continue;
                if (io is FVRPhysicalObject) continue;
                if (io is FVRFireArmChamber) continue;
                if (Owner(io.transform) != fa) continue;
                sources.Add(io);
                if (!Semantics.IsDrivenBySemantics(io)) Add(io.transform, fa, root, found, seen);
            }

            for (int s = 0; s < sources.Count; ++s)
            {
                Component src = sources[s];
                List<FieldInfo> fields = GetTransformFields(src.GetType());
                for (int f = 0; f < fields.Count; ++f)
                {
                    object val;
                    try { val = fields[f].GetValue(src); }
                    catch { continue; }
                    AddValue(val, fa, root, found, seen, 0);
                    if (found.Count >= MaxParts) break;
                }
                if (found.Count >= MaxParts) break;
            }

            PartSet set = new PartSet();
            set.Parts = found.ToArray();
            set.Hashes = new int[set.Parts.Length];
            set.ByHash = new Dictionary<int, Transform>();
            for (int i = 0; i < set.Parts.Length; ++i)
            {
                int h = Fnv(PathOf(set.Parts[i], root));
                set.Hashes[i] = h;
                if (!set.ByHash.ContainsKey(h)) set.ByHash.Add(h, set.Parts[i]);
            }
            return set;
        }

        private static void AddValue(object val, FVRFireArm fa, Transform root, List<Transform> found, HashSet<Transform> seen, int depth)
        {
            if (val == null) return;
            Transform t = val as Transform;
            if (t != null)
            {
                if (!Semantics.IsDrivenBySemantics(t)) Add(t, fa, root, found, seen);
                return;
            }
            if (val is UnityEngine.Object) return;
            IList list = val as IList;
            if (list != null)
            {
                for (int i = 0; i < list.Count && found.Count < MaxParts; ++i)
                {
                    AddValue(list[i], fa, root, found, seen, depth);
                }
                return;
            }
            // One level into plain serializable helper classes (e.g. lists of animated pieces)
            if (depth == 0 && val.GetType().IsClass && val.GetType().Assembly == typeof(FVRFireArm).Assembly)
            {
                List<FieldInfo> fields = GetTransformFields(val.GetType());
                for (int f = 0; f < fields.Count; ++f)
                {
                    object v;
                    try { v = fields[f].GetValue(val); }
                    catch { continue; }
                    AddValue(v, fa, root, found, seen, depth + 1);
                }
            }
        }

        private static void Add(Transform t, FVRFireArm fa, Transform root, List<Transform> found, HashSet<Transform> seen)
        {
            if (t == null || t == root || seen.Contains(t)) return;
            if (found.Count >= MaxParts) return;
            if (!t.IsChildOf(root)) return;
            if (Owner(t) != fa) return;
            string n = t.name.ToLowerInvariant();
            for (int i = 0; i < ExcludedNameParts.Length; ++i)
            {
                if (n.Contains(ExcludedNameParts[i])) return;
            }
            seen.Add(t);
            found.Add(t);
        }

        /// <summary>Nearest physical object above (or on) this transform.</summary>
        private static FVRPhysicalObject Owner(Transform t)
        {
            while (t != null)
            {
                FVRPhysicalObject po = t.GetComponent<FVRPhysicalObject>();
                if (po != null) return po;
                t = t.parent;
            }
            return null;
        }

        private static List<FieldInfo> GetTransformFields(Type type)
        {
            List<FieldInfo> result;
            if (fieldCache.TryGetValue(type, out result)) return result;
            result = new List<FieldInfo>();
            Type t = type;
            while (t != null && !StopTypes.Contains(t))
            {
                FieldInfo[] fs = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < fs.Length; ++i)
                {
                    Type ft = fs[i].FieldType;
                    if (ft == typeof(Transform) || ft == typeof(Transform[]) || ft == typeof(List<Transform>))
                    {
                        result.Add(fs[i]);
                    }
                    else if (IsHelperCollection(ft))
                    {
                        result.Add(fs[i]);
                    }
                }
                t = t.BaseType;
            }
            fieldCache[type] = result;
            return result;
        }

        private static bool IsHelperCollection(Type ft)
        {
            Type elem = null;
            if (ft.IsArray) elem = ft.GetElementType();
            else if (ft.IsGenericType && ft.GetGenericTypeDefinition() == typeof(List<>)) elem = ft.GetGenericArguments()[0];
            if (elem == null) return false;
            if (typeof(UnityEngine.Object).IsAssignableFrom(elem)) return false;
            if (!elem.IsClass || elem.Assembly != typeof(FVRFireArm).Assembly) return false;
            FieldInfo[] fs = elem.GetFields(BindingFlags.Instance | BindingFlags.Public);
            for (int i = 0; i < fs.Length; ++i)
            {
                if (fs[i].FieldType == typeof(Transform)) return true;
            }
            return false;
        }

        /// <summary>Path below root. Same-named siblings get an index so the path stays unique.</summary>
        internal static string PathOf(Transform t, Transform root)
        {
            List<string> parts = new List<string>();
            while (t != null && t != root)
            {
                Transform parent = t.parent;
                int dup = 0;
                if (parent != null)
                {
                    for (int i = 0; i < parent.childCount; ++i)
                    {
                        Transform c = parent.GetChild(i);
                        if (c == t) break;
                        if (c.name == t.name) ++dup;
                    }
                }
                parts.Add(dup == 0 ? t.name : t.name + "#" + dup);
                t = parent;
            }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        internal static int Fnv(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                for (int i = 0; i < s.Length; ++i)
                {
                    h ^= s[i];
                    h *= 16777619;
                }
                return (int)h;
            }
        }
    }
}
