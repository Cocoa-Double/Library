using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 색 바꾸기 규칙을 프레임 픽셀에 적용하는 순수 계산입니다. 에셋 데이터베이스를 쓰지 않아 테스트와 미리보기에서 그대로 씁니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 한 픽셀은 규칙을 위에서부터 보고 처음 맞는 규칙 하나만 적용합니다. 맞는지 판단은 언제나 원본 색으로 하므로, 앞 규칙이 바꾼 색이 뒤 규칙에 다시 걸리지 않습니다.
    /// 알파는 원본 그대로 두고 RGB 만 바꿉니다. 완전히 투명한 픽셀은 건너뜁니다.
    /// </para>
    /// <para>
    /// 좌표: 픽셀 배열은 왼쪽 아래 행부터입니다(Unity 텍스처와 같음). 영역은 피벗에서 떨어진 픽셀이며, 픽셀 (x, y) 의 가운데 (x + 0.5 - pivot.x, y + 0.5 - pivot.y) 가
    /// 사각형 [xMin, xMax) × [yMin, yMax) 안이면 들어간 것으로 봅니다. 피벗이 정수면 "피벗 칸이 0" 인 정수 좌표와 같습니다.
    /// </para>
    /// </remarks>
    public static class SpriteColorSwap
    {
        #region Public API - Filter

        /// <summary>
        /// 프레임 이름이 패턴 목록에 맞는지. 쉼표로 나눈 패턴 중 ! 로 시작하지 않는 것 하나라도 맞고(없으면 모두 맞음), ! 패턴에는 하나도 맞지 않아야 합니다.
        /// 비어 있거나 null 이면 언제나 맞습니다. 대소문자를 구분합니다.
        /// </summary>
        public static bool MatchesFrame(string filter, string frameName)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                return true;
            }

            frameName = frameName ?? string.Empty;
            bool hasInclude = false;
            bool included = false;
            string[] parts = filter.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0)
                {
                    continue;
                }

                if (part[0] == '!')
                {
                    if (Glob(part.Substring(1).Trim(), frameName))
                    {
                        return false;
                    }

                    continue;
                }

                hasInclude = true;
                included |= Glob(part, frameName);
            }

            return !hasInclude || included;
        }

        /// <summary>* (아무 글자 여러 개), ? (한 글자) 를 쓰는 이름 패턴 비교.</summary>
        private static bool Glob(string pattern, string text)
        {
            int p = 0;
            int t = 0;
            int star = -1;
            int mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == text[t]))
                {
                    p++;
                    t++;
                }
                else if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    mark = t;
                }
                else if (star >= 0)
                {
                    //== 마지막 * 가 한 글자 더 먹은 것으로 보고 다시 맞춥니다.
                    p = star + 1;
                    t = ++mark;
                }
                else
                {
                    return false;
                }
            }

            while (p < pattern.Length && pattern[p] == '*')
            {
                p++;
            }

            return p == pattern.Length;
        }

        #endregion

        #region Public API - Region

        /// <summary>
        /// 피벗 기준 좌표의 픽셀 가운데(cx, cy)가 규칙의 영역 조건을 통과하는지.
        /// </summary>
        /// <remarks>
        /// 포함 영역(exclude 가 꺼진 영역)이 하나도 없는 규칙은 프레임 전체가 대상입니다. 포함 영역이 있는 규칙은 이 프레임에 쓰이는(프레임 패턴이 맞는) 포함 영역 안이어야 하며,
        /// 그런 포함 영역이 이 프레임에 하나도 없으면 이 프레임은 대상이 아닙니다(전체로 넓어지지 않음). 이 프레임에 쓰이는 제외 영역 안은 언제나 빠집니다.
        /// </remarks>
        public static bool InRegions(List<SpriteColorRegion> regions, string frameName, float cx, float cy)
        {
            if (regions == null || regions.Count == 0)
            {
                return true;
            }

            bool hasInclude = false;
            bool included = false;
            for (int i = 0; i < regions.Count; i++)
            {
                SpriteColorRegion region = regions[i];
                if (region == null)
                {
                    continue;
                }

                if (!region.exclude)
                {
                    hasInclude = true;
                }

                if (!MatchesFrame(region.frameFilter, frameName))
                {
                    continue;
                }

                bool inside = Contains(region.rect, cx, cy);
                if (region.exclude)
                {
                    if (inside)
                    {
                        return false;
                    }

                    continue;
                }

                included |= inside;
            }

            return !hasInclude || included;
        }

        /// <summary>사각형 [xMin, xMax) × [yMin, yMax) 안인지. 너비나 높이가 0 이하면 아무것도 담지 않습니다.</summary>
        public static bool Contains(RectInt rect, float x, float y)
        {
            return rect.width > 0 && rect.height > 0 && x >= rect.xMin && x < rect.xMax && y >= rect.yMin && y < rect.yMax;
        }

        #endregion

        #region Public API - Color

        /// <summary>RGB 가 채널마다 tolerance 이하로 다르면 true. 알파는 보지 않습니다.</summary>
        public static bool SameColor(Color32 a, Color32 b, int tolerance)
        {
            if (tolerance <= 0)
            {
                return a.r == b.r && a.g == b.g && a.b == b.b;
            }

            return Math.Abs(a.r - b.r) <= tolerance && Math.Abs(a.g - b.g) <= tolerance && Math.Abs(a.b - b.b) <= tolerance;
        }

        /// <summary>규칙의 대응표에서 처음 맞는 줄의 to 색. 맞는 줄이 없으면 false.</summary>
        private static bool TryMapColor(SpriteColorSwapRule rule, Color32 color, out Color32 mapped)
        {
            mapped = color;
            if (rule?.colors == null)
            {
                return false;
            }

            int tolerance = Mathf.Clamp(rule.tolerance, 0, 255);
            for (int i = 0; i < rule.colors.Count; i++)
            {
                SpriteColorPair pair = rule.colors[i];
                if (pair != null && SameColor(color, pair.from, tolerance))
                {
                    mapped = new Color32(pair.to.r, pair.to.g, pair.to.b, color.a);
                    return true;
                }
            }

            return false;
        }

        /// <summary>"#7cb4d2", "7cb4d2" 같은 16 진수 색을 읽습니다. 알파는 255 입니다.</summary>
        public static bool TryParseHex(string text, out Color32 color)
        {
            color = new Color32(0, 0, 0, 255);
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            string hex = text.Trim().TrimStart('#');
            if (hex.Length != 6)
            {
                return false;
            }

            if (!byte.TryParse(hex.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
                || !byte.TryParse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
                || !byte.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                return false;
            }

            color = new Color32(r, g, b, 255);
            return true;
        }

        /// <summary>색을 "7cb4d2" 처럼 소문자 16 진수로 씁니다(알파 제외).</summary>
        public static string ToHex(Color32 color)
        {
            return color.r.ToString("x2") + color.g.ToString("x2") + color.b.ToString("x2");
        }

        #endregion

        #region Public API - Apply

        /// <summary>
        /// 프레임 하나의 픽셀(왼쪽 아래 행부터, width × height)에 규칙을 적용합니다. 바뀐 픽셀 수를 돌려줍니다.
        /// </summary>
        /// <param name="pivot">프레임 왼쪽 아래에서 피벗까지의 픽셀(스프라이트의 pivot 과 같음).</param>
        /// <remarks>
        /// 결과는 InRegions·TryMapColor 를 픽셀마다 부른 것과 같지만, 시작할 때 규칙마다 이 프레임에 쓰이는 영역만 골라 두고(픽셀 루프는 사각형 검사만)
        /// 허용 오차가 0 인 대응표는 RGB 사전으로 찾습니다.
        /// </remarks>
        public static int Apply(List<SpriteColorSwapRule> rules, string frameName, Color32[] pixels, int width, int height, Vector2 pivot)
        {
            if (rules == null || pixels == null)
            {
                return 0;
            }

            List<PreparedRule> active = null;
            for (int i = 0; i < rules.Count; i++)
            {
                PreparedRule prepared = PreparedRule.Create(rules[i], frameName);
                if (prepared != null)
                {
                    active = active ?? new List<PreparedRule>();
                    active.Add(prepared);
                }
            }

            if (active == null)
            {
                return 0;
            }

            int changed = 0;
            for (int y = 0; y < height; y++)
            {
                float cy = y + 0.5f - pivot.y;
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    Color32 source = pixels[row + x];
                    if (source.a == 0)
                    {
                        continue;
                    }

                    float cx = x + 0.5f - pivot.x;
                    for (int r = 0; r < active.Count; r++)
                    {
                        PreparedRule rule = active[r];
                        if (!rule.TryMap(source, out Color32 mapped) || !rule.InRegions(cx, cy))
                        {
                            continue;
                        }

                        if (mapped.r != source.r || mapped.g != source.g || mapped.b != source.b)
                        {
                            pixels[row + x] = mapped;
                            changed++;
                        }

                        break;
                    }
                }
            }

            return changed;
        }

        /// <summary>
        /// 픽셀에서 쓰인 색(알파 0 제외)을 개수와 함께 모읍니다. 키는 RGB(0xRRGGBB)입니다. 인스펙터의 색 뽑기 도우미가 씁니다.
        /// </summary>
        public static void CountColors(Color32[] pixels, int x0, int y0, int width, int height, int stride, Dictionary<int, int> counts)
        {
            for (int y = 0; y < height; y++)
            {
                int row = (y0 + y) * stride + x0;
                for (int x = 0; x < width; x++)
                {
                    Color32 color = pixels[row + x];
                    if (color.a == 0)
                    {
                        continue;
                    }

                    int key = (color.r << 16) | (color.g << 8) | color.b;
                    counts.TryGetValue(key, out int count);
                    counts[key] = count + 1;
                }
            }
        }

        #endregion

        #region Nested Types

        //== 프레임 하나에 대해 미리 고른 규칙. 영역은 이 프레임에 쓰이는 것만 담고, 허용 오차 0 이면 대응표를 RGB 사전으로 바꿉니다.
        private sealed class PreparedRule
        {
            private readonly SpriteColorSwapRule _rule;
            private readonly int _tolerance;
            private readonly Dictionary<int, Color32> _exact;
            private readonly List<RectInt> _includes = new List<RectInt>();
            private readonly List<RectInt> _excludes = new List<RectInt>();
            private readonly bool _hasInclude;

            private PreparedRule(SpriteColorSwapRule rule, string frameName, out bool isTarget)
            {
                _rule = rule;
                _tolerance = Mathf.Clamp(rule.tolerance, 0, 255);
                if (_tolerance == 0)
                {
                    _exact = new Dictionary<int, Color32>();
                    foreach (SpriteColorPair pair in rule.colors)
                    {
                        int key = pair != null ? (pair.from.r << 16) | (pair.from.g << 8) | pair.from.b : -1;
                        if (pair != null && !_exact.ContainsKey(key))
                        {
                            _exact.Add(key, pair.to);
                        }
                    }
                }

                if (rule.regions != null)
                {
                    foreach (SpriteColorRegion region in rule.regions)
                    {
                        if (region == null)
                        {
                            continue;
                        }

                        _hasInclude |= !region.exclude;
                        if (MatchesFrame(region.frameFilter, frameName))
                        {
                            (region.exclude ? _excludes : _includes).Add(region.rect);
                        }
                    }
                }

                //== 포함 영역이 있는 규칙인데 이 프레임에 쓰이는 포함 영역이 없으면 이 프레임은 대상이 아닙니다(InRegions 와 같은 규칙).
                isTarget = !_hasInclude || _includes.Count > 0;
            }

            public static PreparedRule Create(SpriteColorSwapRule rule, string frameName)
            {
                if (rule == null || !rule.enabled || rule.colors == null || rule.colors.Count == 0 || !MatchesFrame(rule.frameFilter, frameName))
                {
                    return null;
                }

                PreparedRule prepared = new PreparedRule(rule, frameName, out bool isTarget);
                return isTarget ? prepared : null;
            }

            public bool TryMap(Color32 color, out Color32 mapped)
            {
                if (_exact == null)
                {
                    return TryMapColor(_rule, color, out mapped);
                }

                if (_exact.TryGetValue((color.r << 16) | (color.g << 8) | color.b, out Color32 to))
                {
                    mapped = new Color32(to.r, to.g, to.b, color.a);
                    return true;
                }

                mapped = color;
                return false;
            }

            public bool InRegions(float cx, float cy)
            {
                for (int i = 0; i < _excludes.Count; i++)
                {
                    if (Contains(_excludes[i], cx, cy))
                    {
                        return false;
                    }
                }

                if (!_hasInclude)
                {
                    return true;
                }

                for (int i = 0; i < _includes.Count; i++)
                {
                    if (Contains(_includes[i], cx, cy))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        #endregion
    }
}
