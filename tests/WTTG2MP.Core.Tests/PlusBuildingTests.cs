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
            Assert.Contains("keypad locked (code set)", decoded.State.Summary());
            Assert.DoesNotContain("42019", decoded.State.Summary());
            Assert.Contains("tarot 3 pulled", decoded.State.Summary());

            // Tarot counts above 10 (up to MaxTarotCards), MaxSulphur, KeypadGrace and KeypadCode = -1 round-trip cleanly
            BuildingState thirty = SampleBuilding();
            thirty.TarotCardsPulled = 30;
            thirty.SulphurCount = (byte)BuildingState.MaxSulphur;
            thirty.KeypadLocked = false;
            thirty.KeypadGrace = true;
            thirty.KeypadCode = -1;
            BuildingState thirtyDecoded = RoundTrip(new BuildingStateMsg { State = thirty }).State;
            Assert.Equal(30, thirtyDecoded.TarotCardsPulled);
            Assert.Equal(BuildingState.MaxSulphur, thirtyDecoded.SulphurCount);
            Assert.False(thirtyDecoded.KeypadLocked);
            Assert.True(thirtyDecoded.KeypadGrace);
            Assert.True(thirtyDecoded.KeypadProtected);
            Assert.Equal(-1, thirtyDecoded.KeypadCode);
            Assert.Contains("keypad grace (hidden)", thirtyDecoded.Summary());

            // Newer FormatVersion keeping the v1 prefix (including fixed VPN entries) with appended trailing bytes is accepted
            byte[] encoded = Codec.Encode(new BuildingStateMsg { Full = true, State = orig });
            byte[] newer = new byte[encoded.Length + 4];
            System.Array.Copy(encoded, newer, encoded.Length);
            newer[2] = (byte)(BuildingState.FormatVersion + 1); // byte 0 = MsgType, byte 1 = Full, byte 2 = FormatVersion
            newer[encoded.Length] = 0x11;
            newer[encoded.Length + 1] = 0x22;
            newer[encoded.Length + 2] = 0x33;
            newer[encoded.Length + 3] = 0x44;
            MsgType newerType;
            var newerDecoded = (BuildingStateMsg)Codec.Decode(newer, out newerType);
            Assert.Equal(MsgType.BuildingState, newerType);
            Assert.True(newerDecoded.Full);
            Assert.True(orig.SameAs(newerDecoded.State));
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

            BuildingState badNegCode = SampleBuilding();
            badNegCode.KeypadCode = -2;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badNegCode }), out t));

            BuildingState badSwitch = SampleBuilding();
            badSwitch.RouterSwitch = 5;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badSwitch }), out t));

            BuildingState badTarot = SampleBuilding();
            badTarot.TarotCardsPulled = (byte)(BuildingState.MaxTarotCards + 1);
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badTarot }), out t));

            BuildingState badSulphur = SampleBuilding();
            badSulphur.SulphurCount = (byte)(BuildingState.MaxSulphur + 1);
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badSulphur }), out t));

            BuildingState badY = SampleBuilding();
            badY.ElevatorY = float.NaN;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = badY }), out t));

            BuildingState highY = SampleBuilding();
            highY.ElevatorY = 201f;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = highY }), out t));

            BuildingState lowY = SampleBuilding();
            lowY.ElevatorY = -201f;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = lowY }), out t));

            BuildingState nanDoorAngle = SampleBuilding();
            nanDoorAngle.ElevatorDoorAngle = float.NaN;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = nanDoorAngle }), out t));

            BuildingState infDoorAngle = SampleBuilding();
            infDoorAngle.ElevatorDoorAngle = float.PositiveInfinity;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = infDoorAngle }), out t));

            // Non-finite ElevatorY / ElevatorDoorAngle are rejected even when ElevatorPresent is false
            BuildingState noElevNanY = SampleBuilding();
            noElevNanY.ElevatorPresent = false;
            noElevNanY.ElevatorY = float.NaN;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = noElevNanY }), out t));

            BuildingState noElevInfY = SampleBuilding();
            noElevInfY.ElevatorPresent = false;
            noElevInfY.ElevatorY = float.PositiveInfinity;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = noElevInfY }), out t));

            BuildingState noElevNanAngle = SampleBuilding();
            noElevNanAngle.ElevatorPresent = false;
            noElevNanAngle.ElevatorDoorAngle = float.NaN;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = noElevNanAngle }), out t));

            BuildingState noElevInfAngle = SampleBuilding();
            noElevInfAngle.ElevatorPresent = false;
            noElevInfAngle.ElevatorDoorAngle = float.NegativeInfinity;
            Assert.Throws<ProtocolException>(() => Codec.Decode(Codec.Encode(new BuildingStateMsg { State = noElevInfAngle }), out t));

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
            b.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(1f, 40f, -2f), Rot = new Vec3(0f, 92f, 0f) };
            Assert.True(a.DiscreteSameAs(b)); // within SameVpnAngle (5 deg)

            b = a.Clone();
            b.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(1f, 40f, -2f), Rot = new Vec3(0f, 100f, 0f) };
            Assert.False(a.DiscreteSameAs(b));

            // Wrapped Euler angles (e.g. 359 deg vs 1 deg) count as the same rotation
            Assert.True(BuildingState.NearVpnAngle(new Vec3(0f, 359f, 0f), new Vec3(0f, 1f, 0f)));
            Assert.True(BuildingState.NearVpnAngle(new Vec3(0f, 1f, 0f), new Vec3(0f, 359f, 0f)));
            Assert.True(BuildingState.NearVpnAngle(new Vec3(-179f, 0f, 360f), new Vec3(179f, 720f, 0f)));
            Assert.False(BuildingState.NearVpnAngle(new Vec3(0f, 355f, 0f), new Vec3(0f, 2f, 0f)));
            BuildingState wrapA = SampleBuilding();
            wrapA.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(1f, 40f, -2f), Rot = new Vec3(0f, 359f, 0f) };
            BuildingState wrapB = wrapA.Clone();
            wrapB.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Placed, Pos = new Vec3(1f, 40f, -2f), Rot = new Vec3(0f, 1f, 0f) };
            Assert.True(wrapA.DiscreteSameAs(wrapB));

            // KeypadGrace change is detected as a discrete diff
            b = a.Clone();
            b.KeypadGrace = !a.KeypadGrace;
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

        static RequestContext GuardCtxAt(Vec3 head, Vec3 target)
        {
            RequestContext c = GuardCtx(head);
            c.HasTargetPos = true;
            c.TargetPos = target;
            return c;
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
            RequestContext atHallway = GuardCtxAt(hallway, hallway);

            // Call elevator from hallway
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, atHallway, 1, g, b).Accepted);
            Assert.Equal(RequestReason.AlreadyDone, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 8 }, obs, atHallway, 1, g, b).Reason);
            Assert.Equal(RequestReason.UnknownTarget, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 4 }, obs, atHallway, 1, g, b).Reason);

            // Calling or riding the elevator while the hacker is inside is refused (R162: guard never pulls the hacker)
            b.ElevatorRider = ElevatorRider.Host;
            RequestVerdict hostInCab = v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, atHallway, 1, g, b);
            Assert.Equal(RequestReason.Busy, hostInCab.Reason);
            Assert.Contains("elevator", hostInCab.Detail);
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(cabin), 1, g, b).Reason);
            b.ElevatorRider = ElevatorRider.Both;
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, atHallway, 1, g, b).Reason);
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(cabin), 1, g, b).Reason);
            b.ElevatorRider = ElevatorRider.Guest;
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, atHallway, 1, g, b).Accepted);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(cabin), 1, g, b).Accepted);
            b.ElevatorRider = ElevatorRider.None;

            // Ride requires standing inside cabin and a known guard head
            Assert.Equal(RequestReason.TooFar, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(hallway), 1, g, b).Reason);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(cabin), 1, g, b).Accepted);
            RequestContext noHead = GuardCtx(cabin);
            noHead.HasGuardHead = false;
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, noHead, 1, g, b).Reason);

            b.ElevatorMoving = true;
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, atHallway, 1, g, b).Reason);
            b.ElevatorMoving = false;
            b.ElevatorInteractive = false;
            Assert.Equal(RequestReason.Disabled, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 }, obs, atHallway, 1, g, b).Reason);
            Assert.Equal(RequestReason.Disabled, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(cabin), 1, g, b).Reason);

            // Keypad lock requires closed main door and matching code; allowed during post-code-change grace while physically unlocked
            b.KeypadGrace = true;
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.KeypadLock, Light = 54321 }, obs, atHallway, 1, g, b).Accepted);
            b.KeypadGrace = false;
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.KeypadLock, Light = 54321 }, obs, atHallway, 1, g, b).Accepted);
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.KeypadLock, Light = 11111 }, obs, atHallway, 1, g, b).Reason);
            Assert.Equal(RequestReason.DoorOpen, v.Validate(new RequestMsg { Action = RemoteAction.KeypadLock, Light = 54321 }, ObsWithMainDoor(true), atHallway, 1, g, b).Reason);
            // Light == -1 must never match an unset/blanked KeypadCode == -1
            b.KeypadCode = -1;
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.KeypadLock, Light = -1 }, obs, atHallway, 1, g, b).Reason);
            b.KeypadCode = 54321;
            b.KeypadLocked = true;
            Assert.Equal(RequestReason.AlreadyDone, v.Validate(new RequestMsg { Action = RemoteAction.KeypadLock, Light = 54321 }, obs, atHallway, 1, g, b).Reason);
        }

        [Fact]
        public void Guard_router_and_remote_vpn_requests_are_validated()
        {
            var v = new RequestValidator();
            var g = new GuardWorldState();
            g.Sensors.Add(new GuardSensor { Slot = 0, Where = SensorWhere.Home });
            var b = new BuildingState { RouterOwned = true, RouterActive = false };
            b.Vpns.Add(new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Home, Pos = new Vec3(0.5f, 40f, 0f) });
            b.Vpns.Add(new VpnInfo { Slot = 1, Level = 1, Where = VpnWhere.Home, Pos = new Vec3(0.5f, 40f, 0f) });
            b.Vpns.Add(new VpnInfo { Slot = 2, Level = 2, Where = VpnWhere.Hacker });
            b.Vpns.Add(new VpnInfo { Slot = 3, Level = 2, Where = VpnWhere.Absent, Pos = new Vec3(0.5f, 40f, 0f) });
            MirrorObservation obs = ObsWithMainDoor(false);
            Vec3 pos = new Vec3(0f, 40f, 0f);
            RequestContext atPos = GuardCtxAt(pos, pos);

            // Router toggle works while off; restart needs router active
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.RouterToggle }, obs, atPos, 1, g, b).Accepted);
            Assert.Equal(RequestReason.AlreadyDone, v.Validate(new RequestMsg { Action = RemoteAction.RouterRestart }, obs, atPos, 1, g, b).Reason);
            b.RouterActive = true;
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.RouterRestart }, obs, atPos, 1, g, b).Accepted);
            b.RouterLocked = true;
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.RouterToggle }, obs, atPos, 1, g, b).Reason);
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.RouterRestart }, obs, atPos, 1, g, b).Reason);

            // VPN take, place and return; cannot carry both a sensor and a VPN or two VPNs
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 0 }, obs, GuardCtx(pos), 1, g, b).Accepted);
            Assert.Equal(RequestReason.Taken, v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 2 }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.Equal(RequestReason.UnknownTarget, v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 3 }, obs, GuardCtx(pos), 1, g, b).Reason);

            // Carrying a sensor refuses VpnTake
            g.Sensors[0] = new GuardSensor { Slot = 0, Where = SensorWhere.Guard };
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 0 }, obs, GuardCtx(pos), 1, g, b).Reason);
            g.Sensors[0] = new GuardSensor { Slot = 0, Where = SensorWhere.Home };

            b.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Guard };
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 1 }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.Equal(RequestReason.Busy, v.Validate(new RequestMsg { Action = RemoteAction.SensorTake, Light = 0 }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 0, Pos = new Vec3(1f, 40f, 0f) }, obs, GuardCtx(pos), 1, g, b).Accepted);
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 0, Pos = new Vec3(float.NaN, 40f, 0f) }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.Equal(RequestReason.TooFar, v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 0, Pos = new Vec3(10f, 40f, 0f) }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.Equal(RequestReason.Taken, v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 2, Pos = new Vec3(1f, 40f, 0f) }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.Equal(RequestReason.Taken, v.Validate(new RequestMsg { Action = RemoteAction.VpnReturn, Light = 2 }, obs, GuardCtx(pos), 1, g, b).Reason);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.VpnReturn, Light = 0 }, obs, GuardCtx(pos), 1, g, b).Accepted);
            // VpnPlace does not use PLAYER_LOCATION (placement is validated against VPNVolume bounds on the host)
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 0, Pos = new Vec3(1f, 40f, 0f), Location = 16 }, obs, GuardCtx(pos), 1, g, b).Accepted);
        }

        [Fact]
        public void Guard_router_requests_have_short_cooldown_without_affecting_other_guard_actions()
        {
            var v = new RequestValidator();
            var g = new GuardWorldState();
            var b = new BuildingState { RouterOwned = true, RouterActive = true };
            MirrorObservation obs = ObsWithMainDoor(false);
            obs.Actual.PowerOn = true;
            obs.Actual.Lights[0] = true;
            Vec3 pos = new Vec3(0f, 40f, 0f);
            RequestContext atPos = GuardCtxAt(pos, pos);

            Assert.Equal(0.5, v.CooldownOf(RemoteAction.RouterToggle));
            Assert.Equal(0.5, v.CooldownOf(RemoteAction.RouterRestart));

            // RouterToggle cooldown (0.5 s) blocks rapid repeats without blocking RouterRestart
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.RouterToggle }, obs, atPos, 10.0, g, b).Accepted);
            v.Commit(RemoteAction.RouterToggle, 10.0);
            RequestVerdict cdMid = v.Validate(new RequestMsg { Action = RemoteAction.RouterToggle }, obs, atPos, 10.2, g, b);
            Assert.Equal(RequestReason.Cooldown, cdMid.Reason);
            Assert.Equal("0.3 s", cdMid.Detail);
            // Sub-tenth remainders round up to tenths and never display "0.0 s"
            RequestVerdict cdTail = v.Validate(new RequestMsg { Action = RemoteAction.RouterToggle }, obs, atPos, 10.49, g, b);
            Assert.Equal(RequestReason.Cooldown, cdTail.Reason);
            Assert.Equal("0.1 s", cdTail.Detail);
            RequestVerdict cdTiny = v.Validate(new RequestMsg { Action = RemoteAction.RouterToggle }, obs, atPos, 10.4999, g, b);
            Assert.Equal(RequestReason.Cooldown, cdTiny.Reason);
            Assert.Equal("0.1 s", cdTiny.Detail);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.RouterRestart }, obs, atPos, 10.2, g, b).Accepted);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.RouterToggle }, obs, atPos, 10.5, g, b).Accepted);

            // RouterRestart cooldown (0.5 s) blocks rapid repeats
            v.Commit(RemoteAction.RouterRestart, 10.2);
            Assert.Equal(RequestReason.Cooldown, v.Validate(new RequestMsg { Action = RemoteAction.RouterRestart }, obs, atPos, 10.4, g, b).Reason);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.RouterRestart }, obs, atPos, 10.7, g, b).Accepted);

            // Other guard actions (like ToggleLight) remain cooldown-free in guard mode even if committed
            v.Commit(RemoteAction.ToggleLight, 10.0);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.ToggleLight, Light = 0 }, obs, atPos, 10.1, g, b).Accepted);
        }

        [Fact]
        public void Guard_building_actions_need_the_guard_within_reach()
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
                RouterOwned = true,
                RouterActive = true,
                KeypadOwned = true,
                KeypadCode = 54321,
            };
            b.Vpns.Add(new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Home, Pos = new Vec3(10f, 40f, 0f) });
            MirrorObservation obs = ObsWithMainDoor(false);
            Vec3 head = new Vec3(0f, 40f, 0f);

            RequestContext near = GuardCtxAt(head, new Vec3(1f, 40f, 0f));
            RequestContext far = GuardCtxAt(head, new Vec3(20f, 40f, 0f));

            foreach (RequestMsg r in new[]
            {
                new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 },
                new RequestMsg { Action = RemoteAction.KeypadLock, Light = 54321 },
                new RequestMsg { Action = RemoteAction.RouterToggle },
                new RequestMsg { Action = RemoteAction.RouterRestart },
            })
            {
                Assert.True(v.Validate(r, obs, near, 1, g, b).Accepted);
                Assert.Equal(RequestReason.TooFar, v.Validate(r, obs, far, 1, g, b).Reason);
                // Missing target position fails closed instead of skipping the reach check
                Assert.Equal(RequestReason.UnknownTarget, v.Validate(r, obs, GuardCtx(head), 1, g, b).Reason);
            }

            // the remote VPN's own position decides
            Assert.Equal(RequestReason.TooFar, v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 0 }, obs, GuardCtx(head), 1, g, b).Reason);
            Assert.True(v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 0 }, obs, GuardCtx(new Vec3(9f, 40f, 0f)), 1, g, b).Accepted);
        }

        [Fact]
        public void Guard_reach_and_placement_reject_non_finite_coordinates()
        {
            var v = new RequestValidator();
            var g = new GuardWorldState();
            g.Sensors.Add(new GuardSensor { Slot = 0, Where = SensorWhere.Guard });
            var b = new BuildingState
            {
                ElevatorPresent = true,
                ElevatorInteractive = true,
                ElevatorFloor = 8,
                ElevatorTargetFloor = 8,
                ElevatorY = BuildingState.ElevatorFloorY(8),
                RouterOwned = true,
                RouterActive = true,
                KeypadOwned = true,
                KeypadCode = 54321,
            };
            b.Vpns.Add(new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Guard });
            b.Vpns.Add(new VpnInfo { Slot = 1, Level = 1, Where = VpnWhere.Home, Pos = new Vec3(float.NaN, 40f, 0f) });
            MirrorObservation obs = ObsWithMainDoor(false);
            Vec3 ok = new Vec3(0f, 40f, 0f);
            Vec3 nan = new Vec3(float.NaN, 40f, 0f);
            Vec3 inf = new Vec3(0f, float.PositiveInfinity, 0f);

            foreach (RequestMsg r in new[]
            {
                new RequestMsg { Action = RemoteAction.ElevatorCall, Light = 1 },
                new RequestMsg { Action = RemoteAction.KeypadLock, Light = 54321 },
                new RequestMsg { Action = RemoteAction.RouterToggle },
                new RequestMsg { Action = RemoteAction.RouterRestart },
            })
            {
                Assert.Equal(RequestReason.Failed, v.Validate(r, obs, GuardCtxAt(nan, ok), 1, g, b).Reason);
                Assert.Equal(RequestReason.Failed, v.Validate(r, obs, GuardCtxAt(inf, ok), 1, g, b).Reason);
                Assert.Equal(RequestReason.Failed, v.Validate(r, obs, GuardCtxAt(ok, nan), 1, g, b).Reason);
                Assert.Equal(RequestReason.Failed, v.Validate(r, obs, GuardCtxAt(ok, inf), 1, g, b).Reason);
            }

            // ElevatorRide with non-finite guard head
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(nan), 1, g, b).Reason);
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.ElevatorRide, Light = 1 }, obs, GuardCtx(inf), 1, g, b).Reason);

            // SensorPlace and VpnPlace reject non-finite guard head (previously NaN distance passed dist > SensorReach)
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.SensorPlace, Light = 0, Pos = ok }, obs, GuardCtx(nan), 1, g, b).Reason);
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.SensorPlace, Light = 0, Pos = ok }, obs, GuardCtx(inf), 1, g, b).Reason);
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 0, Pos = ok }, obs, GuardCtx(nan), 1, g, b).Reason);
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.VpnPlace, Light = 0, Pos = ok }, obs, GuardCtx(inf), 1, g, b).Reason);

            // VpnTake rejects non-finite guard head or non-finite VPN position
            g.Sensors[0] = new GuardSensor { Slot = 0, Where = SensorWhere.Home };
            b.Vpns[0] = new VpnInfo { Slot = 0, Level = 1, Where = VpnWhere.Home, Pos = ok };
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 0 }, obs, GuardCtx(nan), 1, g, b).Reason);
            Assert.Equal(RequestReason.Failed, v.Validate(new RequestMsg { Action = RemoteAction.VpnTake, Light = 1 }, obs, GuardCtx(ok), 1, g, b).Reason);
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
        public void Hacker_feed_reports_a_router_already_jammed_in_the_first_state()
        {
            var feed = new HackerFeed();
            feed.OnBuilding(new BuildingState { RouterOwned = true, RouterJammed = true });
            Assert.Single(feed.Lines);
            Assert.True(feed.Lines[0].Alert);
            Assert.Equal("The router is jammed!", feed.Lines[0].Text);

            var quiet = new HackerFeed();
            quiet.OnBuilding(new BuildingState { RouterOwned = true });
            Assert.Empty(quiet.Lines);
        }

        [Fact]
        public void Hacker_feed_reports_initial_keypad_code_change_unlock_gear_and_resets()
        {
            // Initial state with KeypadOwned and a valid code announces the active code right away
            var feed = new HackerFeed();
            var b = new BuildingState { KeypadOwned = true, KeypadCode = 12345, KeypadLocked = true };
            feed.OnBuilding(b);
            Assert.Single(feed.Lines);
            Assert.Equal("Keypad active (code 12345)", feed.Lines[0].Text);

            // Code change while owned
            b.KeypadCode = 54321;
            feed.OnBuilding(b);
            Assert.Contains(feed.Lines, l => l.Text == "Keypad code changed: 54321");

            // Blanking the code to -1 does not emit a code change line
            int countBeforeBlank = feed.Lines.Count;
            b.KeypadCode = -1;
            feed.OnBuilding(b);
            Assert.Equal(countBeforeBlank, feed.Lines.Count);

            // Unlock
            b.KeypadLocked = false;
            feed.OnBuilding(b);
            Assert.Contains(feed.Lines, l => l.Text == "Keypad unlocked");

            // SecCamOwned and StrongFlashlightOwned
            b.SecCamOwned = true;
            b.StrongFlashlightOwned = true;
            feed.OnBuilding(b);
            Assert.Contains(feed.Lines, l => l.Text == "Hallway security camera installed");
            Assert.Contains(feed.Lines, l => l.Text == "Strong flashlight unlocked");

            // Reset drops lines and baseline so the next OnBuilding acts as a fresh initial state
            feed.Reset();
            Assert.Empty(feed.Lines);
            var fresh = new BuildingState { KeypadOwned = true, KeypadCode = -1 };
            feed.OnBuilding(fresh);
            Assert.Empty(feed.Lines);

            feed.Reset();
            fresh.KeypadCode = 777;
            feed.OnBuilding(fresh);
            Assert.Single(feed.Lines);
            Assert.Equal("Keypad active (code 00777)", feed.Lines[0].Text);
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
        public void West_shaft_reservation_keeps_non_overlapping_neighbour_and_shrinks_crowded_rows()
        {
            // Adjacent-row neighbour that stays clear of shifted icons must not be shoved right
            var layout = new BuildingMapLayout(334f, 520f);
            float minU = BuildingMapLayout.LabelWidth + BuildingMapLayout.ElevatorShaftStrip + BuildingMapLayout.IconFootprint * 0.5f;
            var icons = new List<MapCameraIcon>
            {
                new MapCameraIcon { Camera = 0, U = 35f, V = 100f },
                new MapCameraIcon { Camera = 1, U = 53f, V = 100f },
                new MapCameraIcon { Camera = 2, U = 60f, V = 120f }, // |120 - 100| >= 18: does not overlap cameras 0/1
                new MapCameraIcon { Camera = 3, U = 78f, V = 110f }, // overlaps both rows vertically
            };
            layout.ReserveWestShaft(icons);
            Assert.True(icons[0].U >= minU - 0.01f);
            Assert.True(System.Math.Abs(icons[2].U - 60f) < 0.01f, "non-overlapping neighbour moved to " + icons[2].U);
            for (int i = 0; i < icons.Count; i++)
                for (int j = i + 1; j < icons.Count; j++)
                    if (System.Math.Abs(icons[i].V - icons[j].V) < BuildingMapLayout.IconFootprint)
                        Assert.True(System.Math.Abs(icons[i].U - icons[j].U) >= BuildingMapLayout.IconFootprint - 0.01f);

            // Crowded row whose normal footprint exceeds available width shrinks its step instead of stacking at maxU
            var narrow = new BuildingMapLayout(120f, 520f); // left = 55, right = 111, available = 56
            float left = BuildingMapLayout.LabelWidth + BuildingMapLayout.ElevatorShaftStrip + BuildingMapLayout.IconFootprint * 0.5f;
            float right = 120f - BuildingMapLayout.IconFootprint * 0.5f;
            var crowded = new List<MapCameraIcon>
            {
                new MapCameraIcon { Camera = 0, U = 40f, V = 100f },
                new MapCameraIcon { Camera = 1, U = 58f, V = 100f },
                new MapCameraIcon { Camera = 2, U = 76f, V = 100f },
                new MapCameraIcon { Camera = 3, U = 94f, V = 100f },
                new MapCameraIcon { Camera = 4, U = 110f, V = 100f },
            };
            narrow.ReserveWestShaft(crowded);
            float expectedStep = (right - left) / 4f; // 14
            for (int i = 0; i < crowded.Count; i++)
            {
                Assert.InRange(crowded[i].U, left - 0.01f, right + 0.01f);
                if (i > 0) Assert.True(crowded[i].U - crowded[i - 1].U >= expectedStep - 0.01f,
                    "crowded icons stacked: " + crowded[i - 1].U + " vs " + crowded[i].U);
            }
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

        [Fact]
        public void HostSession_tracks_guest_proto_minor_and_resets_when_guest_leaves()
        {
            var net = new MemoryNetwork();
            var clock = new ManualClock { Now = 100 };
            var cfg = new SessionConfig
            {
                PlayerName = "Host",
                ModVersion = "0.15.2",
                GameBuildId = "b1",
                Mode = ModeId.Operator,
                Game = new GameCapabilities { Plus = true },
            };
            var host = new HostSession(new MemoryTransport(net), cfg, clock.Get);
            host.Start(26950);
            Assert.Equal(0, host.GuestProtoMinor);

            // 1.16 guest joins -> GuestProtoMinor == 16, then leaves with Bye -> resets to 0
            var c16 = new MemoryTransport(net);
            int conn16 = c16.Connect("127.0.0.1", 26950);
            c16.Poll(16);
            host.Tick();
            c16.Send(conn16, Codec.Encode(new HelloMsg
            {
                ProtoMajor = ProtocolInfo.ProtoMajor,
                ProtoMinor = 16,
                ModVersion = "0.15.1",
                GameBuildId = "b1",
                PlayerName = "OldGuest",
                Mode = ModeId.Operator,
            }));
            host.Tick();
            Assert.Equal(HostState.GuestConnected, host.State);
            Assert.Equal(16, host.GuestProtoMinor);

            c16.Send(conn16, Codec.Encode(new ByeMsg { Reason = "done" }));
            host.Tick();
            Assert.Equal(HostState.Listening, host.State);
            Assert.Equal(0, host.GuestProtoMinor);

            // 1.17 guest joins -> GuestProtoMinor == 17, disconnects, resumes within the window -> updated from new Hello
            bool joinedAsResume = false;
            host.GuestJoined += r => joinedAsResume = r;
            var c17 = new MemoryTransport(net);
            int conn17 = c17.Connect("127.0.0.1", 26950);
            c17.Poll(16);
            host.Tick();
            c17.Send(conn17, Codec.Encode(new HelloMsg
            {
                ProtoMajor = ProtocolInfo.ProtoMajor,
                ProtoMinor = 17,
                ModVersion = "0.15.2",
                GameBuildId = "b1",
                PlayerName = "NewGuest",
                Mode = ModeId.Operator,
            }));
            host.Tick();
            Assert.Equal(HostState.GuestConnected, host.State);
            Assert.False(joinedAsResume);
            Assert.Equal(17, host.GuestProtoMinor);
            string resumeToken = host.Slot.Token;
            Assert.False(string.IsNullOrEmpty(resumeToken));

            c17.Disconnect(conn17, "dropped");
            host.Tick();
            Assert.Equal(HostState.GuestLost, host.State);

            clock.Now += 1;
            var cResumed = new MemoryTransport(net);
            int connResumed = cResumed.Connect("127.0.0.1", 26950);
            cResumed.Poll(16);
            host.Tick();
            cResumed.Send(connResumed, Codec.Encode(new HelloMsg
            {
                ProtoMajor = ProtocolInfo.ProtoMajor,
                ProtoMinor = 16,
                ModVersion = "0.15.1",
                GameBuildId = "b1",
                PlayerName = "NewGuest",
                Mode = ModeId.Operator,
                ResumeToken = resumeToken,
            }));
            host.Tick();
            Assert.Equal(HostState.GuestConnected, host.State);
            Assert.True(joinedAsResume);
            Assert.Equal(16, host.GuestProtoMinor);

            // Disconnect again and let the resume window expire -> resets to 0
            cResumed.Disconnect(connResumed, "dropped again");
            host.Tick();
            Assert.Equal(HostState.GuestLost, host.State);
            clock.Now += host.Slot.Window + 1;
            host.Tick();
            Assert.Equal(HostState.Listening, host.State);
            Assert.Equal(0, host.GuestProtoMinor);

            // Host Stop also resets GuestProtoMinor
            var c17b = new MemoryTransport(net);
            int conn17b = c17b.Connect("127.0.0.1", 26950);
            c17b.Poll(16);
            host.Tick();
            c17b.Send(conn17b, Codec.Encode(new HelloMsg
            {
                ProtoMajor = ProtocolInfo.ProtoMajor,
                ProtoMinor = 17,
                ModVersion = "0.15.2",
                GameBuildId = "b1",
                PlayerName = "NewGuest2",
                Mode = ModeId.Operator,
            }));
            host.Tick();
            Assert.Equal(17, host.GuestProtoMinor);
            host.Stop("closing");
            Assert.Equal(0, host.GuestProtoMinor);
        }
    }
}
