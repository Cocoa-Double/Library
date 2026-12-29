using System;
using System.Collections.Generic;
using UnityEditor;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 프로젝트의 한 종류 에셋 목록(경로 순)을 캐시합니다. .asset 이 임포트·삭제·이동되면 SpriteAssetCachePostprocessor 가 비웁니다.
    /// </summary>
    /// <remarks>
    /// 후처리기 알림 전(같은 갱신 안에서 방금 만든 에셋 등)에도 맞아야 하는 곳은 verify 로 부릅니다. 그러면 검색 결과 수가 캐시와 다를 때 다시 만듭니다.
    /// 검색은 불러오기보다 가볍지만 그리기마다 부를 만큼 가볍지는 않습니다.
    /// </remarks>
    internal sealed class ProjectAssetCache<T> where T : UnityEngine.Object
    {
        #region Fields

        private List<T> _assets;
        private int _guidCount = -1;

        #endregion

        #region Public API

        /// <summary>에셋 목록. 캐시가 있고 지워진 에셋(null)이 없으면 검색하지 않습니다(verify 면 검색 결과 수를 맞춰 봄).</summary>
        public List<T> Get(bool verify)
        {
            string[] guids = null;
            if (_assets != null && !_assets.Exists(asset => asset == null))
            {
                if (!verify)
                {
                    return _assets;
                }

                guids = Find();
                if (guids.Length == _guidCount)
                {
                    return _assets;
                }
            }

            if (guids == null)
            {
                guids = Find();
            }

            _guidCount = guids.Length;
            List<KeyValuePair<string, T>> found = new List<KeyValuePair<string, T>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                T asset = seen.Add(path) ? AssetDatabase.LoadAssetAtPath<T>(path) : null;
                if (asset != null)
                {
                    found.Add(new KeyValuePair<string, T>(path, asset));
                }
            }

            //== 정렬 키(경로)는 찾을 때 한 번만 구합니다.
            found.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            _assets = found.ConvertAll(pair => pair.Value);
            return _assets;
        }

        /// <summary>캐시를 비웁니다.</summary>
        public void Invalidate()
        {
            _assets = null;
        }

        #endregion

        #region Private Helpers

        private static string[] Find()
        {
            return AssetDatabase.FindAssets("t:" + typeof(T).Name);
        }

        #endregion
    }

    /// <summary>
    /// .asset 이 임포트·삭제·이동되면 타임라인·변형 에셋 목록 캐시를 비웁니다.
    /// </summary>
    internal sealed class SpriteAssetCachePostprocessor : AssetPostprocessor
    {
        #region Unity Messages

        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            if (HasAsset(importedAssets) || HasAsset(deletedAssets) || HasAsset(movedAssets))
            {
                SpriteTimelineBaker.InvalidateAssetCache();
                SpriteSheetVariantBaker.InvalidateAssetCache();
            }
        }

        #endregion

        #region Private Helpers

        private static bool HasAsset(string[] paths)
        {
            foreach (string path in paths)
            {
                if (path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        #endregion
    }
}
