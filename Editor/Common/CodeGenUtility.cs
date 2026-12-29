using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Cocoa.Lib.Editor
{
    /// <summary>
    /// C# 코드 생성기들이 함께 쓰는 도구입니다. 식별자 정제, 키워드 확인, 문자열 리터럴·XML 주석 이스케이프, 바뀐 파일만 쓰기를 한곳에 둡니다.
    /// </summary>
    internal static class CodeGenUtility
    {
        #region Static Fields

        //== 예약어는 모두 소문자라 "Class" 나 "Default" 는 그대로 통과합니다. 문맥 키워드(var, value 등)는 식별자로 쓸 수 있어 넣지 않습니다.
        private static readonly HashSet<string> _keywords = new HashSet<string>
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
            "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
            "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
            "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
            "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
            "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
            "using", "virtual", "void", "volatile", "while"
        };

        //== 생성 파일은 BOM 없이 씁니다. BOM 이 섞이면 같은 내용도 다르게 비교되어 다시 쓰게 됩니다.
        private static readonly UTF8Encoding _utf8NoBom = new UTF8Encoding(false);

        #endregion

        #region Public API - Identifiers

        /// <summary>C# 예약어인지 확인합니다(대소문자 구분).</summary>
        public static bool IsKeyword(string name)
        {
            return name != null && _keywords.Contains(name);
        }

        /// <summary>예약어면 앞에 '@' 를 붙입니다. 예: class → @class</summary>
        public static string EscapeKeyword(string identifier)
        {
            return IsKeyword(identifier) ? "@" + identifier : identifier;
        }

        /// <summary>
        /// 영숫자와 '_' 외의 문자를 '_' 로 바꾸고, 비었거나 숫자로 시작하면 '_' 를 앞에 붙입니다. 예약어는 따로 처리하지 않습니다.
        /// 예: "New Item" → "New_Item", "1st" → "_1st", "" → "_"
        /// </summary>
        public static string ToIdentifier(string raw)
        {
            StringBuilder builder = new StringBuilder((raw?.Length ?? 0) + 1);
            if (raw != null)
            {
                foreach (char c in raw)
                {
                    builder.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
                }
            }

            return PrefixIfInvalidStart(builder);
        }

        /// <summary>
        /// 영숫자만 남기고 구분 기호('_' 포함) 다음 글자와 첫 글자를 대문자로 바꿔 이어 붙입니다. 비었거나 숫자로 시작하면 '_' 를 앞에 붙입니다.
        /// 예: "run_fast" → "RunFast", "hit-2" → "Hit2", "3d" → "_3d"
        /// </summary>
        public static string ToPascalIdentifier(string raw)
        {
            StringBuilder builder = new StringBuilder((raw?.Length ?? 0) + 1);
            bool upper = true;
            if (raw != null)
            {
                foreach (char c in raw)
                {
                    if (char.IsLetterOrDigit(c))
                    {
                        builder.Append(upper ? char.ToUpperInvariant(c) : c);
                        upper = false;
                    }
                    else
                    {
                        upper = true;
                    }
                }
            }

            return PrefixIfInvalidStart(builder);
        }

        /// <summary>used 에 없는 이름을 돌려주고 used 에 넣습니다. 겹치면 baseName2, baseName3 ... 을 씁니다.</summary>
        public static string MakeUnique(string baseName, ISet<string> used)
        {
            string name = baseName;
            for (int suffix = 2; !used.Add(name); suffix++)
            {
                name = baseName + suffix;
            }

            return name;
        }

        #endregion

        #region Public API - Escaping

        /// <summary>"..." 안에 넣을 수 있게 역슬래시, 큰따옴표, 줄바꿈(\r \n)과 탭을 이스케이프합니다.</summary>
        public static string EscapeStringLiteral(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t");
        }

        /// <summary>/// 주석 한 줄에 넣을 수 있게 &amp; &lt; &gt; 를 바꾸고 줄바꿈은 공백으로 바꿉니다.</summary>
        public static string EscapeXmlDoc(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            return text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", " ").Replace("\n", " ");
        }

        #endregion

        #region Public API - Files

        /// <summary>
        /// 내용이 다를 때만 UTF-8(BOM 없음)로 씁니다. 폴더가 없으면 만듭니다. 쓴 경우 true 이고 writtenPaths 에 '/' 구분 경로를 넣습니다.
        /// </summary>
        /// <remarks>파일 시각만 바뀌어도 Unity 가 다시 컴파일하므로 같은 내용은 건너뜁니다.</remarks>
        public static bool WriteIfChanged(string path, string content, ICollection<string> writtenPaths = null)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (File.Exists(path) && File.ReadAllText(path) == content)
            {
                return false;
            }

            File.WriteAllText(path, content, _utf8NoBom);
            writtenPaths?.Add(path.Replace('\\', '/'));
            return true;
        }

        #endregion

        #region Private Helpers

        private static string PrefixIfInvalidStart(StringBuilder builder)
        {
            if (builder.Length == 0 || char.IsDigit(builder[0]))
            {
                builder.Insert(0, '_');
            }

            return builder.ToString();
        }

        #endregion
    }
}
