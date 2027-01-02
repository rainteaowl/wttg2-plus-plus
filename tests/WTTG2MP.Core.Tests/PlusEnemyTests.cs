using System;
using System.Collections.Generic;
using System.IO;
using WTTG2MP.Core.Protocol;
using WTTG2MP.Core.State;
using WTTG2MP.Core.Ui;
using Xunit;

namespace WTTG2MP.Core.Tests
{
    /// <summary>WTTG2+ P2 enemy sync: foundation, all P2 enemies, phone/laser and watchdog helpers (protocol 1.18, R165-R176).</summary>
    public class PlusEnemyTests
    {
        static T RoundTrip<T>(T m) where T : IMessage
        {
            MsgType t;
            IMessage back = Codec.Decode(Codec.Encode(m), out t);
            Assert.Equal(m.Type, t);
            return Assert.IsType<T>(back);
        }

        [Fact]
        public void Enemy_states_message_round_trips_every_phase()
        {
            var msg = new EnemyStatesMsg { Full = true };
            msg.State.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Executioner, Phase = EnemyPhase.Visiting, Step = ThreatStep.ExecutionerWhistle, TimerSeconds = -1f });
            msg.State.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Kidnapper, Phase = EnemyPhase.Released, Step = ThreatStep.None, TimerSeconds = 42.5f });
            msg.State.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Tanner, Phase = EnemyPhase.Waiting, Step = ThreatStep.None, TimerSeconds = -1f });
            msg.State.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.BombMaker, Phase = EnemyPhase.Removed, Step = ThreatStep.None, TimerSeconds = -1f });
            msg.State.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Delfalco, Phase = EnemyPhase.Absent, Step = ThreatStep.None, TimerSeconds = -1f });

            EnemyStatesMsg back = RoundTrip(msg);
            Assert.True(back.Full);
            Assert.Equal(5, back.State.Entries.Count);

            EnemyLifecycleEntry exe;
            Assert.True(back.State.TryGet(EnemySet.Executioner, out exe));
            Assert.Equal(EnemyPhase.Visiting, exe.Phase);
            Assert.Equal(ThreatStep.ExecutionerWhistle, exe.Step);
            Assert.Equal(-1, exe.TimerBucket);

            EnemyLifecycleEntry kid;
            Assert.True(back.State.TryGet(EnemySet.Kidnapper, out kid));
            Assert.Equal(EnemyPhase.Released, kid.Phase);
            Assert.Equal(43, kid.TimerBucket);
            Assert.True(msg.State.SameAs(back.State));
            Assert.Contains("The Executioner: Visiting (ExecutionerWhistle)", back.State.Summary());
        }

        [Fact]
        public void Enemy_states_accepts_a_newer_format_that_keeps_the_v1_layout()
        {
            var msg = new EnemyStatesMsg { Full = true };
            msg.State.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Kidnapper, Phase = EnemyPhase.Released, Step = ThreatStep.None, TimerSeconds = 12f });
            byte[] encoded = Codec.Encode(msg);
            byte[] newer = new byte[encoded.Length + 3];
            Array.Copy(encoded, newer, encoded.Length);
            newer[2] = (byte)(EnemyStates.FormatVersion + 1); // byte 0 = MsgType, byte 1 = Full, byte 2 = FormatVersion
            newer[encoded.Length] = 0x11;
            newer[encoded.Length + 1] = 0x22;
            newer[encoded.Length + 2] = 0x33;

            MsgType t;
            var back = (EnemyStatesMsg)Codec.Decode(newer, out t);
            Assert.Equal(MsgType.EnemyStates, t);
            Assert.True(back.Full);
            Assert.True(msg.State.SameAs(back.State));
        }

        [Fact]
        public void Timer_bucket_clamps_huge_timers_instead_of_overflowing()
        {
            var e = new EnemyLifecycleEntry { EnemyState = EnemySet.Kidnapper, Phase = EnemyPhase.Released, TimerSeconds = float.MaxValue };
            Assert.Equal(int.MaxValue, e.TimerBucket);
            e.TimerSeconds = 3e9f;
            Assert.Equal(int.MaxValue, e.TimerBucket);
            e.TimerSeconds = 2.1f;
            Assert.Equal(3, e.TimerBucket);
            e.TimerSeconds = 0f;
            Assert.Equal(0, e.TimerBucket);
            e.TimerSeconds = float.NaN;
            Assert.Equal(-1, e.TimerBucket);
        }

        [Fact]
        public void Enemy_states_rejects_malformed_wire_values()
        {
            MsgType t;
            // bad format version 0
            Assert.Throws<ProtocolException>(() => Codec.Decode(new byte[] { (byte)MsgType.EnemyStates, 1, 0, 0 }, out t));
            // too many entries
            Assert.Throws<ProtocolException>(() => Codec.Decode(new byte[] { (byte)MsgType.EnemyStates, 1, 1, EnemyStates.MaxEntries + 1 }, out t));

            // invalid enemy state (IDLE = 0, LOCKED = 6, out-of-range = 32)
            foreach (byte badState in new byte[] { ThreatBoard.EnemyIdle, ThreatBoard.EnemyLocked, 32 })
            {
                var ms = new MemoryStream();
                using (var w = new BinaryWriter(ms))
                {
                    w.Write((byte)MsgType.EnemyStates);
                    w.Write(true);
                    w.Write((byte)1);
                    w.Write((byte)1);
                    w.Write(badState);
                    w.Write((byte)EnemyPhase.Waiting);
                    w.Write((byte)ThreatStep.None);
                    w.Write(-1f);
                }
                Assert.Throws<ProtocolException>(() => Codec.Decode(ms.ToArray(), out t));
            }

            // unknown phase
            {
                var ms = new MemoryStream();
                using (var w = new BinaryWriter(ms))
                {
                    w.Write((byte)MsgType.EnemyStates);
                    w.Write(true);
                    w.Write((byte)1);
                    w.Write((byte)1);
                    w.Write(EnemySet.Executioner);
                    w.Write((byte)99);
                    w.Write((byte)ThreatStep.None);
                    w.Write(-1f);
                }
                Assert.Throws<ProtocolException>(() => Codec.Decode(ms.ToArray(), out t));
            }

            // non-finite timer on wire
            foreach (float badTimer in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                var ms = new MemoryStream();
                using (var w = new BinaryWriter(ms))
                {
                    w.Write((byte)MsgType.EnemyStates);
                    w.Write(true);
                    w.Write((byte)1);
                    w.Write((byte)1);
                    w.Write(EnemySet.Executioner);
                    w.Write((byte)EnemyPhase.Released);
                    w.Write((byte)ThreatStep.None);
                    w.Write(badTimer);
                }
                Assert.Throws<ProtocolException>(() => Codec.Decode(ms.ToArray(), out t));
            }

            // non-finite timer on Write is sanitized to -1f
            var clean = new EnemyStatesMsg();
            clean.State.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Executioner, Phase = EnemyPhase.Released, TimerSeconds = float.NaN });
            EnemyStatesMsg back = RoundTrip(clean);
            Assert.Equal(-1f, back.State.Entries[0].TimerSeconds);

            // duplicate enemy state entries on wire are rejected
            {
                var ms = new MemoryStream();
                using (var w = new BinaryWriter(ms))
                {
                    w.Write((byte)MsgType.EnemyStates);
                    w.Write(true);
                    w.Write((byte)1);
                    w.Write((byte)2);
                    w.Write(EnemySet.Executioner);
                    w.Write((byte)EnemyPhase.Waiting);
                    w.Write((byte)ThreatStep.None);
                    w.Write(-1f);
                    w.Write(EnemySet.Executioner);
                    w.Write((byte)EnemyPhase.Visiting);
                    w.Write((byte)ThreatStep.ExecutionerHallWalk);
                    w.Write(-1f);
                }
                Assert.Throws<ProtocolException>(() => Codec.Decode(ms.ToArray(), out t));
            }
        }

        [Fact]
        public void Enemy_states_sender_sends_phases_at_once_and_throttles_timers()
        {
            var sender = new EnemyStatesSender { TimerInterval = 1.0 };
            var sent = new List<EnemyStatesMsg>();
            bool canSend = true;
            Func<IMessage, bool> send = m =>
            {
                if (!canSend) return false;
                sent.Add((EnemyStatesMsg)m);
                return true;
            };

            var st = new EnemyStates();
            st.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Executioner, Phase = EnemyPhase.Released, TimerSeconds = 60.0f });

            // first send is full
            Assert.True(sender.Update(st, 10.0, send));
            Assert.Single(sent);
            Assert.True(sent[0].Full);

            // same second bucket -> nothing
            st.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Executioner, Phase = EnemyPhase.Released, TimerSeconds = 59.4f });
            Assert.False(sender.Update(st, 10.2, send));

            // bucket drops to 59 but still inside TimerInterval -> held back
            st.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Executioner, Phase = EnemyPhase.Released, TimerSeconds = 58.9f });
            Assert.False(sender.Update(st, 10.5, send));

            // TimerInterval elapsed -> timer update sent (not full)
            Assert.True(sender.Update(st, 11.0, send));
            Assert.Equal(2, sent.Count);
            Assert.False(sent[1].Full);

            // discrete phase change goes out immediately even 0.05 s later
            st.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Executioner, Phase = EnemyPhase.Visiting, Step = ThreatStep.ExecutionerHallEnter, TimerSeconds = -1f });
            Assert.True(sender.Update(st, 11.05, send));
            Assert.Equal(3, sent.Count);
            Assert.False(sent[2].Full);

            // failed send falls back to Full on next retry
            canSend = false;
            st.Set(new EnemyLifecycleEntry { EnemyState = EnemySet.Executioner, Phase = EnemyPhase.Visiting, Step = ThreatStep.ExecutionerWhistle, TimerSeconds = -1f });
            Assert.False(sender.Update(st, 11.1, send));
            Assert.True(sender.NeedsFull);

            canSend = true;
            Assert.True(sender.Update(st, 11.2, send));
            Assert.Equal(4, sent.Count);
            Assert.True(sent[3].Full);
        }

        [Fact]
        public void Threat_tracker_and_snapshot_track_executioner_steps_and_reconcile()
        {
            Assert.False(ThreatTracker.IsPlus(ThreatKind.None));
            Assert.False(ThreatTracker.IsPlus(ThreatKind.Breather));
            Assert.True(ThreatTracker.IsPlus(ThreatKind.BombMaker));
            Assert.True(ThreatTracker.IsPlus(ThreatKind.Executioner));
            Assert.True(ThreatTracker.IsPlus(ThreatKind.NewNoir));

            var host = new ThreatTracker { ReconcileAfter = 2.0 };
            Assert.True(host.Apply(ThreatKind.Executioner, ThreatPhase.Start, ThreatStep.None, null));
            Assert.True(host.Apply(ThreatKind.Executioner, ThreatPhase.Step, ThreatStep.ExecutionerHallEnter, null));
            Assert.True(host.Apply(ThreatKind.Executioner, ThreatPhase.Step, ThreatStep.ExecutionerWhistle, null));
            Assert.Equal(ThreatStep.ExecutionerWhistle, host.StepOf(ThreatKind.Executioner));

            var snap = new ThreatSnapshotMsg { HostDied = false, Killer = ThreatKind.None, Reason = "" };
            snap.Running.AddRange(host.Snapshot());
            ThreatSnapshotMsg back = RoundTrip(snap);

            var guest = new ThreatTracker();
            Assert.True(guest.ApplySnapshot(back.Running, back.HostDied, back.Killer, back.Reason));
            Assert.True(guest.IsActive(ThreatKind.Executioner));
            Assert.Equal(ThreatStep.ExecutionerWhistle, guest.StepOf(ThreatKind.Executioner));

            // Reconcile follows Executioner and Delfalco even behind another enemy
            var rec = new ThreatTracker { ReconcileAfter = 2.0 };
            var events = new List<ThreatEvent>();
            uint more = EnemySet.Of(EnemySet.Executioner) | EnemySet.Of(EnemySet.Delfalco);
            rec.Reconcile(ThreatBoard.EnemyCult, more, 10.0, events);
            rec.Reconcile(ThreatBoard.EnemyCult, more, 12.1, events);
            Assert.Contains(events, e => e.Kind == ThreatKind.Cult && e.Phase == ThreatPhase.Start);
            Assert.Contains(events, e => e.Kind == ThreatKind.Executioner && e.Phase == ThreatPhase.Start);
            Assert.Contains(events, e => e.Kind == ThreatKind.Delfalco && e.Phase == ThreatPhase.Start);

            events.Clear();
            rec.Reconcile(ThreatBoard.EnemyIdle, 0u, 20.0, events);
            rec.Reconcile(ThreatBoard.EnemyIdle, 0u, 22.1, events);
            Assert.Contains(events, e => e.Kind == ThreatKind.Executioner && e.Phase == ThreatPhase.End);
            Assert.False(rec.IsActive(ThreatKind.Executioner));
        }

        [Fact]
        public void Executioner_banner_log_lines_and_kill_text()
        {
            Assert.Equal(ThreatKind.Executioner, ThreatText.KillerOf("YOU'VE BEEN SENT TO THE WAITING ROOM"));
            Assert.Equal(ThreatKind.Executioner, ThreatText.KillerOf("you've been sent to the waiting room"));
            Assert.Equal("THE HACKER IS DEAD (YOU'VE BEEN SENT TO THE WAITING ROOM)", ThreatText.KillBanner("YOU'VE BEEN SENT TO THE WAITING ROOM"));

            // Step-specific banners
            uint exeOnly = EnemySet.Of(EnemySet.Executioner);
            Assert.Equal("The Executioner is here", ThreatBoard.PlusBanner(null, EnemySet.Executioner, exeOnly, false, ThreatStep.None));
            Assert.Equal("The Executioner is patrolling the hallway", ThreatBoard.PlusBanner(null, EnemySet.Executioner, exeOnly, false, ThreatStep.ExecutionerHallEnter));
            Assert.Equal("The Executioner is patrolling the hallway", ThreatBoard.PlusBanner(null, EnemySet.Executioner, exeOnly, false, ThreatStep.ExecutionerWhistle));
            Assert.Equal("The Executioner is outside the apartment", ThreatBoard.PlusBanner(null, EnemySet.Executioner, exeOnly, false, ThreatStep.ExecutionerHallWalk));
            Assert.Equal("The Executioner is leaving the hallway", ThreatBoard.PlusBanner(null, EnemySet.Executioner, exeOnly, false, ThreatStep.ExecutionerHallLeave));
            Assert.Equal("The Executioner heard the hacker", ThreatBoard.PlusBanner(null, EnemySet.Executioner, exeOnly, false, ThreatStep.ExecutionerAlerted));
            Assert.Equal("The Executioner kicked the main door in", ThreatBoard.PlusBanner(null, EnemySet.Executioner, exeOnly, false, ThreatStep.ExecutionerDoorKick));
            Assert.Equal("The Executioner is in the apartment", ThreatBoard.PlusBanner(null, EnemySet.Executioner, exeOnly, false, ThreatStep.ExecutionerDeskJump));

            // Multi-enemy combo: vanilla Cult + Executioner with step + Tanner (P0 fallback)
            uint combo = EnemySet.Of(ThreatBoard.EnemyCult) | exeOnly | EnemySet.Of(EnemySet.Tanner);
            Assert.Equal("Someone is in the apartment - The Executioner is outside the apartment - Tanner is here",
                ThreatBoard.PlusBanner("Someone is in the apartment", ThreatBoard.EnemyCult, combo, false, ThreatStep.ExecutionerHallWalk));

            // Operator log descriptions
            Assert.NotNull(ThreatBoard.Describe(ThreatKind.Executioner, ThreatPhase.Start, false));
            Assert.NotNull(ThreatBoard.Describe(ThreatKind.Executioner, ThreatPhase.End, false));
            foreach (ThreatStep step in new[]
            {
                ThreatStep.ExecutionerHallEnter, ThreatStep.ExecutionerWhistle, ThreatStep.ExecutionerHallWalk,
                ThreatStep.ExecutionerHallLeave, ThreatStep.ExecutionerDoorKick, ThreatStep.ExecutionerAlerted,
                ThreatStep.ExecutionerDeskJump, ThreatStep.ExecutionerPunch
            })
            {
                Assert.NotNull(ThreatBoard.Describe(ThreatKind.Executioner, ThreatPhase.Step, step, null, false));
            }
        }

        [Fact]
        public void Map_markers_and_palette_support_executioner()
        {
            MarkerKind k;
            Assert.True(MapMarkers.KindOfActor("PlusExeWalk", out k));
            Assert.Equal(MarkerKind.Executioner, k);
            Assert.True(MapMarkers.KindOfActor("PlusExeKill", out k));
            Assert.Equal(MarkerKind.Executioner, k);
            Assert.False(MapMarkers.KindOfActor("PlusExeSound", out k)); // sound hub is audio-only, no map marker

            Assert.Equal(ThreatKind.Executioner, MapMarkers.ThreatOf(MarkerKind.Executioner));
            Assert.Equal("Executioner", MapMarkers.KindName(MarkerKind.Executioner));
            Assert.False(MapMarkers.ThreatLive(MarkerKind.Executioner, ThreatBoard.EnemyCult, EnemySet.Of(ThreatBoard.EnemyCult), false));
            Assert.True(MapMarkers.ThreatLive(MarkerKind.Executioner, ThreatBoard.EnemyCult, EnemySet.Of(ThreatBoard.EnemyCult) | EnemySet.Of(EnemySet.Executioner), false));
            Assert.True(MapMarkers.ThreatLive(MarkerKind.Executioner, ThreatBoard.EnemyIdle, 0u, true));

            Assert.Equal("X", Palette.MarkerLetter(MarkerKind.Executioner));
            Assert.Equal(Palette.MarkerSlot(MarkerKind.Executioner).Value.RgbaHex(), Palette.Marker(MarkerKind.Executioner).RgbaHex());
        }

        [Fact]
        public void Kidnapper_tracker_banners_logs_kill_text_and_map_marker()
        {
            Assert.Equal(ThreatKind.Kidnapper, ThreatText.KillerOf("YOU HAVE BEEN KIDNAPPED"));
            Assert.Equal(ThreatKind.Kidnapper, ThreatText.KillerOf("you have been kidnapped"));
            Assert.Equal("THE HACKER IS DEAD (YOU HAVE BEEN KIDNAPPED)", ThreatText.KillBanner("YOU HAVE BEEN KIDNAPPED"));

            // Reconcile tracks Kidnapper and Delfalco alongside Executioner
            var rec = new ThreatTracker { ReconcileAfter = 2.0 };
            var events = new List<ThreatEvent>();
            uint more = EnemySet.Of(EnemySet.Kidnapper) | EnemySet.Of(EnemySet.Delfalco);
            rec.Reconcile(EnemySet.Executioner, more, 10.0, events);
            rec.Reconcile(EnemySet.Executioner, more, 12.1, events);
            Assert.Contains(events, e => e.Kind == ThreatKind.Executioner && e.Phase == ThreatPhase.Start);
            Assert.Contains(events, e => e.Kind == ThreatKind.Kidnapper && e.Phase == ThreatPhase.Start);
            Assert.Contains(events, e => e.Kind == ThreatKind.Delfalco && e.Phase == ThreatPhase.Start);

            // Step-specific banners
            uint kidOnly = EnemySet.Of(EnemySet.Kidnapper);
            Assert.Equal("The Kidnapper is here", ThreatBoard.PlusBanner(null, EnemySet.Kidnapper, kidOnly, false, ThreatStep.None, ThreatStep.None));
            Assert.Equal("The Kidnapper cut the power", ThreatBoard.PlusBanner(null, EnemySet.Kidnapper, kidOnly, false, ThreatStep.None, ThreatStep.KidnapperBlackout));
            Assert.Equal("The Kidnapper is walking the hallway", ThreatBoard.PlusBanner(null, EnemySet.Kidnapper, kidOnly, false, ThreatStep.None, ThreatStep.KidnapperBlackoutWalk));
            Assert.Equal("The Kidnapper is leaving the hallway", ThreatBoard.PlusBanner(null, EnemySet.Kidnapper, kidOnly, false, ThreatStep.None, ThreatStep.KidnapperBlackoutLeave));
            Assert.Equal("The Kidnapper is waiting at the door", ThreatBoard.PlusBanner(null, EnemySet.Kidnapper, kidOnly, false, ThreatStep.None, ThreatStep.KidnapperSpotted));
            Assert.Equal("The Kidnapper is behind the hacker", ThreatBoard.PlusBanner(null, EnemySet.Kidnapper, kidOnly, false, ThreatStep.None, ThreatStep.KidnapperPcStalk));
            Assert.Equal("The Kidnapper is at the main door", ThreatBoard.PlusBanner(null, EnemySet.Kidnapper, kidOnly, false, ThreatStep.None, ThreatStep.KidnapperDoorAmbush));

            // Multi-enemy combo: Kidnapper + Executioner + Tanner
            uint combo = kidOnly | EnemySet.Of(EnemySet.Executioner) | EnemySet.Of(EnemySet.Tanner);
            Assert.Equal("The Kidnapper is walking the hallway - The Executioner is outside the apartment - Tanner is here",
                ThreatBoard.PlusBanner(null, EnemySet.Kidnapper, combo, false, ThreatStep.ExecutionerHallWalk, ThreatStep.KidnapperBlackoutWalk));

            // Operator log descriptions
            Assert.NotNull(ThreatBoard.Describe(ThreatKind.Kidnapper, ThreatPhase.Start, false));
            Assert.NotNull(ThreatBoard.Describe(ThreatKind.Kidnapper, ThreatPhase.End, false));
            foreach (ThreatStep step in new[]
            {
                ThreatStep.KidnapperBlackout, ThreatStep.KidnapperBlackoutWalk, ThreatStep.KidnapperBlackoutLeave,
                ThreatStep.KidnapperSpotted, ThreatStep.KidnapperPcStalk, ThreatStep.KidnapperDoorAmbush,
                ThreatStep.KidnapperPcJump, ThreatStep.KidnapperDoorJump
            })
            {
                Assert.NotNull(ThreatBoard.Describe(ThreatKind.Kidnapper, ThreatPhase.Step, step, null, false));
            }

            // Map marker and palette
            MarkerKind k;
            Assert.True(MapMarkers.KindOfActor("PlusKidnapper", out k));
            Assert.Equal(MarkerKind.Kidnapper, k);
            Assert.False(MapMarkers.KindOfActor("PlusKidnapperSound", out k));
            Assert.Equal(ThreatKind.Kidnapper, MapMarkers.ThreatOf(MarkerKind.Kidnapper));
            Assert.Equal("Kidnapper", MapMarkers.KindName(MarkerKind.Kidnapper));
            Assert.True(MapMarkers.ThreatLive(MarkerKind.Kidnapper, EnemySet.Executioner, EnemySet.Of(EnemySet.Executioner) | kidOnly, false));
            Assert.Equal("K", Palette.MarkerLetter(MarkerKind.Kidnapper));
            Assert.Equal(Palette.MarkerSlot(MarkerKind.Kidnapper).Value.RgbaHex(), Palette.Marker(MarkerKind.Kidnapper).RgbaHex());
        }

        [Fact]
        public void Tanner_tracker_banners_logs_kill_text_and_map_marker()
        {
            Assert.Equal(ThreatKind.Tanner, ThreatText.KillerOf("YOU BECAME A STATISTIC"));
            Assert.Equal(ThreatKind.Tanner, ThreatText.KillerOf("you became a statistic"));
            Assert.Equal("THE HACKER IS DEAD (YOU BECAME A STATISTIC)", ThreatText.KillBanner("YOU BECAME A STATISTIC"));

            // Reconcile tracks Tanner
            var rec = new ThreatTracker { ReconcileAfter = 2.0 };
            var events = new List<ThreatEvent>();
            rec.Reconcile(EnemySet.Tanner, 0u, 10.0, events);
            rec.Reconcile(EnemySet.Tanner, 0u, 12.1, events);
            Assert.Contains(events, e => e.Kind == ThreatKind.Tanner && e.Phase == ThreatPhase.Start);

            // Step-specific banners (including ThreatTracker overload)
            uint tannerOnly = EnemySet.Of(EnemySet.Tanner);
            Assert.Equal("Tanner is here", ThreatBoard.PlusBanner(null, EnemySet.Tanner, tannerOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.None));
            Assert.Equal("Tanner is at the window", ThreatBoard.PlusBanner(null, EnemySet.Tanner, tannerOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.TannerWindowKnock));
            Assert.Equal("Tanner is leaving the window", ThreatBoard.PlusBanner(null, EnemySet.Tanner, tannerOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.TannerWindowLeave));
            Assert.Equal("Tanner is in the 8th floor hallway", ThreatBoard.PlusBanner(null, EnemySet.Tanner, tannerOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.TannerHallApproach));
            Assert.Equal("Tanner is leaving the hallway", ThreatBoard.PlusBanner(null, EnemySet.Tanner, tannerOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.TannerPeepholeScare));
            Assert.Equal("Tanner is leaving the hallway", ThreatBoard.PlusBanner(null, EnemySet.Tanner, tannerOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.TannerKeypadBlocked));
            Assert.Equal("Tanner is behind the hacker", ThreatBoard.PlusBanner(null, EnemySet.Tanner, tannerOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.TannerDeskStalk));
            Assert.Equal("Tanner is at the main door", ThreatBoard.PlusBanner(null, EnemySet.Tanner, tannerOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.TannerDoorStalk));

            var tracker = new ThreatTracker();
            tracker.Apply(ThreatKind.Tanner, ThreatPhase.Step, ThreatStep.TannerHallApproach, null);
            tracker.Apply(ThreatKind.Executioner, ThreatPhase.Step, ThreatStep.ExecutionerWhistle, null);
            uint combo = tannerOnly | EnemySet.Of(EnemySet.Executioner) | EnemySet.Of(EnemySet.Delfalco);
            Assert.Equal("Tanner is in the 8th floor hallway - The Executioner is patrolling the hallway - Delfalco is here",
                ThreatBoard.PlusBanner(null, EnemySet.Tanner, combo, false, tracker));

            // Operator log descriptions
            Assert.NotNull(ThreatBoard.Describe(ThreatKind.Tanner, ThreatPhase.Start, false));
            Assert.NotNull(ThreatBoard.Describe(ThreatKind.Tanner, ThreatPhase.End, false));
            foreach (ThreatStep step in new[]
            {
                ThreatStep.TannerWindowKnock, ThreatStep.TannerWindowPeek, ThreatStep.TannerWindowLeave,
                ThreatStep.TannerHallApproach, ThreatStep.TannerPeepholeScare, ThreatStep.TannerKeypadBlocked,
                ThreatStep.TannerDeskStalk, ThreatStep.TannerDoorStalk, ThreatStep.TannerDeskJump, ThreatStep.TannerDoorJump
            })
            {
                Assert.NotNull(ThreatBoard.Describe(ThreatKind.Tanner, ThreatPhase.Step, step, null, false));
            }

            // Map marker and palette
            MarkerKind k;
            Assert.True(MapMarkers.KindOfActor("PlusTanner", out k));
            Assert.Equal(MarkerKind.Tanner, k);
            Assert.False(MapMarkers.KindOfActor("PlusTannerSyringe", out k));
            Assert.Equal(ThreatKind.Tanner, MapMarkers.ThreatOf(MarkerKind.Tanner));
            Assert.Equal("Tanner", MapMarkers.KindName(MarkerKind.Tanner));
            Assert.True(MapMarkers.ThreatLive(MarkerKind.Tanner, ThreatBoard.EnemyCult, EnemySet.Of(ThreatBoard.EnemyCult) | tannerOnly, false));
            Assert.Equal("T", Palette.MarkerLetter(MarkerKind.Tanner));
            Assert.Equal(Palette.MarkerSlot(MarkerKind.Tanner).Value.RgbaHex(), Palette.Marker(MarkerKind.Tanner).RgbaHex());
        }

        [Fact]
        public void Bomb_maker_tracker_warnings_banners_logs_kill_text_and_map_marker()
        {
            Assert.Equal(ThreatKind.BombMaker, ThreatText.KillerOf("YOU WERE USELESS TO THE BOMB MAKER"));
            Assert.Equal("THE HACKER IS DEAD (YOU WERE USELESS TO THE BOMB MAKER)", ThreatText.KillBanner("YOU WERE USELESS TO THE BOMB MAKER"));

            // Warnings (ambient laugh/explosion, sulphur taken, keypad delay) pass through every time without marking Bomb Maker active
            var tracker = new ThreatTracker();
            Assert.True(tracker.Apply(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerSulphurTaken, null));
            Assert.True(tracker.Apply(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerExplosion, "1"));
            Assert.True(tracker.Apply(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerExplosion, "2"));
            Assert.False(tracker.IsActive(ThreatKind.BombMaker));
            Assert.Equal("A distant explosion shook the building",
                ThreatBoard.Describe(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerExplosion, "1", false));
            Assert.Equal("The Bomb Maker took a sulphur box",
                ThreatBoard.Describe(ThreatKind.BombMaker, ThreatPhase.Warning, ThreatStep.BombMakerSulphurTaken, null, false));

            // Reconcile tracks Bomb Maker
            var rec = new ThreatTracker { ReconcileAfter = 2.0 };
            var events = new List<ThreatEvent>();
            rec.Reconcile(EnemySet.BombMaker, 0u, 10.0, events);
            rec.Reconcile(EnemySet.BombMaker, 0u, 12.1, events);
            Assert.Contains(events, e => e.Kind == ThreatKind.BombMaker && e.Phase == ThreatPhase.Start);

            // Step-specific banners
            uint bmOnly = EnemySet.Of(EnemySet.BombMaker);
            Assert.Equal("The Bomb Maker is here", ThreatBoard.PlusBanner(null, EnemySet.BombMaker, bmOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.None, ThreatStep.None));
            Assert.Equal("The Bomb Maker is at the desk", ThreatBoard.PlusBanner(null, EnemySet.BombMaker, bmOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.None, ThreatStep.BombMakerPresenceTalk));
            Assert.Equal("The Bomb Maker is hunting the hacker", ThreatBoard.PlusBanner(null, EnemySet.BombMaker, bmOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.None, ThreatStep.BombMakerAmbushArmed));
            Assert.Equal("The Bomb Maker is behind the hacker", ThreatBoard.PlusBanner(null, EnemySet.BombMaker, bmOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.None, ThreatStep.BombMakerPcKill));
            Assert.Equal("The Bomb Maker is at the main door", ThreatBoard.PlusBanner(null, EnemySet.BombMaker, bmOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.None, ThreatStep.BombMakerDoorKill));
            Assert.Equal("The Bomb Maker is in the hallway", ThreatBoard.PlusBanner(null, EnemySet.BombMaker, bmOnly, false, ThreatStep.None, ThreatStep.None, ThreatStep.None, ThreatStep.BombMakerHallKill));

            tracker.Apply(ThreatKind.BombMaker, ThreatPhase.Step, ThreatStep.BombMakerPresenceTalk, null);
            Assert.Equal("The Bomb Maker is at the desk", ThreatBoard.PlusBanner(null, EnemySet.BombMaker, bmOnly, false, tracker));

            // Map markers (all four puppet ids map to BombMaker) and palette
            foreach (string id in new[] { "PlusBmPresence", "PlusBmPcKill", "PlusBmAptKill", "PlusBmHallKill" })
            {
                MarkerKind k;
                Assert.True(MapMarkers.KindOfActor(id, out k), id);
                Assert.Equal(MarkerKind.BombMaker, k);
            }
            Assert.Equal(ThreatKind.BombMaker, MapMarkers.ThreatOf(MarkerKind.BombMaker));
            Assert.Equal("Bomb Maker", MapMarkers.KindName(MarkerKind.BombMaker));
            Assert.Equal("M", Palette.MarkerLetter(MarkerKind.BombMaker));
            Assert.Equal(Palette.MarkerSlot(MarkerKind.BombMaker).Value.RgbaHex(), Palette.Marker(MarkerKind.BombMaker).RgbaHex());
        }

        [Fact]
        public void New_noir_tracker_banners_logs_and_map_marker()
        {
            var rec = new ThreatTracker { ReconcileAfter = 2.0 };
            var events = new List<ThreatEvent>();
            rec.Reconcile(EnemySet.NewNoir, 0u, 10.0, events);
            rec.Reconcile(EnemySet.NewNoir, 0u, 12.1, events);
            Assert.Contains(events, e => e.Kind == ThreatKind.NewNoir && e.Phase == ThreatPhase.Start);

            uint noirOnly = EnemySet.Of(EnemySet.NewNoir);
            Assert.Equal("The new Noir is here", ThreatBoard.PlusBanner(null, EnemySet.NewNoir, noirOnly, false, (ThreatTracker)null));
            var tracker = new ThreatTracker();
            tracker.Apply(ThreatKind.NewNoir, ThreatPhase.Step, ThreatStep.NewNoirAlley, null);
            Assert.Equal("The new Noir is in the alley", ThreatBoard.PlusBanner(null, EnemySet.NewNoir, noirOnly, false, tracker));
            tracker.Apply(ThreatKind.NewNoir, ThreatPhase.Step, ThreatStep.NewNoirFloor8, null);
            Assert.Equal("The new Noir is on the 8th floor", ThreatBoard.PlusBanner(null, EnemySet.NewNoir, noirOnly, false, tracker));
            tracker.Apply(ThreatKind.NewNoir, ThreatPhase.Step, ThreatStep.NewNoirComeCloser, null);
            Assert.Equal("The new Noir is playing her game", ThreatBoard.PlusBanner(null, EnemySet.NewNoir, noirOnly, false, tracker));
            tracker.Apply(ThreatKind.NewNoir, ThreatPhase.Step, ThreatStep.NewNoirDontMove, null);
            Assert.Equal("The new Noir: do not move", ThreatBoard.PlusBanner(null, EnemySet.NewNoir, noirOnly, false, tracker));
            tracker.Apply(ThreatKind.NewNoir, ThreatPhase.Step, ThreatStep.NewNoirMaleHallway, null);
            Assert.Equal("The male Noir is at the 8th floor door", ThreatBoard.PlusBanner(null, EnemySet.NewNoir, noirOnly, false, tracker));
            tracker.Apply(ThreatKind.NewNoir, ThreatPhase.Step, ThreatStep.NewNoirMaleJump, null);
            Assert.Equal("The male Noir is attacking", ThreatBoard.PlusBanner(null, EnemySet.NewNoir, noirOnly, false, tracker));

            Assert.NotNull(ThreatBoard.Describe(ThreatKind.NewNoir, ThreatPhase.Start, false));
            Assert.NotNull(ThreatBoard.Describe(ThreatKind.NewNoir, ThreatPhase.End, false));
            foreach (ThreatStep step in new[]
            {
                ThreatStep.NewNoirAlley, ThreatStep.NewNoirFloor8, ThreatStep.NewNoirComeCloser, ThreatStep.NewNoirHeadTilt,
                ThreatStep.NewNoirDontMove, ThreatStep.NewNoirTooClose, ThreatStep.NewNoirFemaleJump,
                ThreatStep.NewNoirMaleHallway, ThreatStep.NewNoirMaleJump
            })
            {
                Assert.NotNull(ThreatBoard.Describe(ThreatKind.NewNoir, ThreatPhase.Step, step, null, false));
            }

            foreach (string id in new[] { "PlusNewNoirFemale", "PlusNewNoirMale" })
            {
                MarkerKind k;
                Assert.True(MapMarkers.KindOfActor(id, out k), id);
                Assert.Equal(MarkerKind.NewNoir, k);
            }
            Assert.Equal(ThreatKind.NewNoir, MapMarkers.ThreatOf(MarkerKind.NewNoir));
            Assert.Equal("New Noir", MapMarkers.KindName(MarkerKind.NewNoir));
            Assert.Equal("N", Palette.MarkerLetter(MarkerKind.NewNoir));
            Assert.Equal(Palette.MarkerSlot(MarkerKind.NewNoir).Value.RgbaHex(), Palette.Marker(MarkerKind.NewNoir).RgbaHex());
        }

        [Fact]
        public void Delfalco_tracker_banners_logs_kill_text_and_map_marker()
        {
            Assert.Equal(ThreatKind.Delfalco, ThreatText.KillerOf("YOU WERE CAUGHT"));
            Assert.Equal(ThreatKind.Delfalco, ThreatText.KillerOf("YOU WERE FOUND"));
            Assert.Equal("THE HACKER IS DEAD (YOU WERE CAUGHT)", ThreatText.KillBanner("YOU WERE CAUGHT"));
            Assert.Equal("THE HACKER IS DEAD (YOU WERE FOUND)", ThreatText.KillBanner("YOU WERE FOUND"));

            uint delfOnly = EnemySet.Of(EnemySet.Delfalco);
            Assert.Equal("Delfalco is here", ThreatBoard.PlusBanner(null, EnemySet.Delfalco, delfOnly, false, (ThreatTracker)null));

            var tracker = new ThreatTracker();
            tracker.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoStairwellTrap, null);
            Assert.Equal("Delfalco is by the elevator", ThreatBoard.PlusBanner(null, EnemySet.Delfalco, delfOnly, false, tracker));
            tracker.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoChase, null);
            Assert.Equal("Delfalco is chasing the hacker", ThreatBoard.PlusBanner(null, EnemySet.Delfalco, delfOnly, false, tracker));
            tracker.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoAlleyPatrol, null);
            Assert.Equal("Delfalco is in the alley", ThreatBoard.PlusBanner(null, EnemySet.Delfalco, delfOnly, false, tracker));
            tracker.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoAlleyChase, null);
            Assert.Equal("Delfalco is chasing in the alley", ThreatBoard.PlusBanner(null, EnemySet.Delfalco, delfOnly, false, tracker));
            tracker.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoHomeApproach, null);
            Assert.Equal("Delfalco is walking to the apartment", ThreatBoard.PlusBanner(null, EnemySet.Delfalco, delfOnly, false, tracker));
            tracker.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoHomeSearch, null);
            Assert.Equal("Delfalco is searching the apartment", ThreatBoard.PlusBanner(null, EnemySet.Delfalco, delfOnly, false, tracker));
            tracker.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoHomeLeave, null);
            Assert.Equal("Delfalco is leaving the apartment", ThreatBoard.PlusBanner(null, EnemySet.Delfalco, delfOnly, false, tracker));
            tracker.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoChaseKill, null);
            Assert.Equal("Delfalco caught the hacker", ThreatBoard.PlusBanner(null, EnemySet.Delfalco, delfOnly, false, tracker));

            Assert.NotNull(ThreatBoard.Describe(ThreatKind.Delfalco, ThreatPhase.Start, false));
            Assert.NotNull(ThreatBoard.Describe(ThreatKind.Delfalco, ThreatPhase.End, false));
            foreach (ThreatStep step in new[]
            {
                ThreatStep.DelfalcoStairwellTrap, ThreatStep.DelfalcoChase, ThreatStep.DelfalcoCamTrap,
                ThreatStep.DelfalcoAlleyPatrol, ThreatStep.DelfalcoAlleyChase, ThreatStep.DelfalcoHomeApproach,
                ThreatStep.DelfalcoHomeSearch, ThreatStep.DelfalcoHomeLeave, ThreatStep.DelfalcoChaseKill,
                ThreatStep.DelfalcoBehindKill, ThreatStep.DelfalcoDoorKill
            })
            {
                Assert.NotNull(ThreatBoard.Describe(ThreatKind.Delfalco, ThreatPhase.Step, step, null, false));
            }

            MarkerKind k;
            Assert.True(MapMarkers.KindOfActor("PlusDelfalco", out k));
            Assert.Equal(MarkerKind.Delfalco, k);
            Assert.Equal(ThreatKind.Delfalco, MapMarkers.ThreatOf(MarkerKind.Delfalco));
            Assert.Equal("Delfalco", MapMarkers.KindName(MarkerKind.Delfalco));
            Assert.Equal("F", Palette.MarkerLetter(MarkerKind.Delfalco));
            Assert.Equal(Palette.MarkerSlot(MarkerKind.Delfalco).Value.RgbaHex(), Palette.Marker(MarkerKind.Delfalco).RgbaHex());
        }

        [Fact]
        public void Phone_and_laser_steps_banners_logs_and_map_markers()
        {
            Assert.True(ThreatTracker.IsPlusStep(ThreatStep.ExecutionerHallEnter));
            Assert.True(ThreatTracker.IsPlusStep(ThreatStep.BreatherPhoneRing));
            Assert.True(ThreatTracker.IsPlusStep(ThreatStep.HitmanLaserSweep));
            Assert.False(ThreatTracker.IsPlusStep(ThreatStep.BreatherAtDoor));
            Assert.False(ThreatTracker.IsPlusStep(ThreatStep.HitmanApproach));

            // Lucas's laser banner overrides the Hitman banner for sweep and kill steps
            Assert.Equal("A laser is sweeping the apartment",
                ThreatBoard.Banner(ThreatBoard.EnemyHitman, null, ThreatStep.HitmanLaserSweep));
            Assert.Equal("The laser struck the apartment",
                ThreatBoard.Banner(ThreatBoard.EnemyHitman, null, ThreatStep.HitmanLaserKill));

            // Breather phone banners when hacker is not at the dead drop
            var tracker = new ThreatTracker();
            uint breatherOnly = EnemySet.Of(ThreatBoard.EnemyBreather);
            tracker.Apply(ThreatKind.Breather, ThreatPhase.Step, ThreatStep.BreatherPhoneRing, null);
            Assert.Equal("The apartment phone is ringing",
                ThreatBoard.PlusBanner(null, ThreatBoard.EnemyBreather, breatherOnly, false, tracker));
            tracker.Apply(ThreatKind.Breather, ThreatPhase.Step, ThreatStep.BreatherPhoneAnswered, null);
            Assert.Equal("The hacker is on the phone",
                ThreatBoard.PlusBanner(null, ThreatBoard.EnemyBreather, breatherOnly, false, tracker));
            tracker.Apply(ThreatKind.Breather, ThreatPhase.Step, ThreatStep.BreatherPhoneKillArmed, null);
            Assert.Equal("The Breather is after the hacker",
                ThreatBoard.PlusBanner(null, ThreatBoard.EnemyBreather, breatherOnly, false, tracker));

            // Operator log descriptions for all phone & laser steps
            foreach (ThreatStep step in new[]
            {
                ThreatStep.BreatherPhoneRing, ThreatStep.BreatherPhoneAnswered, ThreatStep.BreatherPhoneIgnored,
                ThreatStep.BreatherPhoneKillArmed, ThreatStep.BreatherNightNightJump, ThreatStep.BreatherFloor8Jump
            })
            {
                Assert.NotNull(ThreatBoard.Describe(ThreatKind.Breather, ThreatPhase.Step, step, null, false));
            }
            foreach (ThreatStep step in new[]
            {
                ThreatStep.HitmanLaserSweep, ThreatStep.HitmanLaserGone, ThreatStep.HitmanLaserKill
            })
            {
                Assert.NotNull(ThreatBoard.Describe(ThreatKind.Hitman, ThreatPhase.Step, step, null, false));
            }

            // Map markers for Breather jumpscare actors (phone and laser have no map marker)
            MarkerKind k;
            Assert.True(MapMarkers.KindOfActor("PlusBreatherNightNight", out k));
            Assert.Equal(MarkerKind.Breather, k);
            Assert.True(MapMarkers.KindOfActor("PlusBreatherFloor8", out k));
            Assert.Equal(MarkerKind.Breather, k);
            Assert.False(MapMarkers.KindOfActor("PlusPhone", out k));
            Assert.False(MapMarkers.KindOfActor("PlusLucasLaser", out k));
        }

        [Fact]
        public void Protocol_version_raised_without_breaking_older_guest_floors()
        {
            Assert.Equal(18, ProtocolInfo.ProtoMinor);
            Assert.Equal(18, ProtocolInfo.PlusEnemiesMinor);
            Assert.Equal(15, ProtocolInfo.RequiredGuestMinor(ModeId.Operator, false, true));
            Assert.Equal(16, ProtocolInfo.RequiredGuestMinor(ModeId.Director, false, true));
            Assert.Equal(17, ProtocolInfo.RequiredGuestMinor(ModeId.Guard, false, true));
            Assert.Equal(4, ProtocolInfo.RequiredGuestMinor(ModeId.Operator, false, false));
        }
        [Fact]
        public void Reconcile_keeps_a_backed_threat_without_the_mutex()
        {
            // R172: Delfalco's camera trap and Lucas's laser run without the enemy mutex
            Assert.Equal(0u, ThreatTracker.KindBit(ThreatKind.None));
            Assert.NotEqual(ThreatTracker.KindBit(ThreatKind.Delfalco), ThreatTracker.KindBit(ThreatKind.Hitman));
            uint backed = ThreatTracker.KindBit(ThreatKind.Delfalco) | ThreatTracker.KindBit(ThreatKind.Hitman);

            var rec = new ThreatTracker { ReconcileAfter = 2.0 };
            var events = new List<ThreatEvent>();
            Assert.True(rec.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoCamTrap, null));
            Assert.True(rec.Apply(ThreatKind.Hitman, ThreatPhase.Start, ThreatStep.None, null));
            Assert.True(rec.Apply(ThreatKind.Hitman, ThreatPhase.Step, ThreatStep.HitmanLaserSweep, null));
            rec.Reconcile(ThreatBoard.EnemyIdle, 0u, backed, 10.0, events);
            rec.Reconcile(ThreatBoard.EnemyIdle, 0u, backed, 12.1, events);
            rec.Reconcile(ThreatBoard.EnemyIdle, 0u, backed, 30.0, events);
            Assert.Empty(events);
            Assert.True(rec.IsActive(ThreatKind.Delfalco));
            Assert.Equal(ThreatStep.DelfalcoCamTrap, rec.StepOf(ThreatKind.Delfalco));
            Assert.True(rec.IsActive(ThreatKind.Hitman));

            // the backing goes away (laser gone): the missing mutex ends it after ReconcileAfter, as before
            uint delfalcoOnly = ThreatTracker.KindBit(ThreatKind.Delfalco);
            rec.Reconcile(ThreatBoard.EnemyIdle, 0u, delfalcoOnly, 40.0, events);
            Assert.Empty(events);
            rec.Reconcile(ThreatBoard.EnemyIdle, 0u, delfalcoOnly, 42.1, events);
            Assert.Contains(events, e => e.Kind == ThreatKind.Hitman && e.Phase == ThreatPhase.End);
            Assert.DoesNotContain(events, e => e.Kind == ThreatKind.Delfalco);
            Assert.False(rec.IsActive(ThreatKind.Hitman));
            Assert.True(rec.IsActive(ThreatKind.Delfalco));

            // an unbacked step without the mutex still ends, through the old overload too
            events.Clear();
            var plain = new ThreatTracker { ReconcileAfter = 2.0 };
            Assert.True(plain.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoCamTrap, null));
            plain.Reconcile(ThreatBoard.EnemyIdle, 0u, 10.0, events);
            plain.Reconcile(ThreatBoard.EnemyIdle, 0u, 12.1, events);
            Assert.Contains(events, e => e.Kind == ThreatKind.Delfalco && e.Phase == ThreatPhase.End);
            Assert.False(plain.IsActive(ThreatKind.Delfalco));

            // the mutex still starts a threat, backed or not
            events.Clear();
            var start = new ThreatTracker { ReconcileAfter = 2.0 };
            uint more = EnemySet.Of(EnemySet.Delfalco);
            start.Reconcile(ThreatBoard.EnemyHitman, more, backed, 10.0, events);
            start.Reconcile(ThreatBoard.EnemyHitman, more, backed, 12.1, events);
            Assert.Contains(events, e => e.Kind == ThreatKind.Hitman && e.Phase == ThreatPhase.Start);
            Assert.Contains(events, e => e.Kind == ThreatKind.Delfalco && e.Phase == ThreatPhase.Start);
            Assert.True(start.IsActive(ThreatKind.Delfalco));
        }

        [Fact]
        public void Threat_wire_downgrades_plus_events_and_snapshots_for_1_17_guests()
        {
            const ushort oldGuest = 17;
            const ushort newGuest = 18;

            Assert.False(ThreatWire.SupportsPlus(oldGuest));
            Assert.True(ThreatWire.SupportsPlus(newGuest));
            Assert.True(ThreatWire.IsPlusActorId("PlusExeWalk"));
            Assert.True(ThreatWire.IsPlusActorId("PlusPhone"));
            Assert.False(ThreatWire.IsPlusActorId("Hitman:foo"));
            Assert.False(ThreatWire.IsPlusActorId(null));

            // WTTG2+-only non-Kill events are dropped for 1.17, passed through for 1.18
            var exeStep = new ThreatEvent { Kind = ThreatKind.Executioner, Phase = ThreatPhase.Step, Step = ThreatStep.ExecutionerWhistle };
            ThreatEvent wire;
            Assert.False(ThreatWire.ForGuest(exeStep, oldGuest, out wire));
            Assert.True(ThreatWire.ForGuest(exeStep, newGuest, out wire));
            Assert.Equal(ThreatKind.Executioner, wire.Kind);
            Assert.Equal(ThreatStep.ExecutionerWhistle, wire.Step);

            // WTTG2+-only Kill is remapped to ThreatKind.None with no step for 1.17, kept for 1.18
            var exeKill = new ThreatEvent { Kind = ThreatKind.Executioner, Phase = ThreatPhase.Kill, Step = ThreatStep.ExecutionerPunch, Detail = "YOU'VE BEEN SENT TO THE WAITING ROOM" };
            Assert.True(ThreatWire.ForGuest(exeKill, oldGuest, out wire));
            Assert.Equal(ThreatKind.None, wire.Kind);
            Assert.Equal(ThreatPhase.Kill, wire.Phase);
            Assert.Equal(ThreatStep.None, wire.Step);
            Assert.Equal("YOU'VE BEEN SENT TO THE WAITING ROOM", wire.Detail);
            Assert.True(ThreatWire.ForGuest(exeKill, newGuest, out wire));
            Assert.Equal(ThreatKind.Executioner, wire.Kind);
            Assert.Equal(ThreatStep.ExecutionerPunch, wire.Step);

            // Original threat carrying a WTTG2+ step (Breather by phone, Lucas's laser): Step downgrades to Start with no step for 1.17
            var phoneRing = new ThreatEvent { Kind = ThreatKind.Breather, Phase = ThreatPhase.Step, Step = ThreatStep.BreatherPhoneRing };
            var phoneAns = new ThreatEvent { Kind = ThreatKind.Breather, Phase = ThreatPhase.Step, Step = ThreatStep.BreatherPhoneAnswered };
            Assert.True(ThreatWire.ForGuest(phoneRing, oldGuest, out wire));
            Assert.Equal(ThreatKind.Breather, wire.Kind);
            Assert.Equal(ThreatPhase.Start, wire.Phase);
            Assert.Equal(ThreatStep.None, wire.Step);
            // Guest tracker activates Breather on the first downgraded Start and ignores the second repeat
            var guestTracker = new ThreatTracker();
            Assert.True(guestTracker.Apply(wire.Kind, wire.Phase, wire.Step, wire.Detail));
            Assert.True(ThreatWire.ForGuest(phoneAns, oldGuest, out wire));
            Assert.Equal(ThreatPhase.Start, wire.Phase);
            Assert.Equal(ThreatStep.None, wire.Step);
            Assert.False(guestTracker.Apply(wire.Kind, wire.Phase, wire.Step, wire.Detail));

            // 1.18 gets the phone step unchanged
            Assert.True(ThreatWire.ForGuest(phoneRing, newGuest, out wire));
            Assert.Equal(ThreatPhase.Step, wire.Phase);
            Assert.Equal(ThreatStep.BreatherPhoneRing, wire.Step);

            // Original threat with WTTG2+ step on Kill keeps Kill and strips the step for 1.17
            var laserKill = new ThreatEvent { Kind = ThreatKind.Hitman, Phase = ThreatPhase.Kill, Step = ThreatStep.HitmanLaserKill, Detail = "ASSASSINATED" };
            Assert.True(ThreatWire.ForGuest(laserKill, oldGuest, out wire));
            Assert.Equal(ThreatKind.Hitman, wire.Kind);
            Assert.Equal(ThreatPhase.Kill, wire.Phase);
            Assert.Equal(ThreatStep.None, wire.Step);
            Assert.Equal("ASSASSINATED", wire.Detail);

            // Original threat with original step passes through unchanged for 1.17
            var lockPick = new ThreatEvent { Kind = ThreatKind.Hitman, Phase = ThreatPhase.Step, Step = ThreatStep.HitmanLockPick };
            Assert.True(ThreatWire.ForGuest(lockPick, oldGuest, out wire));
            Assert.Equal(ThreatPhase.Step, wire.Phase);
            Assert.Equal(ThreatStep.HitmanLockPick, wire.Step);

            // Snapshot: 1.17 drops WTTG2+-only kinds, clears WTTG2+ steps on original kinds, and remaps a WTTG2+ killer
            var hostTracker = new ThreatTracker();
            hostTracker.Apply(ThreatKind.Executioner, ThreatPhase.Step, ThreatStep.ExecutionerHallWalk, null);
            hostTracker.Apply(ThreatKind.Breather, ThreatPhase.Step, ThreatStep.BreatherPhoneRing, null);
            hostTracker.Apply(ThreatKind.Hitman, ThreatPhase.Step, ThreatStep.HitmanLockPick, null);
            hostTracker.Apply(ThreatKind.Delfalco, ThreatPhase.Kill, ThreatStep.None, "YOU WERE CAUGHT");

            ThreatSnapshotMsg oldSnap = ThreatWire.SnapshotForGuest(hostTracker, oldGuest);
            Assert.True(oldSnap.HostDied);
            Assert.Equal(ThreatKind.None, oldSnap.Killer);
            Assert.Equal("YOU WERE CAUGHT", oldSnap.Reason);
            Assert.Equal(2, oldSnap.Running.Count);
            Assert.Contains(oldSnap.Running, s => s.Kind == ThreatKind.Breather && s.Step == ThreatStep.None);
            Assert.Contains(oldSnap.Running, s => s.Kind == ThreatKind.Hitman && s.Step == ThreatStep.HitmanLockPick);
            Assert.DoesNotContain(oldSnap.Running, s => s.Kind == ThreatKind.Executioner);

            ThreatSnapshotMsg newSnap = ThreatWire.SnapshotForGuest(hostTracker, newGuest);
            Assert.Equal(ThreatKind.Delfalco, newSnap.Killer);
            Assert.Equal(3, newSnap.Running.Count);
            Assert.Contains(newSnap.Running, s => s.Kind == ThreatKind.Executioner && s.Step == ThreatStep.ExecutionerHallWalk);
            Assert.Contains(newSnap.Running, s => s.Kind == ThreatKind.Breather && s.Step == ThreatStep.BreatherPhoneRing);
            Assert.Contains(newSnap.Running, s => s.Kind == ThreatKind.Hitman && s.Step == ThreatStep.HitmanLockPick);
        }

        [Fact]
        public void Plus_banner_shows_mutexless_delfalco_cam_trap_and_laser_without_duplicates()
        {
            // R172: DelfalcoCamTrap runs with enemyState idle and allEnemies == 0
            var delf = new ThreatTracker();
            delf.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoCamTrap, null);
            Assert.Equal("Delfalco is outside the door",
                ThreatBoard.PlusBanner(null, ThreatBoard.EnemyIdle, 0u, false, delf));
            // When the bit IS set, no duplicate line
            Assert.Equal("Delfalco is outside the door",
                ThreatBoard.PlusBanner(null, EnemySet.Delfalco, EnemySet.Of(EnemySet.Delfalco), false, delf));

            // R172: Lucas's laser sweep and kill run with enemyState idle and allEnemies == 0
            var laser = new ThreatTracker();
            laser.Apply(ThreatKind.Hitman, ThreatPhase.Step, ThreatStep.HitmanLaserSweep, null);
            string baseIdle = ThreatBoard.Banner(ThreatBoard.EnemyIdle, null, laser.StepOf(ThreatKind.Hitman));
            Assert.Null(baseIdle);
            Assert.Equal("A laser is sweeping the apartment",
                ThreatBoard.PlusBanner(baseIdle, ThreatBoard.EnemyIdle, 0u, false, laser));

            // When EnemyHitman IS held, Banner() already carries the laser line -> no duplicate
            string baseHitman = ThreatBoard.Banner(ThreatBoard.EnemyHitman, null, laser.StepOf(ThreatKind.Hitman));
            Assert.Equal("A laser is sweeping the apartment", baseHitman);
            Assert.Equal("A laser is sweeping the apartment",
                ThreatBoard.PlusBanner(baseHitman, ThreatBoard.EnemyHitman, EnemySet.Of(ThreatBoard.EnemyHitman), false, laser));

            laser.Apply(ThreatKind.Hitman, ThreatPhase.Step, ThreatStep.HitmanLaserKill, null);
            Assert.Equal("The laser struck the apartment",
                ThreatBoard.PlusBanner(null, ThreatBoard.EnemyIdle, 0u, false, laser));

            // Combined: mutex-less laser + mutex-less Delfalco cam trap together with allEnemies == 0
            var both = new ThreatTracker();
            both.Apply(ThreatKind.Hitman, ThreatPhase.Step, ThreatStep.HitmanLaserSweep, null);
            both.Apply(ThreatKind.Delfalco, ThreatPhase.Step, ThreatStep.DelfalcoCamTrap, null);
            Assert.Equal("A laser is sweeping the apartment - Delfalco is outside the door",
                ThreatBoard.PlusBanner(null, ThreatBoard.EnemyIdle, 0u, false, both));

            // Alongside another active enemy holding the mutex
            string baseCult = ThreatBoard.Banner(ThreatBoard.EnemyCult, null, both.StepOf(ThreatKind.Hitman));
            Assert.Equal("Someone is in the apartment - A laser is sweeping the apartment - Delfalco is outside the door",
                ThreatBoard.PlusBanner(baseCult, ThreatBoard.EnemyCult, EnemySet.Of(ThreatBoard.EnemyCult), false, both));
        }

        [Fact]
        public void Watchdog_release_selection_and_deferred_save_unlock()
        {
            // Save lock: vanilla always clears; WTTG2+ keeps only when another enemy bit remains (R176).
            Assert.False(ThreatWatchdog.KeepSaveLock(false, 0u));
            Assert.False(ThreatWatchdog.KeepSaveLock(false, EnemySet.Of(EnemySet.Delfalco)));
            Assert.False(ThreatWatchdog.KeepSaveLock(true, 0u));
            Assert.True(ThreatWatchdog.KeepSaveLock(true, EnemySet.Of(EnemySet.Delfalco)));

            // Deferred save unlock: only when pending, enemy state is idle (not LOCKED), no power lock-out, and no active bits.
            Assert.True(ThreatWatchdog.CanClearDeferredSaveLock(true, ThreatBoard.EnemyIdle, false, 0u));
            Assert.False(ThreatWatchdog.CanClearDeferredSaveLock(false, ThreatBoard.EnemyIdle, false, 0u));
            Assert.False(ThreatWatchdog.CanClearDeferredSaveLock(true, ThreatBoard.EnemyLocked, false, 0u));
            Assert.False(ThreatWatchdog.CanClearDeferredSaveLock(true, EnemySet.NewNoir, false, 0u));
            Assert.False(ThreatWatchdog.CanClearDeferredSaveLock(true, ThreatBoard.EnemyIdle, true, 0u));
            Assert.False(ThreatWatchdog.CanClearDeferredSaveLock(true, ThreatBoard.EnemyIdle, false, EnemySet.Of(EnemySet.NewNoir)));

            // Threat end selection: WTTG2+ single-enemy release ends only that enemy's threat; vanilla or lock-out-only ends all.
            Assert.True(ThreatWatchdog.ShouldEndThreat(true, EnemySet.Tanner, ThreatKind.Tanner));
            Assert.False(ThreatWatchdog.ShouldEndThreat(true, EnemySet.Tanner, ThreatKind.Delfalco));
            Assert.False(ThreatWatchdog.ShouldEndThreat(true, EnemySet.Tanner, ThreatKind.DollMaker));
            Assert.True(ThreatWatchdog.ShouldEndThreat(true, ThreatBoard.EnemyIdle, ThreatKind.Delfalco));
            Assert.True(ThreatWatchdog.ShouldEndThreat(true, ThreatBoard.EnemyLocked, ThreatKind.Delfalco));
            Assert.True(ThreatWatchdog.ShouldEndThreat(false, ThreatBoard.EnemyDollMaker, ThreatKind.DollMaker));
            Assert.True(ThreatWatchdog.ShouldEndThreat(false, ThreatBoard.EnemyDollMaker, ThreatKind.Hitman));
        }
    }
}
