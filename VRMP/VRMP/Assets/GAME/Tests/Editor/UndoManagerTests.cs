using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using VRMP.Core.Undo;

namespace VRMP.Tests
{
    public class UndoManagerTests
    {
        private class Cmd : IUndoableCommand
        {
            private readonly List<string> _log;
            private readonly string _name;
            public bool Valid = true;

            public Cmd(List<string> log, string name) { _log = log; _name = name; }

            public void Execute() => _log.Add("do " + _name);
            public void Undo() => _log.Add("undo " + _name);
            public bool IsValid => Valid;
        }

        private GameObject _go;
        private UndoManager _undo;
        private List<string> _log;

        [SetUp]
        public void SetUp()
        {
            _go = new GameObject("UndoManagerTest");
            _undo = _go.AddComponent<UndoManager>();
            _log = new List<string>();
            SetField("_repeatLockout", 0f);   // the debounce is tested on its own below
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_go);

        private void SetField(string name, object value) =>
            typeof(UndoManager).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(_undo, value);

        [Test]
        public void Execute_RunsCommandAndRecordsIt()
        {
            _undo.Execute(new Cmd(_log, "a"));
            CollectionAssert.AreEqual(new[] { "do a" }, _log);
            Assert.IsTrue(_undo.CanUndo);
            Assert.IsFalse(_undo.CanRedo);
        }

        [Test]
        public void Execute_Null_IsIgnored()
        {
            _undo.Execute(null);
            Assert.IsFalse(_undo.CanUndo);
        }

        [Test]
        public void Record_DoesNotRunTheCommand()
        {
            _undo.Record(new Cmd(_log, "a"));
            Assert.IsEmpty(_log);
            Assert.IsTrue(_undo.CanUndo);
        }

        [Test]
        public void Undo_ReversesInLastInFirstOutOrder_AndRedoReapplies()
        {
            _undo.Execute(new Cmd(_log, "a"));
            _undo.Execute(new Cmd(_log, "b"));
            _log.Clear();

            _undo.Undo();
            _undo.Undo();
            CollectionAssert.AreEqual(new[] { "undo b", "undo a" }, _log);
            Assert.IsFalse(_undo.CanUndo);
            Assert.IsTrue(_undo.CanRedo);

            _log.Clear();
            _undo.Redo();
            _undo.Redo();
            CollectionAssert.AreEqual(new[] { "do a", "do b" }, _log);
            Assert.IsTrue(_undo.CanUndo);
            Assert.IsFalse(_undo.CanRedo);
        }

        [Test]
        public void NewAction_ClearsRedoHistory()
        {
            _undo.Execute(new Cmd(_log, "a"));
            _undo.Undo();
            Assert.IsTrue(_undo.CanRedo);

            _undo.Execute(new Cmd(_log, "b"));
            Assert.IsFalse(_undo.CanRedo);
        }

        [Test]
        public void Undo_WithEmptyHistory_IsANoOp()
        {
            Assert.DoesNotThrow(() => _undo.Undo());
            Assert.DoesNotThrow(() => _undo.Redo());
        }

        [Test]
        public void Undo_SkipsDeadCommands_AndDoesNotPushThemToRedo()
        {
            var good = new Cmd(_log, "good");
            var dead = new Cmd(_log, "dead");
            _undo.Execute(good);
            _undo.Execute(dead);
            dead.Valid = false;   // its object was destroyed, or a room was loaded
            _log.Clear();

            _undo.Undo();

            CollectionAssert.AreEqual(new[] { "undo good" }, _log, "one press must not be spent on a dead entry");
            _undo.Redo();
            CollectionAssert.AreEqual(new[] { "undo good", "do good" }, _log, "dead entry must not come back through redo");
        }

        [Test]
        public void Undo_OnlyDeadCommands_LeavesNothing()
        {
            var dead = new Cmd(_log, "dead");
            _undo.Execute(dead);
            dead.Valid = false;
            _log.Clear();

            _undo.Undo();

            Assert.IsEmpty(_log);
            Assert.IsFalse(_undo.CanUndo);
            Assert.IsFalse(_undo.CanRedo);
        }

        [Test]
        public void HistoryLimit_DropsTheOldest()
        {
            SetField("_historyLimit", 3);
            for (int i = 0; i < 5; i++) _undo.Execute(new Cmd(_log, i.ToString()));
            _log.Clear();

            for (int i = 0; i < 10; i++) _undo.Undo();

            CollectionAssert.AreEqual(new[] { "undo 4", "undo 3", "undo 2" }, _log);
        }

        [Test]
        public void HistoryLimit_Zero_MeansUnlimited()
        {
            SetField("_historyLimit", 0);
            for (int i = 0; i < 250; i++) _undo.Execute(new Cmd(_log, i.ToString()));
            _log.Clear();
            for (int i = 0; i < 300; i++) _undo.Undo();
            Assert.AreEqual(250, _log.Count);
        }

        [Test]
        public void Clear_EmptiesBothStacks()
        {
            _undo.Execute(new Cmd(_log, "a"));
            _undo.Execute(new Cmd(_log, "b"));
            _undo.Undo();
            _undo.Clear();
            Assert.IsFalse(_undo.CanUndo);
            Assert.IsFalse(_undo.CanRedo);
        }

        [Test]
        public void RepeatLockout_IgnoresADuplicatePress()
        {
            SetField("_repeatLockout", 60f);   // far longer than the test runs
            _undo.Execute(new Cmd(_log, "a"));
            _undo.Execute(new Cmd(_log, "b"));
            _log.Clear();

            _undo.Undo();   // first press is honoured
            _undo.Undo();   // the VR ray's duplicate click

            CollectionAssert.AreEqual(new[] { "undo b" }, _log);
        }

        // --- CompositeCommand ----------------------------------------------------------

        [Test]
        public void Composite_ExecutesForward_UndoesInReverse()
        {
            var parts = new List<IUndoableCommand> { new Cmd(_log, "1"), new Cmd(_log, "2"), new Cmd(_log, "3") };
            _undo.Execute(new CompositeCommand(parts));
            _undo.Undo();

            CollectionAssert.AreEqual(
                new[] { "do 1", "do 2", "do 3", "undo 3", "undo 2", "undo 1" }, _log);
        }

        [Test]
        public void Composite_IsValidWhileAnyPartIs_AndSkipsDeadParts()
        {
            var alive = new Cmd(_log, "alive");
            var dead = new Cmd(_log, "dead") { Valid = false };
            var composite = new CompositeCommand(new List<IUndoableCommand> { alive, dead });

            Assert.IsTrue(composite.IsValid);
            composite.Execute();
            composite.Undo();
            CollectionAssert.AreEqual(new[] { "do alive", "undo alive" }, _log);

            alive.Valid = false;
            Assert.IsFalse(composite.IsValid);
        }

        [Test]
        public void Composite_NullPartsList_IsEmptyAndInvalid()
        {
            var composite = new CompositeCommand(null);
            Assert.AreEqual(0, composite.Count);
            Assert.IsFalse(composite.IsValid);
            Assert.DoesNotThrow(() => { composite.Execute(); composite.Undo(); });
        }

        [Test]
        public void Revision_MovesOnEveryStep_SoAutosaveSeesChanges()
        {
            int start = _undo.Revision;

            _undo.Execute(new Cmd(_log, "a"));
            Assert.AreEqual(start + 1, _undo.Revision);

            _undo.Undo();
            Assert.AreEqual(start + 2, _undo.Revision, "undoing changes the room too");

            _undo.Redo();
            Assert.AreEqual(start + 3, _undo.Revision);

            _undo.Clear();
            Assert.AreEqual(start + 3, _undo.Revision, "a load clears history but changes nothing to save");
        }

        [Test]
        public void Revision_StaysPut_WhenNothingIsUndone()
        {
            int start = _undo.Revision;
            _undo.Undo();
            _undo.Redo();
            Assert.AreEqual(start, _undo.Revision);
        }
    }
}
