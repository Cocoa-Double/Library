using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Cocoa.Lib.Editor
{
    /// <summary>
    /// 에디터 도구용 작은 JSON 파서/작성기입니다. 객체는 키 순서를 지키는 <see cref="JsonObject"/>, 배열은 List{object}, 숫자는 double 로 읽습니다.
    /// </summary>
    /// <remarks>
    /// JsonUtility 는 키가 프레임 이름인 객체(TexturePacker, Aseprite 의 Hash 형식)나 Google Sheets 의 문자열 2차원 배열처럼
    /// 대응할 직렬화 클래스를 만들 수 없는 응답을 읽지 못하고 순서도 보장하지 않아 따로 둡니다.
    /// 형식이 틀리면 위치를 담은 FormatException 을 던집니다. 숫자는 항상 InvariantCulture 로 읽고 씁니다.
    /// </remarks>
    internal static class EditorJson
    {
        #region Nested Types

        /// <summary>키 순서를 지키는 JSON 객체. 같은 키가 여러 번 나오면 Get 은 처음 것을 돌려줍니다.</summary>
        public sealed class JsonObject : List<KeyValuePair<string, object>>
        {
            /// <summary>키의 값. 없으면 null.</summary>
            public object Get(string key)
            {
                TryGetValue(key, out object value);
                return value;
            }

            /// <summary>키가 있으면 true 와 값을 돌려줍니다.</summary>
            public bool TryGetValue(string key, out object value)
            {
                for (int i = 0; i < Count; i++)
                {
                    if (string.Equals(this[i].Key, key, StringComparison.Ordinal))
                    {
                        value = this[i].Value;
                        return true;
                    }
                }

                value = null;
                return false;
            }

            public bool Has(string key)
            {
                return TryGetValue(key, out _);
            }

            public JsonObject GetObject(string key)
            {
                return Get(key) as JsonObject;
            }

            public List<object> GetArray(string key)
            {
                return Get(key) as List<object>;
            }

            public string GetString(string key)
            {
                return Get(key) as string;
            }

            public double GetNumber(string key, double fallback = 0d)
            {
                return Get(key) is double value ? value : fallback;
            }

            public bool GetBool(string key, bool fallback = false)
            {
                return Get(key) is bool value ? value : fallback;
            }

            /// <summary>키 순서대로 추가합니다. 이미 있으면 값을 바꿉니다.</summary>
            public void Set(string key, object value)
            {
                for (int i = 0; i < Count; i++)
                {
                    if (string.Equals(this[i].Key, key, StringComparison.Ordinal))
                    {
                        this[i] = new KeyValuePair<string, object>(key, value);
                        return;
                    }
                }

                Add(new KeyValuePair<string, object>(key, value));
            }
        }

        #endregion

        #region Public API

        /// <summary>JSON 문자열을 읽습니다. 형식이 틀리거나 비어 있으면 FormatException 을 던집니다.</summary>
        public static object Parse(string text)
        {
            if (text == null)
            {
                throw new FormatException("JSON 이 비어 있습니다.");
            }

            int index = 0;
            object value = ParseValue(text, ref index);
            SkipWhitespace(text, ref index);
            if (index < text.Length)
            {
                throw new FormatException($"JSON 끝에 남은 글자가 있습니다 ({index}).");
            }

            return value;
        }

        /// <summary>
        /// 값을 JSON 문자열로 씁니다. JsonObject / IDictionary{string,object} / IList / string / bool / 숫자 / null 을 지원합니다.
        /// pretty 면 두 칸 들여쓰기와 줄바꿈(\n)을 넣습니다.
        /// </summary>
        public static string Serialize(object value, bool pretty = false)
        {
            StringBuilder builder = new StringBuilder();
            WriteValue(builder, value, pretty, 0);
            return builder.ToString();
        }

        #endregion

        #region Private Helpers - Parse

        private static object ParseValue(string text, ref int index)
        {
            SkipWhitespace(text, ref index);
            if (index >= text.Length)
            {
                throw new FormatException("JSON 이 갑자기 끝났습니다.");
            }

            char c = text[index];
            switch (c)
            {
                case '{':
                    return ParseObject(text, ref index);
                case '[':
                    return ParseArray(text, ref index);
                case '"':
                    return ParseString(text, ref index);
                case 't':
                    Expect(text, ref index, "true");
                    return true;
                case 'f':
                    Expect(text, ref index, "false");
                    return false;
                case 'n':
                    Expect(text, ref index, "null");
                    return null;
                default:
                    return ParseNumber(text, ref index);
            }
        }

        private static JsonObject ParseObject(string text, ref int index)
        {
            JsonObject result = new JsonObject();
            index++;
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == '}')
            {
                index++;
                return result;
            }

            while (true)
            {
                SkipWhitespace(text, ref index);
                if (index >= text.Length || text[index] != '"')
                {
                    throw new FormatException($"객체 키가 와야 합니다 ({index}).");
                }

                string key = ParseString(text, ref index);
                SkipWhitespace(text, ref index);
                if (index >= text.Length || text[index] != ':')
                {
                    throw new FormatException($"':' 가 와야 합니다 ({index}).");
                }

                index++;
                result.Add(new KeyValuePair<string, object>(key, ParseValue(text, ref index)));
                SkipWhitespace(text, ref index);
                if (index < text.Length && text[index] == ',')
                {
                    index++;
                    continue;
                }

                if (index < text.Length && text[index] == '}')
                {
                    index++;
                    return result;
                }

                throw new FormatException($"',' 나 '}}' 가 와야 합니다 ({index}).");
            }
        }

        private static List<object> ParseArray(string text, ref int index)
        {
            List<object> result = new List<object>();
            index++;
            SkipWhitespace(text, ref index);
            if (index < text.Length && text[index] == ']')
            {
                index++;
                return result;
            }

            while (true)
            {
                result.Add(ParseValue(text, ref index));
                SkipWhitespace(text, ref index);
                if (index < text.Length && text[index] == ',')
                {
                    index++;
                    continue;
                }

                if (index < text.Length && text[index] == ']')
                {
                    index++;
                    return result;
                }

                throw new FormatException($"',' 나 ']' 가 와야 합니다 ({index}).");
            }
        }

        private static string ParseString(string text, ref int index)
        {
            StringBuilder builder = new StringBuilder();
            index++;
            while (index < text.Length)
            {
                char c = text[index++];
                if (c == '"')
                {
                    return builder.ToString();
                }

                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }

                if (index >= text.Length)
                {
                    break;
                }

                //== '"', '\\', '/' 와 알 수 없는 이스케이프는 글자를 그대로 넣습니다.
                char escape = text[index++];
                switch (escape)
                {
                    case 'n': builder.Append('\n'); break;
                    case 't': builder.Append('\t'); break;
                    case 'r': builder.Append('\r'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'u':
                        if (index + 4 > text.Length
                            || !int.TryParse(text.Substring(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                        {
                            throw new FormatException($"\\u 뒤에 16진수 네 글자가 와야 합니다 ({index}).");
                        }

                        builder.Append((char)code);
                        index += 4;
                        break;
                    default:
                        builder.Append(escape);
                        break;
                }
            }

            throw new FormatException("문자열이 닫히지 않았습니다.");
        }

        private static double ParseNumber(string text, ref int index)
        {
            int start = index;
            while (index < text.Length && "+-0123456789.eE".IndexOf(text[index]) >= 0)
            {
                index++;
            }

            if (start == index)
            {
                throw new FormatException($"알 수 없는 글자 '{text[index]}' ({index}).");
            }

            string number = text.Substring(start, index - start);
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                throw new FormatException($"숫자 형식이 아닙니다: '{number}' ({start}).");
            }

            return value;
        }

        private static void Expect(string text, ref int index, string word)
        {
            if (string.CompareOrdinal(text, index, word, 0, word.Length) != 0)
            {
                throw new FormatException($"'{word}' 가 와야 합니다 ({index}).");
            }

            index += word.Length;
        }

        private static void SkipWhitespace(string text, ref int index)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }
        }

        #endregion

        #region Private Helpers - Write

        private static void WriteValue(StringBuilder builder, object value, bool pretty, int depth)
        {
            switch (value)
            {
                case null:
                    builder.Append("null");
                    break;
                case string text:
                    WriteString(builder, text);
                    break;
                case bool flag:
                    builder.Append(flag ? "true" : "false");
                    break;
                case double number:
                    WriteNumber(builder, number, number.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case float number:
                    WriteNumber(builder, number, number.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case IFormattable number when IsInteger(value):
                    builder.Append(number.ToString(null, CultureInfo.InvariantCulture));
                    break;
                case JsonObject obj:
                    WriteObject(builder, obj, pretty, depth);
                    break;
                case IDictionary<string, object> dictionary:
                    WriteObject(builder, dictionary, pretty, depth);
                    break;
                case IList list:
                    WriteArray(builder, list, pretty, depth);
                    break;
                default:
                    throw new ArgumentException($"JSON 으로 쓸 수 없는 타입입니다: {value.GetType().FullName}");
            }
        }

        private static void WriteObject(StringBuilder builder, IEnumerable<KeyValuePair<string, object>> pairs, bool pretty, int depth)
        {
            builder.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, object> pair in pairs)
            {
                builder.Append(first ? string.Empty : ",");
                first = false;
                NewLine(builder, pretty, depth + 1);
                WriteString(builder, pair.Key);
                builder.Append(pretty ? ": " : ":");
                WriteValue(builder, pair.Value, pretty, depth + 1);
            }

            if (!first)
            {
                NewLine(builder, pretty, depth);
            }

            builder.Append('}');
        }

        private static void WriteArray(StringBuilder builder, IList list, bool pretty, int depth)
        {
            builder.Append('[');
            for (int i = 0; i < list.Count; i++)
            {
                builder.Append(i == 0 ? string.Empty : ",");
                NewLine(builder, pretty, depth + 1);
                WriteValue(builder, list[i], pretty, depth + 1);
            }

            if (list.Count > 0)
            {
                NewLine(builder, pretty, depth);
            }

            builder.Append(']');
        }

        private static void WriteString(StringBuilder builder, string text)
        {
            builder.Append('"');
            foreach (char c in text)
            {
                switch (c)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    case '\b': builder.Append("\\b"); break;
                    case '\f': builder.Append("\\f"); break;
                    default:
                        if (c < ' ')
                        {
                            builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            builder.Append(c);
                        }

                        break;
                }
            }

            builder.Append('"');
        }

        //== JSON 에는 NaN 과 무한대가 없어 null 로 씁니다. "R" 은 다시 읽었을 때 같은 값을 보장합니다.
        private static void WriteNumber(StringBuilder builder, double number, string text)
        {
            builder.Append(double.IsNaN(number) || double.IsInfinity(number) ? "null" : text);
        }

        private static bool IsInteger(object value)
        {
            return value is int || value is long || value is short || value is byte
                   || value is uint || value is ulong || value is ushort || value is sbyte || value is decimal;
        }

        private static void NewLine(StringBuilder builder, bool pretty, int depth)
        {
            if (pretty)
            {
                builder.Append('\n').Append(' ', depth * 2);
            }
        }

        #endregion
    }
}
