using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VRMP.Core;

namespace VRMP.Tests
{
    public class GameContextTests
    {
        private class ServiceA { }
        private class ServiceB { }

        private ServiceA _a;

        [SetUp]
        public void SetUp() => _a = new ServiceA();

        [TearDown]
        public void TearDown() => GameContext.Unregister(_a);

        [Test]
        public void Get_ReturnsRegisteredInstance()
        {
            GameContext.Register(_a);
            Assert.AreSame(_a, GameContext.Get<ServiceA>());
        }

        [Test]
        public void Get_ReturnsNull_WhenNothingRegistered()
        {
            Assert.IsNull(GameContext.Get<ServiceB>());
        }

        [Test]
        public void TryGet_ReportsPresenceAndInstance()
        {
            Assert.IsFalse(GameContext.TryGet<ServiceA>(out _));
            GameContext.Register(_a);
            Assert.IsTrue(GameContext.TryGet<ServiceA>(out var found));
            Assert.AreSame(_a, found);
        }

        [Test]
        public void Register_Null_IsIgnored()
        {
            Assert.DoesNotThrow(() => GameContext.Register<ServiceA>(null));
            Assert.IsNull(GameContext.Get<ServiceA>());
        }

        [Test]
        public void Register_SecondInstance_ReplacesAndWarns()
        {
            var second = new ServiceA();
            GameContext.Register(_a);

            LogAssert.Expect(LogType.Warning, new Regex("replacing existing ServiceA"));
            GameContext.Register(second);

            Assert.AreSame(second, GameContext.Get<ServiceA>());
            GameContext.Unregister(second);
        }

        [Test]
        public void Register_SameInstanceTwice_DoesNotWarn()
        {
            GameContext.Register(_a);
            GameContext.Register(_a);   // an unexpected warning would fail the test
            Assert.AreSame(_a, GameContext.Get<ServiceA>());
        }

        [Test]
        public void Unregister_OnlyRemovesTheCurrentInstance()
        {
            // A destroyed OLD instance must not evict its replacement: OnDisable of the
            // previous manager runs after the new one registered.
            var old = _a;
            var current = new ServiceA();
            GameContext.Register(old);

            LogAssert.Expect(LogType.Warning, new Regex("replacing existing"));
            GameContext.Register(current);

            GameContext.Unregister(old);
            Assert.AreSame(current, GameContext.Get<ServiceA>());

            GameContext.Unregister(current);
            Assert.IsNull(GameContext.Get<ServiceA>());
        }

        [Test]
        public void ToolModes_AbsentModeReadsAsOff()
        {
            // "An absent tool must read as off, never light an indicator up."
            Assert.IsFalse(ToolModes.IsActive(ToolModeId.Pin));
            Assert.IsNull(ToolModes.Find(ToolModeId.Pin));
        }

        private class FakeMode : IToolMode
        {
            public ToolModeId ModeId { get; set; }
            public bool IsModeActive { get; private set; }
            public void SetModeActive(bool on) => IsModeActive = on;
        }

        [Test]
        public void ToolModes_RegisterIsIdempotent_AndFindWorks()
        {
            var m = new FakeMode { ModeId = ToolModeId.Magnet };
            ToolModes.Register(m);
            ToolModes.Register(m);
            try
            {
                int count = 0;
                foreach (var x in ToolModes.All) if (ReferenceEquals(x, m)) count++;
                Assert.AreEqual(1, count);

                Assert.AreSame(m, ToolModes.Find(ToolModeId.Magnet));
                m.SetModeActive(true);
                Assert.IsTrue(ToolModes.IsActive(ToolModeId.Magnet));
            }
            finally { ToolModes.Unregister(m); }

            Assert.IsNull(ToolModes.Find(ToolModeId.Magnet));
        }

        [Test]
        public void ToolModeId_ValuesAreAppendOnly()
        {
            // These ints are serialized into the scene and prefabs. Reordering or
            // inserting silently re-points every gate, rule and indicator.
            Assert.AreEqual(0, (int)ToolModeId.OpeningEdit);
            Assert.AreEqual(1, (int)ToolModeId.Ortho);
            Assert.AreEqual(2, (int)ToolModeId.Pin);
            Assert.AreEqual(3, (int)ToolModeId.Magnet);
            Assert.AreEqual(4, (int)ToolModeId.Group);
            Assert.AreEqual(5, (int)ToolModeId.JointContacts);
        }

        [Test]
        public void InteractionMode_ValuesAreAppendOnly()
        {
            Assert.AreEqual(0, (int)VRMP.Modes.InteractionMode.Main);
            Assert.AreEqual(1, (int)VRMP.Modes.InteractionMode.Build);
            Assert.AreEqual(2, (int)VRMP.Modes.InteractionMode.Pause);
            Assert.AreEqual(3, (int)VRMP.Modes.InteractionMode.RoomPositioning);
            Assert.AreEqual(4, (int)VRMP.Modes.InteractionMode.OrthoSetup);
            Assert.AreEqual(5, (int)VRMP.Modes.InteractionMode.Floor);
            Assert.AreEqual(6, (int)VRMP.Modes.InteractionMode.Ceiling);
            Assert.AreEqual(7, (int)VRMP.Modes.InteractionMode.Navigation);
            Assert.AreEqual(8, (int)VRMP.Modes.InteractionMode.DollhouseView);
        }
    }
}
