// SceneDoctor.cs
// Editor-only scan of the game scene and its prefabs for the failures that the compiler
// cannot see because they live in serialized data, not in code (docs/Review/Findings F12).
//
// WHAT IT CHECKS
//   MissingScript      a component whose script was deleted or whose class was renamed
//                      without its file.
//   MissingReference   an object field pointing at something that no longer exists.
//   NullReference      a VRMP field left empty. A WARNING, not an error — plenty are
//                      optional. A field is treated as optional when its [Tooltip] says
//                      "optional"; anything else shows up until it is fixed or baselined.
//   EventTarget        a UnityEvent entry with no target, or whose target type or method
//                      cannot be found. UnityEvents store the type name AS A STRING, so
//                      renaming a class, moving it to another namespace or into an .asmdef
//                      silently cuts the button off. THIS is the check to run before any
//                      such refactor.
//   EnumOutOfRange     a serialized enum holding a number the enum no longer defines. The
//                      enums here are written into the scene as ints and are append-only;
//                      inserting a value re-points everything, deleting one leaves this.
//   ZeroButDefaultIs   a number/bool/string that is zero/false/empty in the scene while its C# initializer
//                      says otherwise. A field added AFTER the scene was last saved arrives
//                      zeroed rather than with its default; this has twice broken navigation
//                      silently. Often intentional (a real 0), hence a warning. Enums are skipped: index 0 is always a
//                      valid member, and "_hand = Left" would drown the real hits.
//
// BASELINE. The scene already holds problems nobody has triaged. Rather than a wall of
// noise that gets ignored, known issues live in SceneDoctor.baseline.txt next to this file
// and are reported separately. Only issues NOT in the baseline fail the batch run — so the
// tool says "you just broke something", not "the scene is imperfect".
//
// RUN
//   Editor:  VRMP ▸ Scene Doctor
//   Batch:   Unity -batchmode -projectPath <proj> -executeMethod VRMP.Core.EditorTools.SceneDoctor.RunBatch
//            exit code 1 when there are new errors; report in Logs/SceneDoctorReport.txt

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace VRMP.Core.EditorTools
{
    public enum DoctorSeverity { Warning, Error }

    public class DoctorIssue
    {
        public DoctorSeverity Severity;
        public string Kind;
        public string Source;        // scene or prefab asset path
        public string ObjectPath;    // hierarchy path inside it
        public string Component;     // component type name, may be empty
        public string Property;      // serialized property path, may be empty
        public string Message;

        /// <summary>Stable identity for the baseline. Excludes the message on purpose, so
        /// rewording a check does not invalidate the baseline.</summary>
        public string Key => string.Join("|", Kind, Source, ObjectPath, Component, Property);

        public override string ToString() =>
            $"[{Severity}] {Kind}: {Source} :: {ObjectPath} :: {Component}.{Property} — {Message}";
    }

    public static class SceneDoctor
    {
        public const string ScenePath = "Assets/GAME/1_Game.unity";
        private const string PrefabRoot = "Assets/GAME";

        private static string BaselinePath
        {
            get
            {
                var guid = AssetDatabase.FindAssets("SceneDoctor t:MonoScript").FirstOrDefault();
                string here = guid != null ? AssetDatabase.GUIDToAssetPath(guid) : "Assets/GAME/Scripts/Core/Editor/SceneDoctor.cs";
                return Path.Combine(Path.GetDirectoryName(here) ?? "", "SceneDoctor.baseline.txt").Replace('\\', '/');
            }
        }

        // --- Scanning --------------------------------------------------------------------

        /// <summary>Scan a set of root objects (a scene's roots, or one prefab's root).</summary>
        public static List<DoctorIssue> Scan(IEnumerable<GameObject> roots, string source)
        {
            var issues = new List<DoctorIssue>();
            var defaults = new DefaultInstances();
            try
            {
                foreach (var root in roots)
                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                        ScanObject(t.gameObject, source, issues, defaults);
            }
            finally { defaults.Dispose(); }
            return issues;
        }

        public static List<DoctorIssue> ScanOpenScene()
        {
            var scene = SceneManager.GetActiveScene();
            return Scan(scene.GetRootGameObjects(), string.IsNullOrEmpty(scene.path) ? scene.name : scene.path);
        }

        public static List<DoctorIssue> ScanAllPrefabs()
        {
            var all = new List<DoctorIssue>();
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { PrefabRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                GameObject root = null;
                try
                {
                    root = PrefabUtility.LoadPrefabContents(path);
                    all.AddRange(Scan(new[] { root }, path));
                }
                catch (Exception e)
                {
                    all.Add(new DoctorIssue
                    {
                        Severity = DoctorSeverity.Error, Kind = "ScanFailed", Source = path,
                        ObjectPath = "", Component = "", Property = "", Message = e.Message
                    });
                }
                finally { if (root != null) PrefabUtility.UnloadPrefabContents(root); }
            }
            return all;
        }

        private static void ScanObject(GameObject go, string source, List<DoctorIssue> issues, DefaultInstances defaults)
        {
            string objPath = PathOf(go);

            int missing = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go);
            if (missing > 0)
                issues.Add(Make(DoctorSeverity.Error, "MissingScript", source, objPath, "", "",
                    $"{missing} component(s) with a missing script"));

            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null) continue;   // the missing-script slots reported above
                ScanComponent(c, source, objPath, issues, defaults);
            }
        }

        private static void ScanComponent(Component c, string source, string objPath,
                                          List<DoctorIssue> issues, DefaultInstances defaults)
        {
            var type = c.GetType();
            bool ours = IsOurs(type);
            var so = new SerializedObject(c);
            var defaultSo = ours ? defaults.For(type) : null;

            var it = so.GetIterator();
            bool enter = true;
            while (it.Next(enter))
            {
                enter = true;
                string path = it.propertyPath;
                if (path == "m_Script" || path.StartsWith("m_ObjectHideFlags")) { enter = false; continue; }

                // UnityEvent: one entry per persistent call.
                if (it.isArray && path.EndsWith("m_PersistentCalls.m_Calls", StringComparison.Ordinal))
                {
                    CheckEventCalls(it, source, objPath, type, issues);
                    enter = false;
                    continue;
                }

                switch (it.propertyType)
                {
                    case SerializedPropertyType.ObjectReference:
                        CheckReference(it, type, ours, source, objPath, issues);
                        break;

                    case SerializedPropertyType.Enum:
                        // Only the project's own components: package enums (AR Foundation's
                        // focus mode, …) legitimately store -1 for "default/everything".
                        if (ours) CheckEnum(it, type, source, objPath, issues);
                        break;

                    case SerializedPropertyType.Integer:
                    case SerializedPropertyType.Float:
                    case SerializedPropertyType.Boolean:
                    case SerializedPropertyType.String:
                        if (ours && defaultSo != null && !path.Contains("m_PersistentCalls"))
                            CheckZeroButDefault(it, defaultSo, type, source, objPath, issues);
                        break;
                }
            }
        }

        // --- Individual checks -----------------------------------------------------------

        private static void CheckReference(SerializedProperty p, Type owner, bool ours, string source,
                                           string objPath, List<DoctorIssue> issues)
        {
            if (p.objectReferenceValue != null) return;
            string path = p.propertyPath;

            // Non-zero instance id with a null object: it pointed at something that is gone.
            if (p.objectReferenceInstanceIDValue != 0)
            {
                issues.Add(Make(DoctorSeverity.Error, "MissingReference", source, objPath, owner.Name, path,
                    "references an object or asset that no longer exists"));
                return;
            }

            // m_* are Unity's own bookkeeping (m_CorrespondingSourceObject, m_PrefabInstance…);
            // the project's fields are all _camelCase.
            if (!ours || path.StartsWith("m_") || path.Contains("m_PersistentCalls")) return;
            if (IsOptional(owner, path)) return;

            issues.Add(Make(DoctorSeverity.Warning, "NullReference", source, objPath, owner.Name, path,
                "is not assigned (add \"optional\" to its [Tooltip] if that is intended)"));
        }

        private static void CheckEnum(SerializedProperty p, Type owner, string source, string objPath,
                                      List<DoctorIssue> issues)
        {
            var enumType = ResolveType(owner, p.propertyPath);
            if (enumType == null || !enumType.IsEnum) return;
            if (enumType.IsDefined(typeof(FlagsAttribute), false)) return;

            if (p.enumValueIndex >= 0) return;

            issues.Add(Make(DoctorSeverity.Error, "EnumOutOfRange", source, objPath, owner.Name, p.propertyPath,
                $"holds {p.intValue}, which {enumType.Name} does not define"));
        }

        private static void CheckZeroButDefault(SerializedProperty p, SerializedObject defaultSo, Type owner,
                                                string source, string objPath, List<DoctorIssue> issues)
        {
            string path = p.propertyPath;
            if (path.Contains("Array")) return;   // list contents have no per-index default

            var d = defaultSo.FindProperty(path);
            if (d == null || d.propertyType != p.propertyType) return;

            bool sceneZero, defaultZero;
            string shown;
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer:
                    sceneZero = p.longValue == 0; defaultZero = d.longValue == 0; shown = d.longValue.ToString(); break;
                case SerializedPropertyType.Float:
                    sceneZero = p.floatValue == 0f; defaultZero = d.floatValue == 0f; shown = d.floatValue.ToString("G6"); break;
                case SerializedPropertyType.Boolean:
                    sceneZero = !p.boolValue; defaultZero = !d.boolValue; shown = d.boolValue.ToString(); break;
                case SerializedPropertyType.String:
                    sceneZero = string.IsNullOrEmpty(p.stringValue); defaultZero = string.IsNullOrEmpty(d.stringValue);
                    shown = "\"" + d.stringValue + "\""; break;
                default: return;
            }

            if (!sceneZero || defaultZero) return;

            issues.Add(Make(DoctorSeverity.Warning, "ZeroButDefaultIsNonZero", source, objPath, owner.Name, path,
                $"is zero/empty in the scene but its C# default is {shown} (a field added after the scene was saved arrives zeroed)"));
        }

        private static void CheckEventCalls(SerializedProperty calls, string source, string objPath,
                                            Type owner, List<DoctorIssue> issues)
        {
            for (int i = 0; i < calls.arraySize; i++)
            {
                var call = calls.GetArrayElementAtIndex(i);
                string at = $"{calls.propertyPath}[{i}]";

                string method = call.FindPropertyRelative("m_MethodName").stringValue;
                var target = call.FindPropertyRelative("m_Target");
                string typeName = call.FindPropertyRelative("m_TargetAssemblyTypeName").stringValue;
                int mode = call.FindPropertyRelative("m_Mode").intValue;

                if (string.IsNullOrEmpty(method))
                {
                    issues.Add(Make(DoctorSeverity.Warning, "EventTarget", source, objPath, owner.Name, at,
                        "persistent call has no function selected"));
                    continue;
                }

                if (target.objectReferenceValue == null)
                {
                    string why = target.objectReferenceInstanceIDValue != 0
                        ? "its target object was deleted"
                        : "it has no target object";
                    issues.Add(Make(DoctorSeverity.Error, "EventTarget", source, objPath, owner.Name, at,
                        $"call to '{method}' is dead: {why}"));
                    continue;
                }

                var targetObj = target.objectReferenceValue;
                var resolved = string.IsNullOrEmpty(typeName) ? null : Type.GetType(typeName, false);
                if (resolved == null)
                {
                    issues.Add(Make(DoctorSeverity.Error, "EventTarget", source, objPath, owner.Name, at,
                        $"call to '{method}': type \"{typeName}\" cannot be resolved — class renamed or moved to another namespace/assembly?"));
                    continue;
                }

                if (!MethodExists(targetObj, resolved, method, mode, call))
                    issues.Add(Make(DoctorSeverity.Error, "EventTarget", source, objPath, owner.Name, at,
                        $"{resolved.Name} has no matching '{method}' (renamed, made private, or its parameters changed)"));
            }
        }

        // UnityEventCallState-independent copy of PersistentListenerMode.
        private const int ModeEventDefined = 0, ModeVoid = 1, ModeObject = 2, ModeInt = 3,
                          ModeFloat = 4, ModeString = 5, ModeBool = 6;

        private static bool MethodExists(Object target, Type resolved, string method, int mode, SerializedProperty call)
        {
            Type[] args;
            switch (mode)
            {
                case ModeVoid: args = Type.EmptyTypes; break;
                case ModeInt: args = new[] { typeof(int) }; break;
                case ModeFloat: args = new[] { typeof(float) }; break;
                case ModeString: args = new[] { typeof(string) }; break;
                case ModeBool: args = new[] { typeof(bool) }; break;
                case ModeObject:
                    string argName = call.FindPropertyRelative("m_Arguments.m_ObjectArgumentAssemblyTypeName")?.stringValue;
                    var argType = string.IsNullOrEmpty(argName) ? null : Type.GetType(argName, false);
                    args = new[] { argType ?? typeof(Object) };
                    break;
                default:
                    // Dynamic (event-defined) calls take whatever the event passes: only the
                    // name can be checked.
                    const BindingFlags f = BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
                    return resolved.GetMethods(f).Any(m => m.Name == method);
            }

            return UnityEventBase.GetValidMethodInfo(target, method, args) != null;
        }

        // --- Reflection helpers ----------------------------------------------------------

        private static bool IsOurs(Type t) => t.Namespace != null && t.Namespace.StartsWith("VRMP", StringComparison.Ordinal);

        private static bool IsOptional(Type owner, string propertyPath)
        {
            string top = propertyPath.Split('.')[0];
            var f = FindField(owner, top);
            if (f == null) return false;
            if (typeof(UnityEventBase).IsAssignableFrom(f.FieldType)) return true;

            var tip = f.GetCustomAttribute<TooltipAttribute>();
            if (tip == null) return false;
            string s = tip.tooltip.ToLowerInvariant();
            return s.Contains("optional") || s.Contains("необов");
        }

        private static FieldInfo FindField(Type t, string name)
        {
            const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (; t != null && t != typeof(object); t = t.BaseType)
            {
                var fi = t.GetField(name, f);
                if (fi != null) return fi;
            }
            return null;
        }

        private static Type ElementType(Type t)
        {
            if (t.IsArray) return t.GetElementType();
            if (t.IsGenericType) return t.GetGenericArguments()[0];
            return null;
        }

        /// <summary>The C# type of the field a serialized property path points at, walking
        /// through nested classes, arrays and lists. Null when it cannot be resolved.</summary>
        private static Type ResolveType(Type root, string path)
        {
            var cur = root;
            foreach (var part in path.Split('.'))
            {
                if (part == "Array") continue;
                if (part.StartsWith("data[", StringComparison.Ordinal))
                {
                    cur = ElementType(cur);
                    if (cur == null) return null;
                    continue;
                }
                var f = FindField(cur, part);
                if (f == null) return null;
                cur = f.FieldType;
            }
            return cur;
        }

        private static DoctorIssue Make(DoctorSeverity sev, string kind, string source, string objPath,
                                        string comp, string prop, string msg) =>
            new() { Severity = sev, Kind = kind, Source = source, ObjectPath = objPath,
                    Component = comp, Property = prop, Message = msg };

        private static string PathOf(GameObject go)
        {
            var sb = new StringBuilder(go.name);
            for (var t = go.transform.parent; t != null; t = t.parent) sb.Insert(0, t.name + "/");
            return sb.ToString();
        }

        /// <summary>One throwaway instance per component type, to read the C# defaults from.</summary>
        private sealed class DefaultInstances : IDisposable
        {
            private readonly Dictionary<Type, SerializedObject> _byType = new();
            private readonly List<GameObject> _owned = new();

            public SerializedObject For(Type t)
            {
                if (_byType.TryGetValue(t, out var so)) return so;
                so = null;
                if (!t.IsAbstract && !t.IsGenericTypeDefinition && typeof(Component).IsAssignableFrom(t))
                {
                    // AddComponent logs (rather than throws) when a [RequireComponent] cannot be
                    // satisfied, and runs Reset(); neither is a finding. Silence the logger
                    // for just this call.
                    bool logWas = Debug.unityLogger.logEnabled;
                    Debug.unityLogger.logEnabled = false;
                    try
                    {
                        var go = new GameObject("SceneDoctor.defaults") { hideFlags = HideFlags.HideAndDontSave };
                        _owned.Add(go);
                        var comp = go.AddComponent(t);
                        if (comp != null) so = new SerializedObject(comp);
                    }
                    catch (Exception) { so = null; }
                    finally { Debug.unityLogger.logEnabled = logWas; }
                }
                _byType[t] = so;
                return so;
            }

            public void Dispose()
            {
                foreach (var go in _owned) if (go != null) Object.DestroyImmediate(go);
                _owned.Clear();
                _byType.Clear();
            }
        }

        // --- Baseline --------------------------------------------------------------------

        public static HashSet<string> LoadBaseline()
        {
            string path = BaselinePath;
            if (!File.Exists(path)) return new HashSet<string>();
            return new HashSet<string>(File.ReadAllLines(path)
                .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")));
        }

        public static void SaveBaseline(IEnumerable<DoctorIssue> issues)
        {
            var lines = new List<string>
            {
                "# SceneDoctor baseline: issues already known and accepted. One key per line.",
                "# Regenerate from the Scene Doctor window (\"Accept all as known\"). Delete a line to make that issue count again.",
            };
            lines.AddRange(issues.Select(i => i.Key).Distinct().OrderBy(k => k, StringComparer.Ordinal));
            File.WriteAllLines(BaselinePath, lines);
            AssetDatabase.ImportAsset(BaselinePath);
        }

        // --- Batch -----------------------------------------------------------------------

        public static void RunBatch() => Batch(updateBaseline: false);
        public static void RunBatchWriteBaseline() => Batch(updateBaseline: true);

        private static void Batch(bool updateBaseline)
        {
            int exit = 0;
            try
            {
                var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                var issues = Scan(scene.GetRootGameObjects(), ScenePath);
                int sceneCount = issues.Count;
                issues.AddRange(ScanAllPrefabs());

                if (updateBaseline)
                {
                    SaveBaseline(issues);
                    Debug.Log($"[SceneDoctor] baseline written: {issues.Count} issue(s) accepted as known.");
                }

                var baseline = LoadBaseline();
                var fresh = issues.Where(i => !baseline.Contains(i.Key)).ToList();
                int newErrors = fresh.Count(i => i.Severity == DoctorSeverity.Error);

                var report = new StringBuilder();
                report.AppendLine($"SceneDoctor: {issues.Count} issue(s) ({sceneCount} in scene), {issues.Count - fresh.Count} known, " +
                                  $"{fresh.Count} NEW ({newErrors} error(s)).");
                foreach (var i in fresh.OrderByDescending(i => i.Severity)) report.AppendLine("NEW  " + i);
                foreach (var i in issues.Except(fresh)) report.AppendLine("known " + i);

                string projectRoot = Path.GetDirectoryName(Application.dataPath);
                Directory.CreateDirectory(Path.Combine(projectRoot, "Logs"));
                File.WriteAllText(Path.Combine(projectRoot, "Logs", "SceneDoctorReport.txt"), report.ToString());
                Debug.Log(report.ToString());

                if (newErrors > 0) exit = 1;
            }
            catch (Exception e)
            {
                Debug.LogError("[SceneDoctor] failed: " + e);
                exit = 2;
            }

            if (Application.isBatchMode) EditorApplication.Exit(exit);
        }
    }

    public class SceneDoctorWindow : EditorWindow
    {
        private List<DoctorIssue> _issues = new();
        private HashSet<string> _baseline = new();
        private Vector2 _scroll;
        private bool _showKnown;
        private string _status = "Press a scan button.";

        [MenuItem("VRMP/Scene Doctor")]
        public static void Open() => GetWindow<SceneDoctorWindow>("Scene Doctor");

        private void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Scan open scene")) Run(SceneDoctor.ScanOpenScene(), "open scene");
                if (GUILayout.Button("Scan prefabs")) Run(SceneDoctor.ScanAllPrefabs(), "prefabs");
                if (GUILayout.Button("Scan both"))
                {
                    var all = SceneDoctor.ScanOpenScene();
                    all.AddRange(SceneDoctor.ScanAllPrefabs());
                    Run(all, "open scene + prefabs");
                }
            }

            EditorGUILayout.LabelField(_status);

            using (new EditorGUILayout.HorizontalScope())
            {
                _showKnown = EditorGUILayout.ToggleLeft("Show known (baseline)", _showKnown, GUILayout.Width(180));
                GUI.enabled = _issues.Count > 0;
                if (GUILayout.Button("Accept all as known")) { SceneDoctor.SaveBaseline(_issues); Run(_issues, "baseline updated"); }
                GUI.enabled = true;
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var i in _issues)
            {
                bool known = _baseline.Contains(i.Key);
                if (known && !_showKnown) continue;

                var icon = i.Severity == DoctorSeverity.Error ? MessageType.Error : MessageType.Warning;
                EditorGUILayout.HelpBox($"{i.Kind}{(known ? " (known)" : "")}\n{i.ObjectPath}  ›  {i.Component}.{i.Property}\n{i.Message}\n{i.Source}", icon);
                var r = GUILayoutUtility.GetLastRect();
                if (Event.current.type == EventType.MouseDown && r.Contains(Event.current.mousePosition))
                {
                    var obj = AssetDatabase.LoadAssetAtPath<Object>(i.Source);
                    if (obj != null) EditorGUIUtility.PingObject(obj);
                    else { var go = GameObject.Find("/" + i.ObjectPath); if (go != null) Selection.activeGameObject = go; }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private void Run(List<DoctorIssue> issues, string what)
        {
            _issues = issues;
            _baseline = SceneDoctor.LoadBaseline();
            int fresh = issues.Count(i => !_baseline.Contains(i.Key));
            int errors = issues.Count(i => !_baseline.Contains(i.Key) && i.Severity == DoctorSeverity.Error);
            _status = $"{what}: {issues.Count} issue(s), {issues.Count - fresh} known, {fresh} new ({errors} error(s)).";
            Repaint();
        }
    }
}
