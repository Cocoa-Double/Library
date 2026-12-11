using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 에디터 가져오기용 작은 JSON 파서입니다. 객체는 키 순서를 지키는 목록, 배열은 List, 숫자는 double 로 읽습니다.
    /// </summary>
    /// <remarks>
    /// JsonUtility 는 키가 프레임 이름인 객체(TexturePacker, Aseprite 의 Hash 형식)를 읽지 못하고 순서도 보장하지 않아 따로 둡니다.
    /// </remarks>
    internal static class MiniJson
    {
        #region Nested Types

        /// <summary>키 순서를 지키는 JSON 객체.</summary>
        public sealed class JsonObject : List<KeyValuePair<string, object>>
        {
            /// <summary>키의 값. 없으면 null.</summary>
            public object Get(string key)
            {
                for (int i = 0; i < Count; i++)
                {
                    if (string.Equals(this[i].Key, key, StringComparison.Ordinal))
                    {
                        return this[i].Value;
                    }
                }

                return null;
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

            public bool Has(string key)
            {
                for (int i = 0; i < Count; i++)
                {
                    if (string.Equals(this[i].Key, key, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        #endregion

        #region Public API

        /// <summary>JSON 문자열을 읽습니다. 형식이 틀리면 FormatException 을 던집니다.</summary>
        public static object Parse(string text)
        {
            int index = 0;
            object value = ParseValue(text, ref index);
            SkipWhitespace(text, ref index);
            if (index < text.Length)
            {
                throw new FormatException($"JSON 끝에 남은 글자가 있습니다 ({index}).");
            }

            return value;
        }

        #endregion

        #region Private Helpers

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

                char escape = text[index++];
                switch (escape)
                {
                    case 'n': builder.Append('\n'); break;
                    case 't': builder.Append('\t'); break;
                    case 'r': builder.Append('\r'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'u':
                        if (index + 4 > text.Length)
                        {
                            throw new FormatException("\\u 뒤 글자가 모자랍니다.");
                        }

                        builder.Append((char)int.Parse(text.Substring(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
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

            return double.Parse(text.Substring(start, index - start), NumberStyles.Float, CultureInfo.InvariantCulture);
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
    }
}
