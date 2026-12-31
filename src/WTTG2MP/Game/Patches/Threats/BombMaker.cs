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
            public int Stock;
            public bool KeypadLocked;
        }

        // BombMakerManager.triggerSulphurTimesUp()
        public static bool SulphurTimesUpPrefix(object __instance, MethodBase __originalMethod, out SulphurCheckState __state)
        {
            if (GuestSchedulers.Active() && !GuestSchedulers.Lifted(__originalMethod))
            {
                __state = default(SulphurCheckState);
                GuestSchedulers.Count(__originalMethod);
                return false;
            }
            __state = OperatorFeed.HostActive()
                ? new SulphurCheckState
                {
                    Taken = BombMakerAdapter.SulphurTaken(__instance),
                    Stock = BuildingObjects.SulphurCount(),
                    KeypadLocked = BuildingObjects.KeypadLocked(),
                }
                : default(SulphurCheckState);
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
            if (__state.Stock <= 0 && __state.KeypadLocked && !GameCompat.HasEnemy((ENEMY_STATE)EnemySet.BombMaker))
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

        // BombMakerManager.PlayLaugh()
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
