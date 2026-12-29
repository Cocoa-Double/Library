using System;
using System.Collections.Generic;
using UnityEditor;

namespace Cocoa.Lib.Editor
{
    /// <summary>
    /// 에디터 도구가 함께 쓰는 에셋 경로 도구입니다. 구분자 통일, 상대 경로 정리, 부모 폴더, Assets 아래 폴더 만들기를 한곳에 둡니다.
    /// </summary>
    /// <remarks>
    /// System.IO.Path 는 Windows 에서 '\' 를 돌려주는데, AssetDatabase 경로와 섞이면 같은 폴더도 다른 문자열이 되어 비교가 어긋납니다.
    /// 여기 함수는 모두 '/' 구분 경로를 돌려줍니다.
    /// </remarks>
    public static class EditorAssetPaths
    {
        #region Public API - Paths

        /// <summary>구분자를 '/' 로 통일하고 끝의 '/' 를 뗍니다. null 이나 빈 문자열은 빈 문자열.</summary>
        public static string Normalize(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            return path.Replace('\\', '/').TrimEnd('/');
        }

        /// <summary>"a/b/../c" 같은 경로를 정리합니다("." 과 빈 칸 제거, ".." 은 한 단계 위로). 예: "Assets/A/../B/./c.png" → "Assets/B/c.png"</summary>
        public static string Resolve(string path)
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

        /// <summary>부모 폴더 경로. '/' 가 없으면 정리한 경로를 그대로 돌려줍니다. 예: "Assets/A/b.asset" → "Assets/A"</summary>
        public static string GetParent(string path)
        {
            string normalized = Normalize(path);
            int slash = normalized.LastIndexOf('/');
            return slash > 0 ? normalized.Substring(0, slash) : normalized;
        }

        /// <summary>"Assets" 이거나 "Assets/" 로 시작하는지('\' 구분자도 허용).</summary>
        public static bool IsUnderAssets(string path)
        {
            string normalized = Normalize(path);
            return normalized == "Assets" || normalized.StartsWith("Assets/", StringComparison.Ordinal);
        }

        #endregion

        #region Public API - Folders

        /// <summary>
        /// Assets 아래 폴더를 중간 폴더까지 AssetDatabase 로 만들고 정리한 경로를 돌려줍니다. 새로 만든 폴더는 만든 순서대로 created 에 남깁니다.
        /// 비었거나 Assets 밖이면 null.
        /// </summary>
        /// <remarks>Directory.CreateDirectory 만 쓰면 Refresh 전까지 AssetDatabase 가 폴더를 몰라 같은 프레임의 CreateAsset 이 실패합니다.</remarks>
        public static string EnsureFolder(string folder, ICollection<string> created = null)
        {
            if (!IsUnderAssets(folder))
            {
                return null;
            }

            folder = Normalize(folder);
            if (AssetDatabase.IsValidFolder(folder))
            {
                return folder;
            }

            string current = "Assets";
            foreach (string part in folder.Substring("Assets".Length).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string next = current + "/" + part;
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, part);
                    created?.Add(next);
                }

                current = next;
            }

            return AssetDatabase.IsValidFolder(current) ? current : null;
        }

        #endregion
    }
}
