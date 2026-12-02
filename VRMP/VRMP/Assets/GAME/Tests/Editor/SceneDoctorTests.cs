using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using VRMP.Build.Save;
using VRMP.Core.EditorTools;
using VRMP.Core.Undo;
using VRMP.Modes;

namespace VRMP.Tests
{
    /// <summary>Proves the doctor actually catches what it claims to. A validator that was
    /// never seen to fail is not a safety net.</summary>
    public class SceneDoctorTests
    {
        private GameObject _go;

        [TearDown]
        public void TearDown()
        {
            if (_go != null) Object.DestroyImmediate(_go);
        }

        private List<DoctorIssue> Scan() => SceneDoctor.Scan(new[] { _go }, "test");

        private static IEnumerable<DoctorIssue> Of(List<DoctorIssue> all, string kind) => all.Where(i => i.Kind == kind);

        // --- Enum ------------------------------------------------------------------------

        [Test]
        public void EnumOutOfRange_IsReported()
        {
            _go = new GameObject("t");
            var mb = _go.AddComponent<ModeBehaviour>();

            var so = new SerializedObject(mb);
            var list = so.FindProperty("_activeModes");
            list.arraySize = 1;
            list.GetArrayElementAtIndex(0).intValue = 99;   // not a defined InteractionMode
            so.ApplyModifiedPropertiesWithoutUndo();

            var hits = Of(Scan(), "EnumOutOfRange").ToList();
            Assert.AreEqual(1, hits.Count);
            Assert.AreEqual(DoctorSeverity.Error, hits[0].Severity);
            StringAssert.Contains("99", hits[0].Message);
        }

        [Test]
        public void EnumInRange_IsQuiet()
        {
            _go = new GameObject("t");
            _go.AddComponent<ModeBehaviour>();   // default: { Main }
            Assert.IsEmpty(Of(Scan(), "EnumOutOfRange"));
        }

        // --- Zero but default non-zero ---------------------------------------------------

        [Test]
        public void ZeroWhereTheDefaultIsNot_IsReported()
        {
            _go = new GameObject("t");
            var undo = _go.AddComponent<UndoManager>();   // _historyLimit defaults to 100

            var so = new SerializedObject(undo);
            so.FindProperty("_historyLimit").intValue = 0;
            so.ApplyModifiedPropertiesWithoutUndo();

            var hits = Of(Scan(), "ZeroButDefaultIsNonZero").Where(i => i.Property == "_historyLimit").ToList();
            Assert.AreEqual(1, hits.Count);
            Assert.AreEqual(DoctorSeverity.Warning, hits[0].Severity);
            StringAssert.Contains("100", hits[0].Message);
        }

        [Test]
        public void DefaultValues_AreQuiet()
        {
            _go = new GameObject("t");
            _go.AddComponent<UndoManager>();
            Assert.IsEmpty(Of(Scan(), "ZeroButDefaultIsNonZero"));
        }

        // --- Null references -------------------------------------------------------------

        [Test]
        public void UnassignedRequiredReference_IsAWarning_ButOptionalOneIsNot()
        {
            _go = new GameObject("t");
            _go.AddComponent<RoomSaveManager>();

            var props = Of(Scan(), "NullReference").Select(i => i.Property).ToList();

            CollectionAssert.Contains(props, "_catalog");            // required
            CollectionAssert.DoesNotContain(props, "_blocksParent"); // tooltip says optional
        }

        // --- UnityEvent targets ----------------------------------------------------------

        private static void AddCall(Button button, Object target, string typeName, string method, int mode = 1)
        {
            var so = new SerializedObject(button);
            var calls = so.FindProperty("m_OnClick.m_PersistentCalls.m_Calls");
            calls.arraySize++;
            var call = calls.GetArrayElementAtIndex(calls.arraySize - 1);
            call.FindPropertyRelative("m_Target").objectReferenceValue = target;
            call.FindPropertyRelative("m_TargetAssemblyTypeName").stringValue = typeName;
            call.FindPropertyRelative("m_MethodName").stringValue = method;
            call.FindPropertyRelative("m_Mode").intValue = mode;
            call.FindPropertyRelative("m_CallState").intValue = 2;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private Button NewButton()
        {
            _go = new GameObject("t", typeof(RectTransform));
            return _go.AddComponent<Button>();
        }

        [Test]
        public void EventWithAValidTarget_IsQuiet()
        {
            var b = NewButton();
            var undo = _go.AddComponent<UndoManager>();
            AddCall(b, undo, typeof(UndoManager).AssemblyQualifiedName, nameof(UndoManager.Undo));

            Assert.IsEmpty(Of(Scan(), "EventTarget"));
        }

        [Test]
        public void EventPointingAtAMissingMethod_IsAnError()
        {
            var b = NewButton();
            var undo = _go.AddComponent<UndoManager>();
            AddCall(b, undo, typeof(UndoManager).AssemblyQualifiedName, "NoSuchMethod");

            var hits = Of(Scan(), "EventTarget").ToList();
            Assert.AreEqual(1, hits.Count);
            Assert.AreEqual(DoctorSeverity.Error, hits[0].Severity);
            StringAssert.Contains("NoSuchMethod", hits[0].Message);
        }

        [Test]
        public void EventWhoseTypeNameNoLongerResolves_IsAnError()
        {
            // The signature of a class moved to another namespace or into an .asmdef.
            var b = NewButton();
            var undo = _go.AddComponent<UndoManager>();
            AddCall(b, undo, "VRMP.Old.Namespace.UndoManager, Assembly-CSharp", nameof(UndoManager.Undo));

            var hits = Of(Scan(), "EventTarget").ToList();
            Assert.AreEqual(1, hits.Count);
            StringAssert.Contains("cannot be resolved", hits[0].Message);
        }

        [Test]
        public void EventWithNoTarget_IsAnError()
        {
            var b = NewButton();
            AddCall(b, null, typeof(UndoManager).AssemblyQualifiedName, nameof(UndoManager.Undo));

            var hits = Of(Scan(), "EventTarget").ToList();
            Assert.AreEqual(1, hits.Count);
            StringAssert.Contains("no target", hits[0].Message);
        }

        [Test]
        public void EventWithWrongArgumentMode_IsAnError()
        {
            // Undo() takes no argument; wiring it as a bool call must not pass.
            var b = NewButton();
            var undo = _go.AddComponent<UndoManager>();
            AddCall(b, undo, typeof(UndoManager).AssemblyQualifiedName, nameof(UndoManager.Undo), mode: 6);

            Assert.AreEqual(1, Of(Scan(), "EventTarget").Count());
        }

        // --- Baseline --------------------------------------------------------------------

        [Test]
        public void IssueKey_IgnoresTheMessage()
        {
            var a = new DoctorIssue { Kind = "K", Source = "s", ObjectPath = "o", Component = "c", Property = "p", Message = "one" };
            var b = new DoctorIssue { Kind = "K", Source = "s", ObjectPath = "o", Component = "c", Property = "p", Message = "reworded" };
            Assert.AreEqual(a.Key, b.Key, "rewording a check must not invalidate the baseline");
        }
    }
}
