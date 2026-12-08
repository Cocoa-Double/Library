using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Reddot;

namespace Cocoa.Lib.Editor.Reddot
{
    /// <summary>
    /// 레드닷 목록 인스펙터입니다. 목록 검사(빈 키, 중복, 없는 부모, 순환), 관계 트리 미리보기, 코드에서 쓸 키 상수 생성을 제공합니다.
    /// </summary>
    /// <remarks>
    /// 상수 생성은 키마다 const string 을 만듭니다.
    /// <code>
    /// ReddotManager.On(ReddotKeys.NewItem, itemId);
    /// ReddotManager.Subtract(ReddotKeys.Mail);
    /// </code>
    /// 코드에서 문자열 대신 상수를 쓰면 키 이름을 바꿨을 때 컴파일 오류로 바로 드러납니다.
    /// </remarks>
    [CustomEditor(typeof(ReddotRegistry))]
    public sealed class ReddotRegistryEditor : UnityEditor.Editor
    {
        #region Constants

        private const string GeneratedPathKey = "Cocoa.Lib.Reddot.GeneratedPath";

        private static readonly HashSet<string> CSharpKeywords = new HashSet<string>
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
            "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
            "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
            "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
            "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
            "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
            "using", "virtual", "void", "volatile", "while"
        };

        #endregion

        #region Unity Messages

        public override void OnInspectorGUI()
        {
            ReddotRegistry registry = (ReddotRegistry)target;

            DrawDefaultInspector();
            EditorGUILayout.Space();

            DrawProblems(registry);
            DrawPreview(registry);

            EditorGUILayout.Space();
            if (GUILayout.Button("C# 키 상수 생성..."))
            {
                GenerateConstants(registry);
            }

            if (GUILayout.Button("레드닷 디버거 열기"))
            {
                ReddotDebuggerWindow.Open();
            }
        }

        #endregion

        #region Private Helpers - Validation

        private static void DrawProblems(ReddotRegistry registry)
        {
            List<string> problems = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (ReddotRegistry.Entry entry in registry.Entries)
            {
                if (entry != null && !string.IsNullOrEmpty(entry.key))
                {
                    keys.Add(entry.key);
                }
            }

            for (int i = 0; i < registry.Entries.Count; i++)
            {
                ReddotRegistry.Entry entry = registry.Entries[i];
                if (entry == null || string.IsNullOrEmpty(entry.key))
                {
                    problems.Add($"{i}번 항목의 키가 비어 있습니다.");
                    continue;
                }

                if (!seen.Add(entry.key))
                {
                    problems.Add($"'{entry.key}' 가 두 번 이상 있습니다. 부모는 한 항목에 모아 적으세요.");
                }

                if (entry.key.IndexOf(ReddotManager.IdSeparator) >= 0)
                {
                    problems.Add($"'{entry.key}' 에 '{ReddotManager.IdSeparator}' 가 들어 있습니다. 이 기호는 ID 를 붙일 때만 씁니다.");
                }

                if (entry.key != entry.key.Trim())
                {
                    problems.Add($"'{entry.key}' 앞뒤에 공백이 있습니다.");
                }

                if (entry.parents == null)
                {
                    continue;
                }

                foreach (string parent in entry.parents)
                {
                    if (string.IsNullOrEmpty(parent))
                    {
                        problems.Add($"'{entry.key}' 의 부모 칸이 비어 있습니다.");
                    }
                    else if (parent == entry.key)
                    {
                        problems.Add($"'{entry.key}' 가 자기 자신을 부모로 적었습니다.");
                    }
                    else if (!keys.Contains(parent))
                    {
                        problems.Add($"'{entry.key}' 의 부모 '{parent}' 가 목록에 없습니다. 맨 위 레드닷으로 따로 추가하세요.");
                    }
                }
            }

            string cycle = FindCycle(registry);
            if (cycle != null)
            {
                problems.Add($"순환이 있습니다: {cycle}. 실행 중에는 이 관계가 무시됩니다.");
            }

            if (problems.Count > 0)
            {
                EditorGUILayout.HelpBox(string.Join("\n", problems), MessageType.Warning);
            }
        }

        //== 부모를 따라 올라가다 자기 자신으로 돌아오는 경로를 찾습니다. 없으면 null.
        private static string FindCycle(ReddotRegistry registry)
        {
            Dictionary<string, int> state = new Dictionary<string, int>(StringComparer.Ordinal);
            List<string> stack = new List<string>();
            foreach (ReddotRegistry.Entry entry in registry.Entries)
            {
                if (entry == null || string.IsNullOrEmpty(entry.key))
                {
                    continue;
                }

                string cycle = VisitForCycle(registry, entry.key, state, stack);
                if (cycle != null)
                {
                    return cycle;
                }
            }

            return null;
        }

        private static string VisitForCycle(ReddotRegistry registry, string key, Dictionary<string, int> state, List<string> stack)
        {
            //== 0: 처음, 1: 확인 중, 2: 확인 끝
            state.TryGetValue(key, out int current);
            if (current == 2)
            {
                return null;
            }

            if (current == 1)
            {
                int start = stack.IndexOf(key);
                List<string> loop = stack.GetRange(start, stack.Count - start);
                loop.Add(key);
                return string.Join(" → ", loop);
            }

            state[key] = 1;
            stack.Add(key);
            ReddotRegistry.Entry entry = registry.Find(key);
            if (entry != null && entry.parents != null)
            {
                foreach (string parent in entry.parents)
                {
                    if (string.IsNullOrEmpty(parent) || parent == key)
                    {
                        continue;
                    }

                    string cycle = VisitForCycle(registry, parent, state, stack);
                    if (cycle != null)
                    {
                        return cycle;
                    }
                }
            }

            stack.RemoveAt(stack.Count - 1);
            state[key] = 2;
            return null;
        }

        #endregion

        #region Private Helpers - Preview

        private static void DrawPreview(ReddotRegistry registry)
        {
            EditorGUILayout.LabelField("관계 미리보기", EditorStyles.boldLabel);
            List<string> roots = new List<string>();
            Dictionary<string, List<string>> children = ReddotEditorUtility.BuildChildren(registry, roots);
            if (roots.Count == 0)
            {
                EditorGUILayout.HelpBox("레드닷을 추가하세요. 예: Hamburger, Inventory(부모 Hamburger), NewItem(부모 Inventory), Mail(부모 Hamburger)", MessageType.Info);
                return;
            }

            foreach (string root in roots)
            {
                DrawPreviewNode(registry, children, root, 0, new HashSet<string>(StringComparer.Ordinal));
            }
        }

        private static void DrawPreviewNode(ReddotRegistry registry, Dictionary<string, List<string>> children, string key, int depth, HashSet<string> visiting)
        {
            if (!visiting.Add(key))
            {
                return;
            }

            ReddotRegistry.Entry entry = registry.Find(key);
            bool isShared = CountParents(entry) > 1;
            string description = registry.GetDescription(key);
            string text = new string(' ', depth * 4) + (depth > 0 ? "└ " : string.Empty) + key + (isShared ? " ↗" : string.Empty);
            EditorGUILayout.LabelField(new GUIContent(text, description), new GUIContent(description));

            if (children.TryGetValue(key, out List<string> list))
            {
                foreach (string child in list)
                {
                    DrawPreviewNode(registry, children, child, depth + 1, visiting);
                }
            }

            visiting.Remove(key);
        }

        private static int CountParents(ReddotRegistry.Entry entry)
        {
            int count = 0;
            if (entry != null && entry.parents != null)
            {
                foreach (string parent in entry.parents)
                {
                    if (!string.IsNullOrEmpty(parent))
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        #endregion

        #region Private Helpers - Generation

        private static void GenerateConstants(ReddotRegistry registry)
        {
            string defaultPath = EditorPrefs.GetString(GeneratedPathKey, "Assets/ReddotKeys.cs");
            string path = EditorUtility.SaveFilePanelInProject(
                "레드닷 키 상수 생성",
                Path.GetFileNameWithoutExtension(defaultPath),
                "cs",
                "생성할 파일 위치를 고르세요. 게임 코드가 asmdef 안에 있으면 그 asmdef 폴더 안에 저장해야 쓸 수 있습니다.",
                Path.GetDirectoryName(defaultPath));

            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            EditorPrefs.SetString(GeneratedPathKey, path);
            File.WriteAllText(path, BuildSource(registry, Path.GetFileNameWithoutExtension(path)), new UTF8Encoding(false));
            AssetDatabase.ImportAsset(path);
            Debug.Log($"[ReddotRegistry] 키 상수를 생성했습니다: {path}");
        }

        private static string BuildSource(ReddotRegistry registry, string className)
        {
            string safeClassName = Sanitize(className);
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("// 이 파일은 ReddotRegistry 에서 생성했습니다. 직접 고치지 말고 레드닷 목록을 고친 뒤 다시 생성하세요.");
            builder.AppendLine();
            builder.AppendLine($"public static class {safeClassName}");
            builder.AppendLine("{");

            //== 클래스 이름과 같은 멤버는 만들 수 없어 미리 넣어 둡니다.
            HashSet<string> usedNames = new HashSet<string>(StringComparer.Ordinal) { safeClassName };
            List<string> keys = ReddotEditorUtility.CollectKeys(registry);
            foreach (string key in keys)
            {
                string baseName = Sanitize(key);

                //== "New Item" 과 "New_Item" 처럼 같은 이름이 나오면 숫자를 붙여 둘 다 남기고 알립니다.
                string name = baseName;
                for (int suffix = 2; !usedNames.Add(name); suffix++)
                {
                    name = baseName + suffix;
                }

                if (name != baseName)
                {
                    Debug.LogWarning($"[ReddotRegistry] '{key}' 의 상수 이름이 겹쳐 {name} 으로 만듭니다.");
                }

                if (CSharpKeywords.Contains(name))
                {
                    name = "@" + name;
                }

                string description = registry.GetDescription(key);
                string chain = registry.DescribeChain(key);
                string summary = description.Length > 0 ? $"{description} ({chain})" : chain;
                builder.AppendLine($"    /// <summary>{EscapeXml(summary)}</summary>");
                builder.AppendLine($"    public const string {name} = \"{EscapeLiteral(key)}\";");
                builder.AppendLine();
            }

            builder.AppendLine("}");
            return builder.ToString();
        }

        private static string EscapeLiteral(string text)
        {
            return text.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string EscapeXml(string text)
        {
            return text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", " ").Replace("\n", " ");
        }

        //== C# 식별자로 쓸 수 없는 문자는 밑줄로 바꾸고, 숫자로 시작하거나 비어 있으면 앞에 밑줄을 붙입니다.
        private static string Sanitize(string text)
        {
            StringBuilder builder = new StringBuilder(text.Length + 1);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                builder.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            }

            if (builder.Length == 0 || char.IsDigit(builder[0]))
            {
                builder.Insert(0, '_');
            }

            return builder.ToString();
        }

        #endregion
    }
}
