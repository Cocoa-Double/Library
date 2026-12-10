using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 시트의 애니메이션과 이벤트 이름을 C# 상수로 만듭니다. 코드에서 문자열 대신 쓰면 이름을 바꿨을 때 컴파일 오류로 바로 드러납니다.
    /// </summary>
    /// <remarks>
    /// <code>
    /// _animator.Play(HeroAnims.Attack).OnEvent(HeroAnims.Events.Hit, OnHit);
    /// </code>
    /// 게임 코드가 asmdef 안에 있으면 그 asmdef 폴더 안에 저장해야 쓸 수 있습니다.
    /// </remarks>
    public static class SpriteAnimationConstantsGenerator
    {
        #region Constants

        private const string LastPathKey = "Cocoa.Lib.SpriteAnimation.ConstantsPath";

        private static readonly HashSet<string> Keywords = new HashSet<string>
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

        #region Public API

        /// <summary>저장 위치를 물어 상수 파일을 만듭니다. OnGUI 안에서 불렀다면 부른 쪽에서 GUIUtility.ExitGUI 를 부르세요(파일 창 뒤 레이아웃 어긋남 방지).</summary>
        public static void Generate(SpriteSheetAsset sheet)
        {
            if (sheet == null)
            {
                return;
            }

            string className = SpriteEditorGui.ToIdentifier(sheet.name) + "Anims";
            string lastDirectory = EditorPrefs.GetString(LastPathKey, "Assets");
            string path = EditorUtility.SaveFilePanelInProject("애니메이션 이름 상수 생성", className, "cs", "생성할 파일 위치를 고르세요. 게임 코드가 asmdef 안에 있으면 그 폴더 안에 저장하세요.", lastDirectory);
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            EditorPrefs.SetString(LastPathKey, Path.GetDirectoryName(path)?.Replace('\\', '/'));
            string source = BuildSource(sheet, SpriteEditorGui.ToIdentifier(Path.GetFileNameWithoutExtension(path)));
            File.WriteAllText(path, source, new UTF8Encoding(false));
            AssetDatabase.ImportAsset(path);
            Debug.Log($"[SpriteAnimation] 이름 상수를 생성했습니다: {path}", AssetDatabase.LoadAssetAtPath<Object>(path));
        }

        /// <summary>상수 파일 내용을 만듭니다.</summary>
        public static string BuildSource(SpriteSheetAsset sheet, string className)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine($"// 이 파일은 스프라이트 시트 '{sheet.name}' 에서 생성했습니다. 직접 고치지 말고 시트를 고친 뒤 다시 생성하세요.");
            builder.AppendLine();
            builder.AppendLine($"public static class {className}");
            builder.AppendLine("{");

            HashSet<string> used = new HashSet<string> { className, "Events" };
            foreach (string name in SpriteEditorGui.GetClipNames(sheet))
            {
                builder.AppendLine($"    public const string {MakeName(name, used)} = \"{Escape(name)}\";");
            }

            List<string> events = SpriteEditorGui.GetEventNames(sheet);
            if (events.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("    public static class Events");
                builder.AppendLine("    {");
                HashSet<string> usedEvents = new HashSet<string> { "Events", className };
                foreach (string name in events)
                {
                    builder.AppendLine($"        public const string {MakeName(name, usedEvents)} = \"{Escape(name)}\";");
                }

                builder.AppendLine("    }");
            }

            builder.AppendLine("}");
            return builder.ToString();
        }

        #endregion

        #region Private Helpers

        //== 이름이 겹치면 숫자를 붙이고, C# 키워드면 @ 를 붙입니다.
        private static string MakeName(string name, HashSet<string> used)
        {
            string baseName = SpriteEditorGui.ToIdentifier(name);
            string result = baseName;
            for (int suffix = 2; !used.Add(result); suffix++)
            {
                result = baseName + suffix;
            }

            return Keywords.Contains(result) ? "@" + result : result;
        }

        private static string Escape(string text)
        {
            return text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");
        }

        #endregion
    }
}
