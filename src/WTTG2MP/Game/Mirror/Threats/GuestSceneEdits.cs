using System.Collections.Generic;
using UnityEngine;

namespace WTTG2MP.Game.Mirror.Threats
{
    /// <summary>
    /// Changes a guest mirror world makes to the game's own scene objects (not to its puppets): the first original value
    /// of each one is recorded, and <see cref="Restore"/> puts it back when the world resets (R175).
    /// </summary>
    static class GuestSceneEdits
    {
        static readonly Dictionary<Behaviour, bool> behaviours = new Dictionary<Behaviour, bool>();
        static readonly Dictionary<Collider, bool> colliders = new Dictionary<Collider, bool>();
        static readonly Dictionary<Animator, bool> rootMotion = new Dictionary<Animator, bool>();

        public static void Disable(Behaviour b)
        {
            if (b == null) return;
            if (!behaviours.ContainsKey(b)) behaviours[b] = b.enabled;
            b.enabled = false;
        }

        public static void Disable(Collider c)
        {
            if (c == null) return;
            if (!colliders.ContainsKey(c)) colliders[c] = c.enabled;
            c.enabled = false;
        }

        public static void NoRootMotion(Animator a)
        {
            if (a == null) return;
            if (!rootMotion.ContainsKey(a)) rootMotion[a] = a.applyRootMotion;
            a.applyRootMotion = false;
        }

        /// <summary>Puts back every recorded value on objects that still exist, then forgets them.</summary>
        public static void Restore()
        {
            foreach (KeyValuePair<Behaviour, bool> kv in behaviours)
                if (kv.Key != null) kv.Key.enabled = kv.Value;
            foreach (KeyValuePair<Collider, bool> kv in colliders)
                if (kv.Key != null) kv.Key.enabled = kv.Value;
            foreach (KeyValuePair<Animator, bool> kv in rootMotion)
                if (kv.Key != null) kv.Key.applyRootMotion = kv.Value;
            behaviours.Clear();
            colliders.Clear();
            rootMotion.Clear();
        }
    }
}
