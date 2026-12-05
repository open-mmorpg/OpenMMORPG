using System.Collections.Generic;
using LiteNetLib.Utils;
using LiteNetLibManager;
using MultiplayerARPG;
using MultiplayerARPG.Tests;
using NUnit.Framework;
using UnityEngine;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// A client draws another player's entity a little behind the newest server state, between
    /// the states it has buffered. Here one runs along x at 5 m/s, a state every 50 ms tick.
    /// </summary>
    [Category(TestCategories.Harnessed)]
    public class RemoteSnapshotInterpolationTests
    {
        private const MovementState Idle = MovementState.IsGrounded;
        private const MovementState Run = MovementState.Forward | MovementState.IsGrounded;
        private static readonly Vector3 Origin = new Vector3(12f, 3f, -4f);

        private MovementStateTestRig _rig;
        private BuiltInEntityMovementFunctions3D _functions;

        private float X => _rig.Entity.transform.position.x - Origin.x;

        [SetUp]
        public void SetUp()
        {
            _rig = new MovementStateTestRig(typeof(BuiltInEntityMovementFunctions3D));
            _rig.SetRole(false, true);
            // Awake, which does not run here, sets both
            TestReflection.SetField(_rig.Manager, "_logicUpdater", new LogicUpdater(0.05));
            TestReflection.SetProperty(_rig.Entity, "ModelManager", _rig.Entity.GetComponent<CharacterModelManager>());
            _functions = (BuiltInEntityMovementFunctions3D)_rig.Handler;
        }

        [TearDown]
        public void TearDown()
        {
            _rig.Dispose();
        }

        private void Receive(long timestamp, float x, MovementState state)
        {
            NetDataWriter writer = new NetDataWriter();
            writer.PutPackedUInt((uint)state);
            writer.Put((byte)ExtraMovementState.None);
            writer.PutVector3(Origin + Vector3.right * x);
            writer.PutPackedInt(EntityMovementFunctions.GetCompressedAngle(0f));
            writer.PutList(new List<EntityMovementForceApplier>());
            _rig.Handler.ReadServerStateAtClient(timestamp, new NetDataReader(writer.CopyData()));
        }

        /// <summary>Draws 10 ms frames.</summary>
        private void Draw(int frames)
        {
            for (int i = 0; i < frames; ++i)
                _functions.UpdateInterpolate(0.01f);
        }

        [Test]
        public void FirstStepAfterAnIdlePauseIsNotSpreadOverThePause()
        {
            // Standing still, the server sends the state three times and then stops
            for (int i = 0; i < 3; ++i)
            {
                Receive(1000 + i * 50, 0f, Idle);
                Draw(5);
            }
            Draw(50);
            for (int i = 0; i < 3; ++i)
            {
                Receive(1650 + i * 50, 0.25f * (i + 1), Run);
                Draw(5);
            }
            // Two ticks behind the newest state (0.75 m), as while running; it used to be a third of the way into the first step
            Assert.That(X, Is.EqualTo(0.5f).Within(0.05f));
        }

        [Test]
        public void JumpPlaysWithItsStateNotOnArrival()
        {
            for (int i = 0; i < 4; ++i)
            {
                Receive(1000 + i * 50, 0.25f * i, Run);
                Draw(5);
            }
            Receive(1200, 1f, Run | MovementState.IsJump);
            Draw(1);
            Assert.That(_rig.Get<bool>("_acceptedJump"), Is.False);
            Assert.That(_functions.MovementState.Has(MovementState.IsJump), Is.False);
            Draw(10);
            Assert.That(_functions.MovementState.Has(MovementState.IsJump), Is.True);
        }

        [Test]
        public void StaysSmoothAfterDaysInView()
        {
            const long days = 3L * 24 * 60 * 60 * 1000;
            Receive(1000, 0f, Run);
            float worst = 0f;
            for (int i = 1; i <= 40; ++i)
            {
                Receive(1000 + days + i * 50, 0.25f * i, Run);
                for (int frame = 0; frame < 5; ++frame)
                {
                    float before = X;
                    Draw(1);
                    // 5 cm a frame once the clock has settled
                    if (i > 20)
                        worst = Mathf.Max(worst, Mathf.Abs(X - before - 0.05f));
                }
            }
            Assert.That(worst, Is.LessThan(0.01f));
        }
    }
}
