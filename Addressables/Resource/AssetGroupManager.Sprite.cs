using System;
using UnityEngine;
using UnityEngine.U2D;

namespace Cocoa.Lib.Assets
{
    public static partial class AssetGroupManager/*.Sprite*/
    {
        #region Public API - Sprite / Texture

        /// <summary>Sprite 를 로드해 그룹에 등록합니다.</summary>
        public static void LoadSprite(string key, Action<Sprite> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            Load(key, onLoaded, group, onFailed);
        }

        /// <summary>Texture2D 를 로드해 그룹에 등록합니다.</summary>
        public static void LoadTexture(string key, Action<Texture2D> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            Load(key, onLoaded, group, onFailed);
        }

        #endregion

        #region Public API - SpriteAtlas

        /// <summary>SpriteAtlas 를 로드해 그룹에 등록합니다.</summary>
        public static void LoadSpriteAtlas(string atlasKey, Action<SpriteAtlas> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            Load(atlasKey, onLoaded, group, onFailed);
        }

        /// <summary>
        /// Atlas 를 로드해 그룹에 등록한 뒤, 그 안에서 spriteName 을 꺼내 넘깁니다.
        /// </summary>
        /// <remarks>
        /// 그룹에는 Atlas 키가 등록되므로 Atlas 가 해제되면 이 Sprite 도 쓸 수 없게 됩니다.
        /// SpriteAtlas.GetSprite 는 호출할 때마다 Sprite 복제본을 새로 만듭니다. 자주 부르는 경로라면 결과를 캐시하고, 다 쓴 복제본은 Destroy 하세요.
        /// spriteName 을 찾지 못해도 Atlas 는 그룹에 남아 그룹 해제 때 함께 해제됩니다.
        /// </remarks>
        public static void LoadSpriteFromAtlas(string atlasKey, string spriteName, Action<Sprite> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            if (string.IsNullOrEmpty(spriteName))
            {
                AssetCallbackDispatcher.HandleError(LogTag, atlasKey, new ArgumentException("spriteName 이 비어 있습니다.", nameof(spriteName)), onFailed);
                return;
            }

            Load<SpriteAtlas>(atlasKey, atlas =>
            {
                Sprite sprite = atlas.GetSprite(spriteName);
                if (sprite == null)
                {
                    AssetCallbackDispatcher.HandleError(LogTag, atlasKey, new InvalidOperationException($"Atlas '{atlasKey}' 에 '{spriteName}' 가 없습니다."), onFailed);
                    return;
                }

                onLoaded?.Invoke(sprite);
            }, group, onFailed);
        }

        #endregion
    }
}
