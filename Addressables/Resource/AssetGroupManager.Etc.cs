using System;
using UnityEngine;

namespace Cocoa.Lib.Assets
{
    public static partial class AssetGroupManager/*.Etc*/
    {
        #region Public API - Material / Font

        /// <summary>Material 을 로드해 그룹에 등록합니다.</summary>
        public static void LoadMaterial(string key, Action<Material> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            Load(key, onLoaded, group, onFailed);
        }

        /// <summary>Font 를 로드해 그룹에 등록합니다.</summary>
        public static void LoadFont(string key, Action<Font> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            Load(key, onLoaded, group, onFailed);
        }

        #endregion

        #region Public API - Audio / Animation

        /// <summary>AudioClip 을 로드해 그룹에 등록합니다. SoundManager 에 등록까지 하려면 AddressableSoundLoader 를 쓰세요.</summary>
        public static void LoadAudioClip(string key, Action<AudioClip> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            Load(key, onLoaded, group, onFailed);
        }

        /// <summary>AnimationClip 을 로드해 그룹에 등록합니다.</summary>
        public static void LoadAnimationClip(string key, Action<AnimationClip> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            Load(key, onLoaded, group, onFailed);
        }

        #endregion

        #region Public API - Text

        /// <summary>TextAsset 을 로드해 그룹에 등록합니다.</summary>
        public static void LoadTextAsset(string key, Action<TextAsset> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            Load(key, onLoaded, group, onFailed);
        }

        #endregion
    }
}
