using System;
using System.Collections;
using System.Collections.Generic;
using WTTG2MP.Core.Protocol;
using WTTG2MP.Core.Session;
using WTTG2MP.Core.State;
using WTTG2MP.Game.Mirror;
using WTTG2MP.Game.Patches;

namespace WTTG2MP.Game.Smoke
{
    /// <summary>
    /// Smoke "plus" (plus-plan P0, two instances on WTTG2+, mode E): the host sets every enemy of WTTG2+ active, one by one and two at
    /// once, and the guest must stay connected, hold the same enemies, name them in the banner and start none of its own. Only the
    /// enemy states are set, not the visits: a real one ends the hacker's night. The steps are the mirror smoke's.
    /// </summary>
    internal sealed partial class SmokeRunner
    {
        IEnumerator PlusHostSmoke()
        {
            CommonFacts();
            HookInbox();
            MpSession s = plugin.Session;
            HostWorldSync sync = plugin.HostSync;
            report.Add("runs_on_wttg2plus", GameCompat.Plus, GameCompat.Capabilities().ToString());
            if (!GameCompat.Plus) yield break;
            bool ok = false;
            IEnumerator w = Wait(() => GameBridge.Phase == GamePhase.Title && s.IsHosting, 180f, r => ok = r);
            while (w.MoveNext()) yield return null;
            report.Add("hosting", ok, s.StatusText);
            if (!ok) yield break;
            w = Wait(() => s.PeerConnected && GameBridge.TitleReady, 180f, r => ok = r);
            while (w.MoveNext()) yield return null;
            report.Add("guest_joined", ok, s.PeerName);
            if (!ok) yield break;
            report.Add("host_new_game_started", GameBridge.StartIsolatedNewGame(GameDifficulty.Casual, "smoke plus host"), null);
            w = Wait(() => sync.Sending && sync.Sender.SnapshotsSent >= 1, 360f, r => ok = r);
            while (w.MoveNext()) yield return null;
            report.Add("snapshot_sent_after_guest_ready", ok, null);
            if (!ok) yield break;

            uint all = GameCompat.Capabilities().Enemies & ~EnemySet.Original;
            byte last = 0;
            for (byte e = EnemySet.FirstPlus; e <= WorldState.MaxEnemyState; e++)
            {
                if (!EnemySet.Has(all, e)) continue;
                IEnumerator one = EnemyStep("enemy_" + e, EnemySet.Of(e), 5f);
                while (one.MoveNext()) yield return null;
                if (last != 0)
                {
                    IEnumerator two = EnemyStep("enemies_" + last + "_" + e, EnemySet.Of(last) | EnemySet.Of(e), 1f);
                    while (two.MoveNext()) yield return null;
                }
                last = e;
            }
            IEnumerator none = EnemyStep("no_enemy", 0, 1f);
            while (none.MoveNext()) yield return null;

            // P1 building checks (Casual mode has the interactive elevator; also check keypad, sulphur and strong flashlight)
            if (plugin.BuildingHost != null && plugin.BuildingHost.HasWorld)
            {
                report.Add("elevator_present", plugin.BuildingHost.Current.ElevatorPresent,
                    "floor " + plugin.BuildingHost.Current.ElevatorFloor + ", interactive=" + plugin.BuildingHost.Current.ElevatorInteractive);
                if (plugin.BuildingHost.Current.ElevatorInteractive)
                {
                    Core.Rules.RequestVerdict call = BuildingObjects.HostCallElevator(6);
                    if (!call.Accepted) MpLog.Info("smoke: elevator call to floor 6 refused: " + call.Reason + " " + call.Detail);
                    w = Wait(() => !BuildingObjects.HostIsElevatorMoving() && BuildingObjects.ElevatorFloor() == 6, 30f, r => ok = r);
                    while (w.MoveNext()) yield return null;
                    report.Add("elevator_moved_to_floor_6", ok, "floor " + BuildingObjects.ElevatorFloor());
                    IEnumerator es = Delay(1.5f);
                    while (es.MoveNext()) yield return null;
                    s.SendChat("smoke:building:elev6");
                    w = Wait(() => inbox.Count > 0 || !s.PeerConnected, 30f, r => ok = r);
                    while (w.MoveNext()) yield return null;
                    if (inbox.Count > 0) inbox.Dequeue();
                }
                if (!BuildingObjects.KeypadOwned())
                {
                    var buy = HarmonyLib.AccessTools.Method(GameCompat.TypeOf("KeypadManager"), "BuyKeypad");
                    if (buy != null) buy.Invoke(null, null);
                }
                string lockError = null;
                Core.Rules.RequestVerdict lockVerdict = Core.Rules.RequestVerdict.No(Core.Rules.RequestReason.Failed, "not run");
                try { lockVerdict = BuildingObjects.HostLockKeypad(); }
                catch (Exception e) { lockError = (e.InnerException ?? e).Message; }
                if (lockError == null && !lockVerdict.Accepted) lockError = lockVerdict.Reason + " " + lockVerdict.Detail;
                report.Add("keypad_locked_on_host", lockError == null && BuildingObjects.KeypadOwned() && BuildingObjects.KeypadDoorLocked(),
                    lockError ?? "locked=" + BuildingObjects.KeypadDoorLocked() + " code " + BuildingObjects.KeypadCode());
                IEnumerator ks = Delay(1.5f);
                while (ks.MoveNext()) yield return null;
                s.SendChat("smoke:building:keypad:" + BuildingObjects.KeypadCode());
                w = Wait(() => inbox.Count > 0 || !s.PeerConnected, 30f, r => ok = r);
                while (w.MoveNext()) yield return null;
                if (inbox.Count > 0) inbox.Dequeue();
            }

            IEnumerator d = Delay(60f);
            while (d.MoveNext()) yield return null;
            report.Add("guest_stayed_connected", s.PeerConnected && s.Host.GuestReady, s.StatusText);
            report.Add("host_kill_switch_inert", GuestSchedulers.TotalBlocked == 0, GuestSchedulers.TotalBlocked + " calls skipped on the host (must be 0)");
            report.Fact("exceptions_in_host", Dev.LogWatch.Exceptions);
            s.SendChat("smoke:done");
            w = Wait(() => s.Host == null || s.Host.State == HostState.Listening, 60f, r => ok = r);
            while (w.MoveNext()) yield return null;
        }

        IEnumerator EnemyStep(string name, uint set, float settle)
        {
            return Step(name, () => GameCompat.SetEnemies(ENEMY_STATE.IDLE, set), () => plugin.HostSync.Current.AllEnemies == set, settle);
        }

        IEnumerator PlusGuestSmoke()
        {
            CommonFacts();
            HookInbox();
            MpSession s = plugin.Session;
            GuestMirror gm = plugin.GuestMirror;
            bool ok = false;
            IEnumerator w = Wait(() => s.PeerConnected, 240f, r => ok = r);
            while (w.MoveNext()) yield return null;
            report.Add("joined", ok, s.StatusText);
            if (!ok) yield break;
            GameCapabilities caps = s.Guest.Welcome.Game;
            report.Add("host_capabilities_received", caps != null && caps.Plus, caps != null ? caps.ToString() : "none");
            w = Wait(() => GameBridge.Phase == GamePhase.Live && gm.Mirror.HasSnapshot, 420f, r => ok = r);
            while (w.MoveNext()) yield return null;
            report.Add("guest_live_with_snapshot", ok, null);
            if (!ok) yield break;
            report.Add("same_difficulty", s.Guest.HostDifficulty == GameDifficulty.Casual && GameCompat.Difficulty == GameDifficulty.Casual,
                "host " + s.Guest.HostDifficulty + ", guest " + GameCompat.Difficulty);
            report.Add("same_date_events", s.Guest.HostEvents == GameCompat.Events, "host " + s.Guest.HostEvents + ", guest " + GameCompat.Events);
            bool exeActorsOk = plugin.ActorsGuest != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.ExecutionerAdapter.ActorWalkId) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.ExecutionerAdapter.ActorKillId) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.ExecutionerAdapter.ActorSoundId) != null;
            report.Add("executioner_mirror_actors_registered", exeActorsOk, null);
            bool kidActorsOk = plugin.ActorsGuest != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.KidnapperAdapter.ActorFigureId) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.KidnapperAdapter.ActorSoundId) != null;
            report.Add("kidnapper_mirror_actors_registered", kidActorsOk, null);
            bool tannerActorsOk = plugin.ActorsGuest != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.TannerAdapter.ActorFigureId) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.TannerAdapter.ActorSyringeId) != null;
            report.Add("tanner_mirror_actors_registered", tannerActorsOk, null);
            bool bmActorsOk = plugin.ActorsGuest != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.BombMakerAdapter.ActorPresenceId) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.BombMakerAdapter.ActorPcKillId) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.BombMakerAdapter.ActorAptKillId) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.BombMakerAdapter.ActorHallKillId) != null;
            report.Add("bomb_maker_mirror_actors_registered", bmActorsOk, null);
            bool noirActorsOk = plugin.ActorsGuest != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.NewNoirAdapter.ActorFemaleId) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.NewNoirAdapter.ActorMaleId) != null;
            report.Add("new_noir_mirror_actors_registered", noirActorsOk, null);
            bool delfActorsOk = plugin.ActorsGuest != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.DelfalcoAdapter.ActorFigureId) != null;
            report.Add("delfalco_mirror_actor_registered", delfActorsOk, null);
            bool phoneLaserActorsOk = plugin.ActorsGuest != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.PhoneLaserMirror.ActorPhoneId) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.PhoneLaserMirror.ActorNightNightId) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.PhoneLaserMirror.ActorFloor8Id) != null
                && plugin.ActorsGuest.Registry.Get(Mirror.Threats.PhoneLaserMirror.ActorLaserId) != null;
            report.Add("phone_laser_mirror_actors_registered", phoneLaserActorsOk, null);
            bool enemyStatesOk = false;
            IEnumerator esw = Wait(() => plugin.EnemyStatesGuest != null && plugin.EnemyStatesGuest.Target != null, 15f, r => enemyStatesOk = r);
            while (esw.MoveNext()) yield return null;
            report.Add("enemy_states_received", enemyStatesOk, plugin.EnemyStatesGuest != null && plugin.EnemyStatesGuest.Target != null ? plugin.EnemyStatesGuest.Target.Summary() : "none");

            bool done = false;
            w = Wait(() => inbox.Count > 0 || !s.IsGuestActive, 180f, r => ok = r);
            while (!done)
            {
                if (w.MoveNext())
                {
                    yield return null;
                    continue;
                }
                if (inbox.Count == 0) break; // the host is gone
                string line = inbox.Dequeue();
                if (line.StartsWith("smoke:step:", StringComparison.Ordinal))
                {
                    string name = line.Split(':')[2];
                    IEnumerator c = CompareStep(line);
                    while (c.MoveNext()) yield return null;
                    string wanted = EnemySet.PlusBanner(gm.Mirror.Target.AllEnemies), banner = plugin.OperatorGuest.Banner;
                    report.Add("banner_" + name, wanted == null || (banner != null && banner.Contains(wanted)), banner ?? "no banner");
                }
                else if (line == "smoke:building:elev6")
                {
                    bool elevOk = false;
                    IEnumerator ew = Wait(() => BuildingObjects.ElevatorFloor() == 6 && plugin.BuildingGuest != null && plugin.BuildingGuest.Target != null && plugin.BuildingGuest.Target.ElevatorFloor == 6, 15f, r => elevOk = r);
                    while (ew.MoveNext()) yield return null;
                    report.Add("guest_elevator_floor_6", elevOk, "floor " + BuildingObjects.ElevatorFloor());
                    s.SendChat("smoke:building:ack");
                }
                else if (line.StartsWith("smoke:building:keypad:", System.StringComparison.Ordinal))
                {
                    int expectedCode;
                    int.TryParse(line.Substring("smoke:building:keypad:".Length), out expectedCode);
                    bool expectBlank = s.Mode != ModeId.Guard;
                    bool kpOk = false;
                    IEnumerator kw = Wait(() => BuildingObjects.KeypadOwned() && BuildingObjects.KeypadDoorLocked()
                        && (expectBlank ? plugin.BuildingGuest != null && plugin.BuildingGuest.Target != null && plugin.BuildingGuest.Target.KeypadCode == -1 : BuildingObjects.KeypadCode() == expectedCode), 15f, r => kpOk = r);
                    while (kw.MoveNext()) yield return null;
                    report.Add("guest_keypad_synced", kpOk, "owned=" + BuildingObjects.KeypadOwned() + " locked=" + BuildingObjects.KeypadDoorLocked()
                        + " targetCode=" + (plugin.BuildingGuest != null && plugin.BuildingGuest.Target != null ? plugin.BuildingGuest.Target.KeypadCode : -2));
                    s.SendChat("smoke:building:ack");
                }
                else if (line == "smoke:done") done = true;
                w = Wait(() => inbox.Count > 0 || !s.IsGuestActive, 180f, r => ok = r);
            }
            report.Add("connected_to_the_end", done && s.PeerConnected, s.StatusText);
            report.Add("enemies_never_changed_locally", gm.EnemyCorrections == 0, gm.EnemyCorrections + " corrections");
            foreach (string id in new[] { "BombMakerManager.Update", "KidnapperManager.Update", "EXEManager.Update", "TannerManager.Update", "DelfalcoBehaviour.Update" })
                report.Fact("held_back." + id, GuestSchedulers.BlockedCount(id));
            report.Add("own_killers_held_back", GuestSchedulers.BlockedCount("KidnapperManager.Update") > 0, null);
            report.Add("mirror_actions_without_errors", gm.ActionErrors == 0, gm.ActionsDone + " actions, " + gm.ActionErrors + " errors");
            report.Add("no_exceptions_in_guest", Dev.LogWatch.Exceptions == 0, Dev.LogWatch.Exceptions + " exceptions logged");
            for (int i = 0; i < Dev.LogWatch.First.Count; i++) report.Fact("guest_exception_" + i, Dev.LogWatch.First[i]);
            foreach (KeyValuePair<string, int> kv in GuestSchedulers.Blocked) report.Fact("skipped." + kv.Key, kv.Value);
            if (s.Active) s.Stop("smoke done");
        }
    }
}
