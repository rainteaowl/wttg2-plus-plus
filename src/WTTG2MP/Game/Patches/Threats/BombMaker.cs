using System.Reflection;
using WTTG2MP.Core.State;
using WTTG2MP.Game.Mirror;
using WTTG2MP.Game.Mirror.Threats;

namespace WTTG2MP.Game.Patches.Threats
{
    /// <summary>
    /// WTTG2+ Bomb Maker hooks (plus-plan P2, step 4): guest kill-switch prefixes and host step/warning postfixes for
    /// BombMakerManager, BombMakerDeskPresence, BombMakerDeskJumper, BombMakerApartmentJump, BombMakerBehindJump and
    /// HitmanBehaviour.GunFlashBombMaker.
    /// </summary>
    internal static class BombMakerPatches
    {
        internal struct SulphurCheckState
        {
            public int Taken;
            public bool StampKnown;
            public float Stamp;
        }

        // Only the locked-keypad branch of triggerSulphurTimesUp re-arms the sulphur timer with a window this long. The
        // other retries (busy/power/hack, dead drop) use much shorter ones, and the Casual/vengeance exits leave it alone.
        const float KeypadDelayMinWindow = 100f;

        // BombMakerManager.triggerSulphurTimesUp()
        public static bool SulphurTimesUpPrefix(object __instance, MethodBase __originalMethod, out SulphurCheckState __state)
        {
            __state = default(SulphurCheckState);
            if (GuestSchedulers.Active() && !GuestSchedulers.Lifted(__originalMethod))
            {
                GuestSchedulers.Count(__originalMethod);
                return false;
            }
            if (OperatorFeed.HostActive())
            {
                float window;
                __state.Taken = BombMakerAdapter.SulphurTaken(__instance);
                __state.StampKnown = BombMakerAdapter.SulphurRetry(__instance, out __state.Stamp, out window);
            }
            return true;
        }

        public static void SulphurTimesUpPostfix(object __instance, SulphurCheckState __state)
        {
            if (!OperatorFeed.HostActive()) return;
            if (BombMakerAdapter.SulphurTaken(__instance) > __state.Taken)
            {
                OperatorFeed.Add(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerSulphurTaken, null);
                return;
            }
            // The call re-armed the timer (new stamp) with the long keypad window: the locked keypad stopped him.
            float stamp, window;
            if (__state.StampKnown && BombMakerAdapter.SulphurRetry(__instance, out stamp, out window)
                && stamp != __state.Stamp && window >= KeypadDelayMinWindow)
                OperatorFeed.Add(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerKeypadDelay, null);
        }

        // BombMakerManager.triggerBombMakerKill()
        public static void KillArmedPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            if (!GameCompat.HasEnemy((ENEMY_STATE)EnemySet.BombMaker)) return;
            OperatorFeed.Add(ThreatKind.BombMaker, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.BombMaker, ThreatStep.BombMakerAmbushArmed);
        }

        // BombMakerDeskPresence.AddComputerPresence()
        public static void PresenceArmedPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.BombMaker, ThreatPhase.Start);
            OperatorFeed.Step(ThreatKind.BombMaker, ThreatStep.BombMakerPresenceArmed);
        }

        // BombMakerDeskPresence.TriggerPresence()
        public static void PresenceTalkPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.BombMaker, ThreatStep.BombMakerPresenceTalk);
        }

        // BombMakerManager.ClearPresenceState()
        public static void ClearPresencePostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.BombMaker, ThreatPhase.End);
        }

        // BombMakerDeskJumper.TriggerJump()
        public static void PcKillPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.BombMaker, ThreatStep.BombMakerPcKill);
        }

        // BombMakerApartmentJump.ShoulderRotate()
        public static void DoorKillPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.BombMaker, ThreatStep.BombMakerDoorKill);
        }

        // BombMakerBehindJump.ElbowRot()
        public static void HallKillPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Step(ThreatKind.BombMaker, ThreatStep.BombMakerHallKill);
        }

        // BombMakerManager.PlayLaugh() / PlayExplosion() / PlayExplosion2(): the game gates these on the hacker being
        // in the main room or floor-8 hallway for its single audio listener. Emit regardless of host location so a
        // guest operator watching floor-8 cameras or a guard on floor 8 still hears the 3D spatial hubs and logs the
        // building event even while the hacker is downstairs.
        public static void LaughPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerLaugh, null);
        }

        // BombMakerManager.PlayExplosion()
        public static void Explosion1Postfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerExplosion, "1");
        }

        // BombMakerManager.PlayExplosion2()
        public static void Explosion2Postfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerExplosion, "2");
        }

        // HitmanBehaviour.GunFlashBombMaker()
        public static void GunshotPostfix()
        {
            if (!OperatorFeed.HostActive()) return;
            OperatorFeed.Add(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerGunshot, null);
        }
    }
}
