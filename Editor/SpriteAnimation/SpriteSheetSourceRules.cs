using System;
using System.Collections.Generic;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 시트 하나에 여러 원본을 합칠 때의 순수 규칙입니다. 에셋 데이터베이스를 쓰지 않아 단위 테스트로 확인할 수 있습니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 이름 충돌: 프레임 이름과 원본이 만드는 애니메이션 이름(JSON 태그, GIF·격자 애니메이션)은 시트 전체에서 하나여야 합니다.
    /// 서로 다른 원본에서 같은 이름이 나오면 굽기를 멈추고 어느 원본끼리 겹치는지 알립니다. 한 원본 안의 겹침은 그 원본 종류의 예전 규칙을 따릅니다.
    /// </para>
    /// <para>
    /// 사라진 애니메이션 정리: 전에 원본들이 만든 이름(모든 원본의 기록을 합친 것) 가운데 이번에 어느 원본도 만들지 않은 이름만 지울 후보입니다.
    /// 그래서 한 원본의 태그가 사라져도 같은 이름을 다른 원본이 만들면 지우지 않고, 원본 사이에서 옮겨 간 이름도 남습니다.
    /// </para>
    /// </remarks>
    public static class SpriteSheetSourceRules
    {
        #region Public API

        /// <summary>
        /// 원본끼리 겹치는 프레임 이름을 찾습니다. 없으면 null, 있으면 첫 겹침의 안내 글입니다. 한 원본 안의 겹침은 보지 않습니다.
        /// 스프라이트 하위 에셋 이름은 프레임 이름의 '/' 를 '.' 로 바꾼 것이므로 그 기준으로 비교합니다("run/a" 와 "run.a" 도 겹침).
        /// </summary>
        /// <param name="labels">원본마다의 표시 이름(예: "원본 1 (JSON 'a.json')").</param>
        /// <param name="namesPerSource">원본마다 만든 프레임 이름.</param>
        public static string FindFrameConflict(IList<string> labels, IList<IList<string>> namesPerSource)
        {
            int index = FindConflict(namesPerSource, true, out string name, out int first);
            return index < 0
                ? null
                : $"프레임 이름 '{name}' 이 {labels[first]} 와 {labels[index]} 에서 겹칩니다. 한쪽 원본의 프레임 이름(파일·JSON 프레임·애니메이션 이름)을 바꾸세요.";
        }

        /// <summary>
        /// 원본끼리 겹치는 애니메이션 이름(JSON 태그, GIF·격자 애니메이션)을 찾습니다. 없으면 null, 있으면 첫 겹침의 안내 글입니다.
        /// </summary>
        public static string FindClipConflict(IList<string> labels, IList<IList<string>> namesPerSource)
        {
            int index = FindConflict(namesPerSource, false, out string name, out int first);
            return index < 0
                ? null
                : $"애니메이션 이름 '{name}' 을 {labels[first]} 와 {labels[index]} 가 함께 만듭니다. 한쪽의 태그나 애니메이션 이름을 바꾸세요.";
        }

        /// <summary>
        /// 이전에 만든 이름 가운데 이번에 아무 원본도 만들지 않은 이름(처음 나온 순서, 중복 없음). 지울 후보이며, 타임라인 소유 등은 부른 쪽이 더 거릅니다.
        /// </summary>
        /// <param name="previousPerSource">원본마다 이전 기록. null 항목은 건너뜁니다.</param>
        /// <param name="current">이번에 원본들이 만든(또는 계속 맡은) 모든 이름.</param>
        public static List<string> FindVanished(IEnumerable<IEnumerable<string>> previousPerSource, ICollection<string> current)
        {
            List<string> vanished = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (IEnumerable<string> previous in previousPerSource)
            {
                if (previous == null)
                {
                    continue;
                }

                foreach (string name in previous)
                {
                    if (!string.IsNullOrEmpty(name) && seen.Add(name) && !current.Contains(name))
                    {
                        vanished.Add(name);
                    }
                }
            }

            return vanished;
        }

        /// <summary>
        /// TexturePacker Multipack 의 meta.related_multi_packs 항목을 프로젝트 경로로 바꿉니다. JSON 기준 상대 경로이며, "Assets/" 나 "Packages/" 로 시작하면 그대로 씁니다.
        /// 첫 JSON 자신과 겹치는 항목, 빈 항목은 뺍니다. 순서는 그대로입니다.
        /// </summary>
        public static List<string> ResolveRelatedPaths(string jsonPath, IList<string> related)
        {
            List<string> result = new List<string>();
            if (related == null || string.IsNullOrEmpty(jsonPath))
            {
                return result;
            }

            string self = NormalizePath(jsonPath);
            string directory = GetDirectory(self);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal) { self };
            foreach (string item in related)
            {
                if (string.IsNullOrEmpty(item))
                {
                    continue;
                }

                string path = item.Replace('\\', '/');
                bool isProjectPath = path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal);
                string resolved = NormalizePath(isProjectPath || directory.Length == 0 ? path : directory + "/" + path);
                if (seen.Add(resolved))
                {
                    result.Add(resolved);
                }
            }

            return result;
        }

        /// <summary>"a/b/../c" 같은 경로를 정리합니다("." 과 빈 칸 제거, ".." 은 한 단계 위로).</summary>
        public static string NormalizePath(string path)
        {
            List<string> parts = new List<string>();
            foreach (string part in (path ?? string.Empty).Replace('\\', '/').Split('/'))
            {
                if (part == "..")
                {
                    if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }
                else if (part.Length > 0 && part != ".")
                {
                    parts.Add(part);
                }
            }

            return string.Join("/", parts);
        }

        #endregion

        #region Private Helpers

        /// <summary>스프라이트 하위 에셋 이름(프레임 이름의 '/' 를 '.' 로 바꾼 것).</summary>
        public static string ToSpriteName(string frameName)
        {
            return frameName?.Replace('/', '.');
        }

        //== 원본끼리 처음 겹치는 이름. 겹친 뒤쪽 원본 번호를 돌려주고, 없으면 -1. asSprite 면 스프라이트 이름 기준으로 비교합니다.
        private static int FindConflict(IList<IList<string>> namesPerSource, bool asSprite, out string name, out int first)
        {
            name = null;
            first = -1;
            Dictionary<string, int> owner = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int source = 0; source < namesPerSource.Count; source++)
            {
                IList<string> names = namesPerSource[source];
                if (names == null)
                {
                    continue;
                }

                foreach (string candidate in names)
                {
                    if (string.IsNullOrEmpty(candidate))
                    {
                        continue;
                    }

                    string key = asSprite ? ToSpriteName(candidate) : candidate;
                    if (owner.TryGetValue(key, out int previous))
                    {
                        if (previous != source)
                        {
                            name = candidate;
                            first = previous;
                            return source;
                        }

                        continue;
                    }

                    owner.Add(key, source);
                }
            }

            return -1;
        }

        private static string GetDirectory(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash >= 0 ? path.Substring(0, slash) : string.Empty;
        }

        #endregion
    }
}
