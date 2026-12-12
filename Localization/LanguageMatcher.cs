using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 기기 언어(SystemLanguage)를 언어 코드로 바꾸고, 원하는 코드와 가장 가까운 사용 가능 코드를 고릅니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Unity Localization 패키지에 의존하지 않는 순수 문자열 처리라 단위 테스트로 검증할 수 있습니다.
    /// 코드는 BCP 47 표기를 따릅니다. 언어는 소문자(ko), 문자 체계는 첫 글자만 대문자(Hans), 지역은 대문자(ES) 또는 숫자 세 자리(419)입니다.
    /// </para>
    /// <para>
    /// 중국어는 지역 코드로 쓰는 경우가 많아(zh-CN, zh-TW) 문자 체계 코드로 모읍니다. zh, cn, zh-CN, zh-SG 는 zh-Hans, hk, zh-TW, zh-HK, zh-MO 는 zh-Hant 입니다. tw 는 트위어(Twi)의 ISO 코드라 별칭으로 쓰지 않습니다.
    /// 그 밖의 지역에 문자 체계가 없는 중국어(zh-MY, zh-US)는 간체로 보고 zh-Hans 를 끼워 넣습니다(zh-MY → zh-Hans-MY).
    /// Android 의 옛 언어 코드(iw, in)와 노르웨이어(no)는 지역이 붙어 있어도 언어 부분을 현재 표준 코드(he, id, nb)로 바꿉니다(no-NO → nb-NO).
    /// </para>
    /// <para>모든 메서드는 메인 스레드가 아니어도 호출할 수 있습니다.</para>
    /// </remarks>
    public static class LanguageMatcher
    {
        #region Public API

        /// <summary>
        /// 기기 언어를 언어 코드로 바꿉니다. 대응하는 코드가 없거나 Unknown 이면 null 입니다.
        /// </summary>
        /// <remarks>
        /// SystemLanguage.Chinese 는 간체와 번체를 구분하지 못하는 옛 값이라 사용자가 더 많은 zh-Hans 로 봅니다.
        /// Hungarian 과 Hindi 는 Unity 6000.0 의 열거형 이름을 씁니다(옛 철자 Hugarian 은 같은 값의 폐기된 이름입니다).
        /// </remarks>
        public static string ToCode(SystemLanguage language)
        {
            switch (language)
            {
                case SystemLanguage.Korean: return "ko";
                case SystemLanguage.English: return "en";
                case SystemLanguage.Japanese: return "ja";
                case SystemLanguage.ChineseSimplified: return "zh-Hans";
                case SystemLanguage.ChineseTraditional: return "zh-Hant";
                case SystemLanguage.Chinese: return "zh-Hans";
                case SystemLanguage.French: return "fr";
                case SystemLanguage.German: return "de";
                case SystemLanguage.Spanish: return "es";
                case SystemLanguage.Portuguese: return "pt";
                case SystemLanguage.Russian: return "ru";
                case SystemLanguage.Ukrainian: return "uk";
                case SystemLanguage.Italian: return "it";
                case SystemLanguage.Turkish: return "tr";
                case SystemLanguage.Polish: return "pl";
                case SystemLanguage.Indonesian: return "id";
                case SystemLanguage.Thai: return "th";
                case SystemLanguage.Vietnamese: return "vi";
                case SystemLanguage.Arabic: return "ar";
                case SystemLanguage.Dutch: return "nl";
                case SystemLanguage.Swedish: return "sv";
                case SystemLanguage.Norwegian: return "nb";
                case SystemLanguage.Danish: return "da";
                case SystemLanguage.Finnish: return "fi";
                case SystemLanguage.Greek: return "el";
                case SystemLanguage.Czech: return "cs";
                case SystemLanguage.Romanian: return "ro";
                case SystemLanguage.Hebrew: return "he";
                case SystemLanguage.Bulgarian: return "bg";
                case SystemLanguage.Catalan: return "ca";
                case SystemLanguage.Slovak: return "sk";
                case SystemLanguage.Slovenian: return "sl";
                case SystemLanguage.Lithuanian: return "lt";
                case SystemLanguage.Latvian: return "lv";
                case SystemLanguage.Estonian: return "et";
                case SystemLanguage.Icelandic: return "is";
                case SystemLanguage.Belarusian: return "be";
                case SystemLanguage.Afrikaans: return "af";
                case SystemLanguage.Basque: return "eu";
                case SystemLanguage.Faroese: return "fo";
                case SystemLanguage.Hungarian: return "hu";
                case SystemLanguage.Hindi: return "hi";
                default: return null;
            }
        }

        /// <summary>
        /// 언어 코드를 BCP 47 표기로 정리합니다. 비어 있으면 null 입니다.
        /// </summary>
        /// <remarks>
        /// 앞뒤 공백을 지우고 '_' 를 '-' 로 바꾼 뒤 부분마다 대소문자를 맞춥니다. 예: "es_es" → "es-ES", "zh-hans" → "zh-Hans", "ES-419" → "es-419".
        /// 언어 부분의 옛 코드(iw, in, no)는 지역과 상관없이 바꾸고, 이어서 중국어 별칭을 문자 체계 코드로 바꿉니다(클래스 설명 참고).
        /// </remarks>
        public static string Normalize(string code)
        {
            if (code == null)
            {
                return null;
            }

            string trimmed = code.Trim();
            if (trimmed.Length == 0)
            {
                return null;
            }

            string[] parts = trimmed.Replace('_', '-').Split('-');
            StringBuilder builder = new StringBuilder(trimmed.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 0)
                {
                    //== "en--US" 처럼 빈 부분은 건너뜁니다.
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append('-');
                }

                AppendSubtag(builder, part, builder.Length == 0);
            }

            if (builder.Length == 0)
            {
                return null;
            }

            return ApplyAlias(builder.ToString());
        }

        /// <summary>
        /// desired 와 가장 가까운 코드를 available 에서 골라 available 에 적힌 그대로 돌려줍니다. 없으면 null 입니다.
        /// </summary>
        /// <remarks>
        /// <para>양쪽을 Normalize 한 뒤 비교하므로 "zh-CN" 을 찾으면 목록의 "zh-Hans" 를, "es_es" 를 찾으면 "es-ES" 를 고릅니다.</para>
        /// <para>
        /// 1. 정확히 같은 코드(대소문자 무시).
        /// 2. 같은 언어. 지역이 없는 코드("pt")를 먼저, 없으면 목록에서 먼저 나온 지역 변형("pt-BR")을 고릅니다. 그래서 "es" 는 "es-ES" 나 "es-419" 와, "pt-PT" 는 "pt-PT" 가 없을 때 "pt-BR" 과 맞습니다.
        /// 원하는 코드에 문자 체계가 있으면 같은 문자 체계의 후보를 먼저 고릅니다("sr-Latn-RS" 는 "sr-Cyrl" 보다 "sr-Latn").
        /// 중국어는 간체와 번체를 서로 읽기 어려워 문자 체계(Hans, Hant)까지 같아야 맞는 것으로 봅니다.
        /// </para>
        /// </remarks>
        public static string FindBest(string desired, IReadOnlyList<string> available)
        {
            if (available == null || available.Count == 0)
            {
                return null;
            }

            string wanted = Normalize(desired);
            if (wanted == null)
            {
                return null;
            }

            //== 1. 정확히 같은 코드
            for (int i = 0; i < available.Count; i++)
            {
                string candidate = Normalize(available[i]);
                if (candidate != null && string.Equals(candidate, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return available[i];
                }
            }

            //== 2. 같은 언어의 다른 지역
            int languageLength = GetLanguageLength(wanted);
            string script = GetScript(wanted);
            bool requiresScript = languageLength == 2 && string.Compare(wanted, 0, "zh", 0, 2, StringComparison.OrdinalIgnoreCase) == 0;

            //== 우선순위: 같은 문자 체계의 지역 없는 코드(sr-Latn) → 같은 문자 체계의 첫 변형(sr-Latn-BA) → 언어만 있는 코드(sr) → 첫 변형.
            //== 원하는 코드에 문자 체계가 없으면 앞의 두 단계는 비어 있습니다.
            string sameScriptBare = null;
            string sameScriptFirst = null;
            string bare = null;
            string firstVariant = null;
            int scriptBareLength = script != null ? languageLength + 1 + script.Length : -1;
            for (int i = 0; i < available.Count; i++)
            {
                string candidate = Normalize(available[i]);
                if (candidate == null || !HasLanguage(candidate, wanted, languageLength))
                {
                    continue;
                }

                string candidateScript = GetScript(candidate);
                bool sameScript = script != null && string.Equals(candidateScript, script, StringComparison.OrdinalIgnoreCase);
                if (requiresScript && !sameScript)
                {
                    continue;
                }

                if (sameScript)
                {
                    if (candidate.Length == scriptBareLength)
                    {
                        if (sameScriptBare == null)
                        {
                            sameScriptBare = available[i];
                        }
                    }
                    else if (sameScriptFirst == null)
                    {
                        sameScriptFirst = available[i];
                    }

                    continue;
                }

                if (candidate.Length == languageLength)
                {
                    if (bare == null)
                    {
                        bare = available[i];
                    }
                }
                else if (firstVariant == null)
                {
                    firstVariant = available[i];
                }
            }

            if (sameScriptBare != null)
            {
                return sameScriptBare;
            }

            if (sameScriptFirst != null)
            {
                return sameScriptFirst;
            }

            return bare ?? firstVariant;
        }

        #endregion

        #region Private Helpers

        //== 첫 부분은 언어(소문자), 이후 네 글자 알파벳은 문자 체계(Hans), 두 글자 알파벳은 지역(ES), 나머지(숫자 지역 419, 변형)는 소문자입니다.
        private static void AppendSubtag(StringBuilder builder, string part, bool isLanguage)
        {
            if (isLanguage)
            {
                builder.Append(MapLegacyLanguage(part.ToLowerInvariant()));
                return;
            }

            if (part.Length == 4 && IsAllLetters(part))
            {
                builder.Append(char.ToUpperInvariant(part[0]));
                builder.Append(part.Substring(1).ToLowerInvariant());
                return;
            }

            if (part.Length == 2 && IsAllLetters(part))
            {
                builder.Append(part.ToUpperInvariant());
                return;
            }

            builder.Append(part.ToLowerInvariant());
        }

        private static bool IsAllLetters(string part)
        {
            for (int i = 0; i < part.Length; i++)
            {
                char c = part[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')))
                {
                    return false;
                }
            }

            return true;
        }

        //== 옛 언어 코드를 현재 표준 코드로 바꿉니다. 언어 부분에만 적용하므로 지역이 붙어 있어도 바뀝니다(iw-IL → he-IL).
        private static string MapLegacyLanguage(string language)
        {
            switch (language)
            {
                case "iw":
                    return "he";
                case "in":
                    return "id";
                case "no":
                    return "nb";
                default:
                    return language;
            }
        }

        //== 표기를 맞춘 뒤에 비교하므로 대소문자는 정해진 형태만 확인하면 됩니다.
        private static string ApplyAlias(string code)
        {
            switch (code)
            {
                case "zh":
                case "cn":
                case "zh-CN":
                case "zh-SG":
                    return "zh-Hans";
                case "hk":
                case "zh-TW":
                case "zh-HK":
                case "zh-MO":
                    return "zh-Hant";
            }

            //== 문자 체계 없이 다른 지역이 붙은 중국어(zh-MY, zh-US)는 간체로 보고 문자 체계를 끼워 넣습니다.
            if (code.Length > 3 && code[0] == 'z' && code[1] == 'h' && code[2] == '-' && GetScript(code) == null)
            {
                return string.Concat("zh-Hans", code.Substring(2));
            }

            return code;
        }

        private static int GetLanguageLength(string code)
        {
            int dash = code.IndexOf('-');
            return dash < 0 ? code.Length : dash;
        }

        //== 두 번째 부분이 네 글자면 문자 체계입니다. 없으면 null 입니다.
        private static string GetScript(string code)
        {
            int start = code.IndexOf('-');
            if (start < 0)
            {
                return null;
            }

            int end = code.IndexOf('-', start + 1);
            int length = (end < 0 ? code.Length : end) - start - 1;
            return length == 4 ? code.Substring(start + 1, 4) : null;
        }

        //== candidate 의 언어 부분이 wanted 의 언어 부분(앞 languageLength 글자)과 같은지 할당 없이 확인합니다.
        private static bool HasLanguage(string candidate, string wanted, int languageLength)
        {
            if (candidate.Length < languageLength)
            {
                return false;
            }

            if (candidate.Length > languageLength && candidate[languageLength] != '-')
            {
                return false;
            }

            return string.Compare(candidate, 0, wanted, 0, languageLength, StringComparison.OrdinalIgnoreCase) == 0;
        }

        #endregion
    }
}
