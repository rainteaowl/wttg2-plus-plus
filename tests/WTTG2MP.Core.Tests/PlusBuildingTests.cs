using System.Collections.Generic;
using WTTG2MP.Core.Anomaly;
using WTTG2MP.Core.Config;
using WTTG2MP.Core.Interp;
using WTTG2MP.Core.Protocol;
using WTTG2MP.Core.Rules;
using WTTG2MP.Core.Session;
using WTTG2MP.Core.State;
using Xunit;

namespace WTTG2MP.Core.Tests
{
    /// <summary>WTTG2+ building sync (plus-plan P1, protocol 1.17): elevator, keypad, killed lights, items, VPNs, cameras and anomalies.</summary>
    public class PlusBuildingTests
    {
        static T RoundTrip<T>(T msg) where T : IMessage
        {
            MsgType t;
            return (T)Codec.Decode(Codec.Encode(msg), out t);
        }

        static BuildingState SampleBuilding()
        {
            var b = new BuildingState
            {
                ElevatorPresent = true,
                ElevatorInteractive = true,
                ElevatorFloor = 8,
                ElevatorTargetFloor = 1,
                ElevatorY = 27.5f,
                ElevatorDoorAngle = -45f,
                ElevatorDoorActive = true,
                ElevatorLightOn = true,
                ElevatorMoving = true,
                ElevatorRider = ElevatorRider.Both,
                ElevatorImpostorMask = 0x2F,
                KeypadOwned = true,
                KeypadLocked = true,
                KeypadCode = 42019,
                KilledLightsMask = 0x05,
                SulphurCount = 3,
                RouterOwned = true,
                RouterActive = true,
                RouterSwitch = 2,
                RouterJammed = true,
                TarotOwned = true,
                TarotOnTable = true,
                TarotCardsPulled = 3,
                SecCamOwned = true,
                StrongFlashlightOwned = true,
            };
            b.Vpns.Add(new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(1f, 40f, -2f), Rot = new Vec3(0f, 90f, 0f) });
            b.Vpns.Add(new VpnInfo { Slot = 2, Level = 2, Where = VpnWhere.Home });
            b.Vpns.Add(new VpnInfo { Slot = 4, Level = 3, Where = VpnWhere.Guard });
            return b;
        }

        [Fact]
        public void Building_state_round_trips_through_codec()
        {
            BuildingState orig = SampleBuilding();
            BuildingStateMsg decoded = RoundTrip(new BuildingStateMsg { Full = true, State = orig });
            Assert.True(decoded.Full);
            Assert.True(orig.SameAs(decoded.State));
            Assert.Equal(42019, decoded.State.KeypadCode);
            Assert.Equal(ElevatorRider.Both, decoded.State.ElevatorRider);
            Assert.Equal(3, decoded.State.Vpns.Count);
            Assert.Equal(VpnWhere.Guard, decoded.State.Vpns[2].Where);
            Assert.Equal(3, decoded.State.TarotCardsPulled);
            Assert.Contains("elevator F8->F1", decoded.State.Summary());
            Assert.Contains("keypad locked 42019", decoded.State.Summary());
            Assert.Contains("tarot 3 pulled", decoded.State.Summary());

            // Tarot counts above 10 (up to MaxTarotCards) round-trip cleanly
            BuildingState thirty = SampleBuilding();
            thirty.TarotCardsPulled = 30;
            Assert.Equal(30, RoundTrip(new BuildingStateMsg { State = thirty }).State.TarotCardsPulled);
        }

        [Fact]
        public void Building_state_rejects_malformed_wire_values()
        {
            MsgType t;
            // FormatVersion 0 (byte 0 = MsgType, byte 1 = Full, byte 2 = FormatVersion)
            byte[] badVer = Codec.Encode(new BuildingStateMsg { State = SampleBuilding() });
            badVer[2] = 0;
            Assert.Throws<ProtocolException>(() => Codec.Decode(badVer, out t));

            BuildingState badFloor = SampleBuilding();
            badFloor.ElevatorFloor = 7; // unbuilt floor
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badFloor }), out t));

            BuildingState badTargetFloor = SampleBuilding();
            badTargetFloor.ElevatorTargetFloor = 2; // unbuilt floor
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badTargetFloor }), out t));

            BuildingState badRider = SampleBuilding();
            badRider.ElevatorRider = (ElevatorRider)4;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badRider }), out t));

            BuildingState badCode = SampleBuilding();
            badCode.KeypadCode = 100000;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badCode }), out t));

            BuildingState badSwitch = SampleBuilding();
            badSwitch.RouterSwitch = 5;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badSwitch }), out t));

            BuildingState badTarot = SampleBuilding();
            badTarot.TarotCardsPulled = (byte)(BuildingState.MaxTarotCards + 1);
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badTarot }), out t));

            BuildingState badY = SampleBuilding();
            badY.ElevatorY = float.NaN;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badY }), out t));

            BuildingState badVpnWhere = SampleBuilding();
            badVpnWhere.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = (VpnWhere)5 };
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badVpnWhere }), out t));

            // Vpns.Count > MaxVpns: overwrite the trailing count byte of a 0-VPN building state
            BuildingState zeroVpns = SampleBuilding();
            zeroVpns.Vpns.Clear();
            byte[] tooManyVpns = Codec.Encode(new BuildingStateMsg { State = zeroVpns });
            tooManyVpns[tooManyVpns.Length - 1] = (byte)(BuildingState.MaxVpns + 1);
            Assert.Throws<ProtocolException>(() => Codec.Decode(tooManyVpns, out t));

            // Non-finite VPN Pos / Rot and out-of-range placed VPN coordinates
            BuildingState nanPos = SampleBuilding();
            nanPos.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(float.NaN, 0f, 0f) };
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = nanPos }), out t));

            BuildingState infPos = SampleBuilding();
            infPos.Vpns[1] = new VpnInfo { Slot = 2, Level = 2, Where = VpnWhere.Home, Pos = new Vec3(0f, float.PositiveInfinity, 0f) };
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = infPos }), out t));

            BuildingState infRot = SampleBuilding();
            infRot.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(1f, 2f, 3f), Rot = new Vec3(0f, 0f, float.NegativeInfinity) };
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = infRot }), out t));

            BuildingState hugePlaced = SampleBuilding();
            hugePlaced.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(BuildingState.MaxCoord + 1f, 0f, 0f) };
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = hugePlaced }), out t));

            BuildingState hugePlacedRot = SampleBuilding();
            hugePlacedRot.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(1f, 2f, 3f), Rot = new Vec3(0f, -(BuildingState.MaxCoord + 1f), 0f) };
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = hugePlacedRot }), out t));

            // Bad VPN slot (>= MaxVpns), duplicate slot, and out-of-range level (not 1..3)
            BuildingState badVpnSlot = SampleBuilding();
            badVpnSlot.Vpns[0] = new VpnInfo { Slot = (byte)BuildingState.MaxVpns, Level = 1, Where = VpnWhere.Home };
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badVpnSlot }), out t));

            BuildingState dupVpnSlot = SampleBuilding();
            dupVpnSlot.Vpns[1] = new VpnInfo { Slot = dupVpnSlot.Vpns[0].Slot, Level = 2, Where = VpnWhere.Home };
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = dupVpnSlot }), out t));

            BuildingState lowVpnLevel = SampleBuilding();
            lowVpnLevel.Vpns[0] = new VpnInfo { Slot = 0, Level = 0, Where = VpnWhere.Home };
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = lowVpnLevel }), out t));

            BuildingState highVpnLevel = SampleBuilding();
            highVpnLevel.Vpns[0] = new VpnInfo { Slot = 0, Level = 4, Where = VpnWhere.Home };
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = highVpnLevel }), out t));
        }

        [Fact]
        public void DiscreteSameAs_detects_placed_vpn_position_and_rotation_changes()
        {
            BuildingState a = SampleBuilding();
            BuildingState b = a.Clone();
            Assert.True(a.DiscreteSameAs(b));

            b.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(1.5f, 40f, -2f), Rot = new Vec3(0f, 90f, 0f) };
            Assert.False(a.DiscreteSameAs(b));

            b = a.Clone();
            b.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(1f, 40f, -2f), Rot = new Vec3(0f, 100f, 0f) };
            Assert.False(a.DiscreteSameAs(b));

            // Non-placed VPN coordinate drift does not trigger a discrete diff
            b = a.Clone();
            b.Vpns[1] = new VpnInfo { Slot = 2, Level = 2, Where = VpnWhere.Home, Pos = new Vec3(5f, 40f, 5f) };
            Assert.True(a.DiscreteSameAs(b));
        }

        [Fact]
        public void Elevator_inside_bounds_separate_cabin_from_hallway()
        {
            float floor8 = BuildingState.ElevatorFloorY(8);
            Assert.True(BuildingState.IsInsideElevator(new Vec3(-27.85f, floor8, -6.29f), floor8));
            Assert.False(BuildingState.IsInsideElevator(new Vec3(-26.0f, floor8, -6.29f), floor8)); // hallway outside door
            Assert.False(BuildingState.IsInsideElevator(new Vec3(-27.85f, BuildingState.ElevatorFloorY(1), -6.29f), floor8)); // wrong floor
            Assert.False(BuildingState.IsInsideElevator(new Vec3(float.NaN, floor8, -6.29f), floor8));
            Assert.Equal(3, BuildingState.NearestElevatorFloor(BuildingState.ElevatorFloorY(3)));
            Assert.Equal(10, BuildingState.NearestElevatorFloor(BuildingState.ElevatorFloorY(10) - 0.5f));
            Assert.Equal(8, BuildingState.NearestElevatorFloor(float.NaN));
        }

        [Fact]
        public void Building_sender_rate_limits_motion_but_sends_discrete_changes_immediately()
        {
            var sender = new BuildingStateSender { MotionInterval = 0.05 };
            var sent = new List<BuildingStateMsg>();
            var b = new BuildingState { ElevatorPresent = true, ElevatorFloor = 8, ElevatorTargetFloor = 8, ElevatorY = BuildingState.ElevatorFloorY(8) };

            Assert.True(sender.Update(b, 1.0, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.True(sent[0].Full);
            Assert.False(sender.Update(b, 1.01, m => { sent.Add((BuildingStateMsg)m); return true; }));

            // Continuous motion within MotionInterval is held back, then sent once due
            b.ElevatorY -= 0.1f;
            Assert.False(sender.Update(b, 1.02, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.True(sender.Update(b, 1.06, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.False(sent[1].Full);

            // Discrete change (keypad locked) goes out immediately even within MotionInterval
            b.KeypadOwned = true;
            b.KeypadLocked = true;
            b.KeypadCode = 12345;
            Assert.True(sender.Update(b, 1.07, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.Equal(3, sender.Sent);
            Assert.False(sender.NeedsFull);

            // Failed send returns false without advancing state or Sent; retrying succeeds
            b.KeypadLocked = false;
            Assert.False(sender.Update(b, 1.13, m => false));
            Assert.Equal(3, sender.Sent);
            Assert.True(sender.Update(b, 1.14, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.Equal(4, sender.Sent);
            Assert.False(sent[3].Full);

            // RequestFull forces a Full message even with unchanged state
            sender.RequestFull();
            Assert.True(sender.NeedsFull);
            Assert.False(sender.Update(b, 1.15, m => false)); // failed full send keeps NeedsFull true
            Assert.True(sender.NeedsFull);
            Assert.Equal(4, sender.Sent);
            Assert.True(sender.Update(b, 1.16, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.True(sent[4].Full);
            Assert.False(sender.NeedsFull);
            Assert.Equal(5, sender.Sent);

            // Reset sets NeedsFull without clearing Sent (next world still logs its full send)
            sender.Reset();
            Assert.True(sender.NeedsFull);
            Assert.Equal(5, sender.Sent);
            Assert.True(sender.Update(b, 1.17, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.True(sent[5].Full);
            Assert.False(sender.NeedsFull);
            Assert.Equal(6, sender.Sent);
        }

        [Fact]
        public void Building_sender_rate_limits_flickering_discrete_changes_except_full()
        {
            var sender = new BuildingStateSender { MotionInterval = 0.05, DiscreteInterval = 0.05 };
            var sent = new List<BuildingStateMsg>();
            var b = new BuildingState { ElevatorPresent = true, ElevatorFloor = 8, ElevatorTargetFloor = 8, ElevatorY = BuildingState.ElevatorFloorY(8) };

            Assert.True(sender.Update(b, 1.00, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.True(sent[0].Full);

            // Flickering discrete field within DiscreteInterval is held back until the interval passes
            b.ElevatorRider = ElevatorRider.Host;
            Assert.False(sender.Update(b, 1.01, m => { sent.Add((BuildingStateMsg)m); return true; }));
            b.ElevatorRider = ElevatorRider.None;
            Assert.False(sender.Update(b, 1.02, m => { sent.Add((BuildingStateMsg)m); return true; }));
            b.ElevatorRider = ElevatorRider.Host;
            Assert.False(sender.Update(b, 1.04, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.True(sender.Update(b, 1.05, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.Equal(2, sender.Sent);
            Assert.False(sent[1].Full);
            Assert.Equal(ElevatorRider.Host, sent[1].State.ElevatorRider);

            // Another discrete change right after is held back, but a Full request is exempt
            b.ElevatorRider = ElevatorRider.None;
            Assert.False(sender.Update(b, 1.06, m => { sent.Add((BuildingStateMsg)m); return true; }));
            sender.RequestFull();
            Assert.True(sender.Update(b, 1.06, m => { sent.Add((BuildingStateMsg)m); return true; }));
            Assert.Equal(3, sender.Sent);
            Assert.True(sent[2].Full);
            Assert.Equal(ElevatorRider.None, sent[2].State.ElevatorRider);
        }

        static MirrorObservation ObsWithMainDoor(bool open)
        {
            var obs = new MirrorObservation();
            obs.Actual.Doors[RequestValidator.MainDoor] = new DoorState(open, false);
            return obs;
        }

        static RequestContext GuardCtx(Vec3 head)
        {
            return new RequestContext { Live = true, GuardMode = true, HasGuardHead = true, GuardHead = head, LocationCount = 16 };
        }

        [Fact]
        public void Guard_elevator_and_keypad_requests_are_validated()
        {
            var v = new RequestValidator();
            var g = new GuardWorldState();
            var b = new BuildingState
            {
                ElevatorPresent = true,
                ElevatorInteractive = true,
                ElevatorFloor = 8,
                ElevatorTargetFloor = 8,
                ElevatorY = BuildingState.ElevatorFloorY(8),
                KeypadOwned = true,
                KeypadLocked = false,
                KeypadCode = 54321,
            };
            MirrorObservation obs = ObsWithMainDoor(false);
            Vec3 hallway = new Vec3(-25.5f, b.ElevatorY, -6.3f);
            Vec3 cabin = new Vec3(-27.85f, b.ElevatorY, -6.29f);

            // Call elevator from hallway
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, GuardCtx(hallway), 1, g, b).Accepted);
            Assert.Equal(RequestReason.AlreadyDone, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 8 }, obs, GuardCtx(hallway), 1, g, b).Reason);
            Assert.Equal(RequestReason.UnknownTarget, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 4 }, obs, GuardCtx(hallway), 1, g, b).Reason);

            // Calling the elevator away while the hacker is inside is refused; riding together from inside is allowed
            b.ElevatorRider = ElevatorRider.Host;
            RequestVerdict hostInCab = v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, GuardCtx(hallway), 1, g, b);
            Assert.Equal(RequestReason.Busy, hostInCab.Reason);
            Assert.Contains("elevator", hostInCab.Detail);
            b.ElevatorRider = ElevatorRider.Both;
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, GuardCtx(hallway), 1, g, b).Reason);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(cabin), 1, g, b).Accepted);
            RequestContext hostBusy = GuardCtx(cabin);
            hostBusy.HostBusy = true;
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, hostBusy, 1, g, b).Reason);
            b.ElevatorRider = ElevatorRider.Guest;
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, GuardCtx(hallway), 1, g, b).Accepted);
            b.ElevatorRider = ElevatorRider.None;

            // Ride requires standing inside cabin and a known guard head
            Assert.Equal(RequestReason.TooFar, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(hallway), 1, g, b).Reason);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(cabin), 1, g, b).Accepted);
            RequestContext noHead = GuardCtx(cabin);
            noHead.HasGuardHead = false;
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, noHead, 1, g, b).Reason);

            b.ElevatorMoving = true;
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, GuardCtx(hallway), 1, g, b).Reason);
            b.ElevatorMoving = false;
            b.ElevatorInteractive = false;
            Assert.Equal(RequestReason.Disabled, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, GuardCtx(hallway), 1, g, b).Reason);
            Assert.Equal(RequestReason.Disabled, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(cabin), 1, g, b).Reason);

            // Keypad lock requires closed main door and matching code
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.KeypadLock, Light = 54321 }, obs, GuardCtx(hallway), 1, g, b).Accepted);
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.KeypadLock, Light = 11111 }, obs, GuardCtx(hallway), 1, g, b).Reason);
            Assert.Equal(RequestReason.DoorOpen, v.Validate(new RequestMsg { Action = RemoteAction.KeypadLock, Light = 54321 }, ObsWithMainDoor(true), GuardCtx(hallway), 1, g, b).Reason);
            b.KeypadLocked = true;
            Assert.Equal(RequestReason.AlreadyDone, v.Validate(new RequestMsg { Action = RemoteAction.KeypadLock, Light = 54321 }, obs, GuardCtx(hallway), 1, g, b).Reason);
        }

        [Fact]
        public void Guard_router_and_remote_vpn_requests_are_validated()
        {
            var v = new RequestValidator();
            var g = new GuardWorldState();
            g.Sensors.Add(new GuardSensor { Slot = 0, Where = SensorWhere.Home });
            var b = new BuildingState { RouterOwned = true, RouterActive = false };
            b.Vpns.Add(new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Home, Pos = new Vec3(0.5f, 40f, 0f) });
            b.Vpns.Add(new VpnInfo { Slot = 2, Level = 2, Where = VpnWhere.Hacker });
            MirrorObservation obs = ObsWithMainDoor(false);
            Vec3 pos = new Vec3(0f, 40f, 0f);

            // Router toggle works while off; restart needs router active
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.RouterToggle }, obs, GuardCtx(pos), 1, g, b).Accepted);
            Assert.Equal(RequestReason.AlreadyDone, v.Validate(new RequestMsg { Action = RemoteAction.RouterRestart }, obs, GuardCtx(pos), 1, g, b).Reason);
            b.RouterActive = true;
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.RouterRestart }, obs, GuardCtx(pos), 1, g, b).Accepted);
            b.RouterLocked = true;
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.RouterToggle }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.RouterRestart }, obs, GuardCtx(pos), 1, g, b).Reason);

            // VPN take, place and return; cannot carry both a sensor and a VPN
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 0 }, obs, GuardCtx(pos), 1, g, b).Accepted);
            Assert.Equal(RequestReason.Taken, v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 2 }, obs, GuardCtx(pos), 1, g, b).Reason);

            // Carrying a sensor refuses VpnTake
            g.Sensors[0] = new GuardSensor { Slot = 0, Where = SensorWhere.Guard };
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 0 }, obs, GuardCtx(pos), 1, g, b).Reason);
            g.Sensors[0] = new GuardSensor { Slot = 0, Where = SensorWhere.Home };

            b.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Guard };
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.SensorTake, Light = 0 }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 0, Pos = new Vec3(1f, 40f, 0f) }, obs, GuardCtx(pos), 1, g, b).Accepted);
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 0, Pos = new Vec3(float.NaN, 40f, 0f) }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.Equal(RequestReason.TooFar, v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 0, Pos = new Vec3(10f, 40f, 0f) }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.Equal(RequestReason.Taken, v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 2, Pos = new Vec3(1f, 40f, 0f) }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.Equal(RequestReason.Taken, v.Validate(new RequestMsg { Action = RemoteAction.VpnReturn, Light = 2 }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.VpnReturn, Light = 0 }, obs, GuardCtx(pos), 1, g, b).Accepted);
            Assert.Equal(RequestReason.UnknownTarget, v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 0, Pos = new Vec3(1f, 40f, 0f), Location = 16 }, obs, GuardCtx(pos), 1, g, b).Reason);
        }

        [Fact]
        public void Guard_building_actions_need_the_guard_within_reach()
        {
            var v = new RequestValidator();
            var g = new GuardWorldState();
            var b = new BuildingState { RouterOwned = true, RouterActive = true, KeypadOwned = true, KeypadCode = 54321 };
            b.Vpns.Add(new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Home, Pos = new Vec3(10f, 40f, 0f) });
            MirrorObservation obs = ObsWithMainDoor(false);
            Vec3 head = new Vec3(0f, 40f, 0f);

            RequestContext near = GuardCtx(head);
            near.HasTargetPos = true;
            near.TargetPos = new Vec3(1f, 40f, 0f);
            RequestContext far = GuardCtx(head);
            far.HasTargetPos = true;
            far.TargetPos = new Vec3(20f, 40f, 0f);

            foreach (RequestMsg r in new[]
            {
                new RequestMsg { Action = RemoteAction.KeypadLock, Light = 54321 },
                new RequestMsg { Action = RemoteAction.RouterToggle },
                new RequestMsg { Action = RemoteAction.RouterRestart },
            })
            {
                Assert.True(v.Validate(r, obs, near, 1, g, b).Accepted);
                Assert.Equal(RequestReason.TooFar, v.Validate(r, obs, far, 1, g, b).Reason);
                Assert.True(v.Validate(r, obs, GuardCtx(head), 1, g, b).Accepted); // the host could not find the object: no check
            }

            // the remote VPN's own position decides
            Assert.Equal(RequestReason.TooFar, v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 0 }, obs, GuardCtx(head), 1, g, b).Reason);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 0 }, obs, GuardCtx(new Vec3(9f, 40f, 0f)), 1, g, b).Accepted);
        }

        [Fact]
        public void Guard_building_actions_reject_missing_building_state_and_non_guard_mode()
        {
            var v = new RequestValidator();
            var g = new GuardWorldState();
            MirrorObservation obs = ObsWithMainDoor(false);
            Vec3 pos = new Vec3(0f, 40f, 0f);
            RemoteAction[] plusActions =
            {
                RemoteAction.ElevatorCall, RemoteAction.ElevatorRide, RemoteAction.KeypadLock,
                RemoteAction.RouterToggle, RemoteAction.RouterRestart,
                RemoteAction.VpnTake, RemoteAction.VpnPlace, RemoteAction.VpnReturn,
            };

            // Guard mode with building == null refuses every new building action as UnknownTarget
            foreach (RemoteAction a in plusActions)
                Assert.Equal(RequestReason.UnknownTarget, v.Validate(new RequestMsg { Action = a, Light = 1 }, obs, GuardCtx(pos), 1, g, null).Reason);

            // Non-guard mode (Operator) returns NotGuard for every new building action
            var opCtx = new RequestContext { Live = true, OperatorMode = true, RemoteActionsEnabled = true };
            BuildingState b = SampleBuilding();
            foreach (RemoteAction a in plusActions)
                Assert.Equal(RequestReason.NotGuard, v.Validate(new RequestMsg { Action = a, Light = 1 }, obs, opCtx, 1, g, b).Reason);
        }

        [Fact]
        public void Hacker_feed_names_wttg2plus_products_and_reports_building_events()
        {
            Assert.Equal("remote VPN level 2", HackerFeed.Product(7));
            Assert.Equal("remote VPN level 3", HackerFeed.Product(8));
            Assert.Equal("sulphur", HackerFeed.Product(9));
            Assert.Equal("router", HackerFeed.Product(10));
            Assert.Equal("tarot cards", HackerFeed.Product(11));
            Assert.Equal("surveillance camera", HackerFeed.Product(12));
            Assert.Equal("security keypad", HackerFeed.Product(13));
            Assert.Equal("strong flashlight", HackerFeed.Product(14));

            var feed = new HackerFeed();
            var b = new BuildingState();
            feed.OnBuilding(b);
            Assert.Empty(feed.Lines);

            b.KeypadOwned = true;
            b.KeypadCode = 7;
            feed.OnBuilding(b);
            Assert.Contains(feed.Lines, l => l.Text.Contains("00007"));

            b.KeypadLocked = true;
            b.RouterOwned = true;
            b.RouterJammed = true;
            feed.OnBuilding(b);
            Assert.Contains(feed.Lines, l => l.Text == "Keypad locked");
            Assert.Contains(feed.Lines, l => l.Text == "The router is jammed!" && l.Alert);

            // Reusing the same BuildingState instance does not alias HackerFeed's saved baseline
            int beforeCount = feed.Lines.Count;
            feed.OnBuilding(b);
            Assert.Equal(beforeCount, feed.Lines.Count);
            b.RouterJammed = false;
            feed.OnBuilding(b);
            Assert.Contains(feed.Lines, l => l.Text == "The router is back online" && !l.Alert);
        }

        [Fact]
        public void Building_state_CopyFrom_copies_all_fields_without_aliasing()
        {
            BuildingState src = SampleBuilding();
            var dst = new BuildingState();
            dst.Vpns.Add(new VpnInfo { Slot = 7, Level = 1, Where = VpnWhere.Home });

            dst.CopyFrom(src);
            Assert.True(src.SameAs(dst));
            Assert.Equal(src.Vpns.Count, dst.Vpns.Count);

            // Mutating source does not affect destination
            src.KeypadCode = 11111;
            src.Vpns.Clear();
            Assert.Equal(42019, dst.KeypadCode);
            Assert.Equal(3, dst.Vpns.Count);

            // Self-copy keeps VPNs intact; null throws
            dst.CopyFrom(dst);
            Assert.Equal(3, dst.Vpns.Count);
            Assert.Throws<System.ArgumentNullException>(() => dst.CopyFrom(null));
        }

        [Fact]
        public void Elevator_camera_does_not_alter_original_default_cameras()
        {
            Assert.Equal(27, CameraTable.Defaults().Count);
            AnchorSpec cam = CameraTable.ElevatorCamera(BuildingState.ElevatorFloorY(3), 3);
            Assert.Equal(CameraTable.ElevatorCameraName, cam.Name);
            Assert.Equal(CameraTable.PageFloors, cam.Page);
            Assert.Equal(3, cam.Floor);
        }

        [Fact]
        public void West_shaft_reservation_keeps_hall_8_camera_clear_of_elevator_indicator()
        {
            var layout = new BuildingMapLayout(334f, 520f);
            List<AnchorSpec> defaults = CameraTable.Defaults();
            List<MapCameraIcon> icons = layout.CameraIcons(defaults);
            layout.ReserveWestShaft(icons);
            float shaftRight = BuildingMapLayout.LabelWidth + BuildingMapLayout.ElevatorShaftStrip;
            foreach (MapCameraIcon ic in icons)
                Assert.True(ic.U - BuildingMapLayout.IconFootprint * 0.5f >= shaftRight - 0.01f,
                    "camera " + defaults[ic.Camera].Name + " overlaps the elevator shaft strip");
            for (int i = 0; i < icons.Count; i++)
                for (int j = i + 1; j < icons.Count; j++)
                    if (System.Math.Abs(icons[i].V - icons[j].V) < BuildingMapLayout.IconFootprint)
                        Assert.True(System.Math.Abs(icons[i].U - icons[j].U) >= BuildingMapLayout.IconFootprint - 0.01f);
        }

        [Fact]
        public void Anomalies_skip_and_void_targets_disabled_in_the_scene()
        {
            AnomalyCatalog cat = AnomalyCatalog.Default();
            var settings = new AnomalySettings { Variant = OperatorVariant.Anomalies, Difficulty = AnomalyDifficulty.Normal };
            var run = new AnomalyRun(settings, cat, 42);
            var events = new List<AnomalyEvent>();

            // Force coffeeTable active, then disable it (as WTTG2+ Christmas event does) -> run voids it
            bool coffeeActive = true;
            var w = new AnomalyWorld { Now = 100, TargetActive = k => k != "apartment.coffeetable" || coffeeActive };
            AnomalyInfo spawned = run.Force(AnomalyType.Missing, 0, "apartment.coffeetable", "", 1, 100, events);
            Assert.NotNull(spawned);
            events.Clear();
            run.Ack(spawned.Id, AckKind.Rendered, 101, events);

            coffeeActive = false;
            w.Now = 102;
            events.Clear();
            run.Tick(w, events);
            Assert.Contains(events, e => !e.IsSpawn && e.ClearId == spawned.Id && e.Cause == ClearCause.Void);
        }

        [Fact]
        public void Anomaly_scheduler_skips_inactive_targets()
        {
            var cams = new List<AnchorSpec> { CameraTable.Defaults()[0] };
            var targets = new List<AnomalyTarget>
            {
                new AnomalyTarget("apartment.coffeetable", TargetKind.Prop, "apartment", "path/coffee", 1.1f, false, 0f, 40f, 0f, cams[0].Name),
                new AnomalyTarget("apartment.couch", TargetKind.Prop, "apartment", "path/couch", 3.1f, false, 1f, 40f, 0f, cams[0].Name),
            };
            var cat = new AnomalyCatalog(targets, cams);
            var scheduler = new AnomalyScheduler(PresetRules.For(AnomalyDifficulty.Normal), cat, 7);
            var active = new List<ActiveAnomaly>();

            // Only couch is active (coffeeTable and camera fault are inactive) -> Pick always chooses couch
            var w = new AnomalyWorld { Now = 500, TargetActive = k => k == "apartment.couch" };
            for (int i = 0; i < 20; i++)
            {
                AnomalyInfo picked = scheduler.Pick(w, active, (uint)(i + 1), true);
                Assert.NotNull(picked);
                Assert.Equal("apartment.couch", picked.Target);
            }

            // No target active -> Pick returns null
            w.TargetActive = k => false;
            Assert.Null(scheduler.Pick(w, active, 99, true));
        }

        [Fact]
        public void Protocol_1_17_is_required_only_for_guard_mode_on_wttg2plus()
        {
            Assert.Equal(17, ProtocolInfo.RequiredGuestMinor(ModeId.Guard, false, true));
            Assert.Equal(17, ProtocolInfo.RequiredGuestMinor(ModeId.Guard, true, true));
            Assert.Equal(8, ProtocolInfo.RequiredGuestMinor(ModeId.Guard, false, false));
            Assert.Equal(8, ProtocolInfo.RequiredGuestMinor(ModeId.Guard, true, false));
            Assert.Equal(15, ProtocolInfo.RequiredGuestMinor(ModeId.Operator, false, true));
            Assert.Equal(15, ProtocolInfo.RequiredGuestMinor(ModeId.Operator, true, true));
            Assert.Equal(16, ProtocolInfo.RequiredGuestMinor(ModeId.Director, false, true));

            var plusGuard = new HostHandshakeContext { GameBuildId = "b", PasswordHash = "", Mode = ModeId.Guard, Plus = true };
            Assert.Equal(RejectReason.ProtocolMismatch, Handshake.Evaluate(new HelloMsg { GameBuildId = "b", Mode = ModeId.Guard, ProtoMinor = 16 }, plusGuard).Reject);
            Assert.True(Handshake.Evaluate(new HelloMsg { GameBuildId = "b", Mode = ModeId.Guard, ProtoMinor = 17 }, plusGuard).Accepted);

            // Welcome carries HostProtoMinor (1.17+) and reads 0 from a 1.16 Welcome
            WelcomeMsg back = RoundTrip(new WelcomeMsg { HostName = "h", Mode = ModeId.Guard, HostProtoMinor = 17 });
            Assert.Equal(17, back.HostProtoMinor);
            byte[] full = Codec.Encode(new WelcomeMsg { HostName = "h", Mode = ModeId.Guard, HostProtoMinor = 17 });
            byte[] v16 = new byte[full.Length - 2];
            System.Array.Copy(full, v16, v16.Length);
            MsgType t;
            var from16 = (WelcomeMsg)Codec.Decode(v16, out t);
            Assert.Equal(0, from16.HostProtoMinor);
        }
    }
}
