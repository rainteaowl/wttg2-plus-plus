using System.IO;
using WTTG2MP.Core.State;

namespace WTTG2MP.Core.Protocol
{
    /// <summary>
    /// Host -> guest (WTTG2+ P2, protocol 1.18): lifecycle states and countdown timers of WTTG2+ enemies. Sent in full after
    /// Ready/resume, immediately on phase or step changes, and at most once per second while timers tick.
    /// </summary>
    public sealed class EnemyStatesMsg : IMessage
    {
        public bool Full;
        public EnemyStates State = new EnemyStates();

        public MsgType Type { get { return MsgType.EnemyStates; } }

        public void Write(BinaryWriter w)
        {
            w.Write(Full);
            State.Write(w);
        }

        public void Read(BinaryReader r)
        {
            Full = r.ReadBoolean();
            State = new EnemyStates();
            State.Read(r);
        }
    }
}
