using UnityEngine;
using WTTG2MP.Core.Interp;

namespace WTTG2MP.Game.Avatar
{
    /// <summary>
    /// What shows the other player: the game-model body (<see cref="PlayerModel"/>) or, when no model can be built, the
    /// primitive ghost of M1 (<see cref="GhostAvatar"/>).
    /// </summary>
    internal interface IAvatarView
    {
        GameObject Root { get; }
        /// <summary>"model" or "ghost", for the log and the smoke.</summary>
        string Kind { get; }
        bool Visible { get; }
        Vector3 HeadPosition { get; }
        void SetName(string playerName);
        void SetVisible(bool visible);
        void Apply(PoseSample pose);

        /// <summary>Hides the name tag (on security camera pictures a CCTV picture has no name tags; decisions R86).</summary>
        void SetLabelHidden(bool hidden);

        /// <summary>
        /// WTTG2+ P1 (R161): switches this avatar's flashlight beam between standard and Strong Flashlight output.
        /// When the hacker buys the Strong Flashlight, the guard's avatar on the host (and the hacker's avatar on the
        /// guest) gets the strong beam.
        /// </summary>
        void SetStrongTorch(bool strong);

        /// <summary>
        /// The face's box (centre, rotation, half sizes in metres) for the security cameras' privacy blur; false while
        /// nothing is shown.
        /// </summary>
        bool FaceBox(out Vector3 center, out Quaternion rotation, out Vector3 half);
    }

    /// <summary>Shared spotlight parameters for an avatar's flashlight (<see cref="GhostAvatar"/> and <see cref="PlayerModel"/>).</summary>
    internal static class AvatarTorch
    {
        public const float SpotAngle = 55f;
        public const float NormalRange = 12f;
        public const float NormalIntensity = 1.2f;
        public const float StrongRange = 30f;
        public const float StrongIntensity = 1.8f;
    }
}
