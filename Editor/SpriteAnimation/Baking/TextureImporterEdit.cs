using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 텍스처 임포트 설정을 값이 다를 때만 바꾸는 도우미입니다. 바뀐 것이 있으면 changed 를 true 로 만들어, 부른 쪽이 한 번만 다시 임포트하게 합니다.
    /// </summary>
    internal static class TextureImporterEdit
    {
        #region Constants

        /// <summary>플랫폼별 덮어쓰기를 확인할 플랫폼 이름.</summary>
        public static readonly string[] PlatformNames = { "Standalone", "Android", "iPhone", "WebGL", "Server" };

        #endregion

        #region Public API

        /// <summary>current 와 wanted 가 다르면 set 으로 바꾸고 changed 를 true 로 만듭니다.</summary>
        public static void Set<T>(ref bool changed, T current, T wanted, Action<T> set)
        {
            if (EqualityComparer<T>.Default.Equals(current, wanted))
            {
                return;
            }

            set(wanted);
            changed = true;
        }

        /// <summary>스프라이트 좌표가 어긋나지 않게 밉맵을 끄고, 가장자리를 Clamp 로, 2 의 거듭제곱 늘리기를 끕니다.</summary>
        public static void EnsureNoResample(TextureImporter importer, ref bool changed)
        {
            Set(ref changed, importer.mipmapEnabled, false, value => importer.mipmapEnabled = value);
            Set(ref changed, importer.wrapMode, TextureWrapMode.Clamp, value => importer.wrapMode = value);
            Set(ref changed, importer.npotScale, TextureImporterNPOTScale.None, value => importer.npotScale = value);
        }

        /// <summary>최대 크기가 required 보다 작으면 줄어들어 좌표가 어긋나므로, 기본값과 덮어쓴 플랫폼 설정 모두 required 로 키웁니다(크면 그대로).</summary>
        public static void EnsureMaxSize(TextureImporter importer, int required, ref bool changed)
        {
            if (importer.maxTextureSize < required)
            {
                importer.maxTextureSize = required;
                changed = true;
            }

            foreach (string platform in PlatformNames)
            {
                TextureImporterPlatformSettings settings = importer.GetPlatformTextureSettings(platform);
                if (settings.overridden && settings.maxTextureSize < required)
                {
                    settings.maxTextureSize = required;
                    importer.SetPlatformTextureSettings(settings);
                    changed = true;
                }
            }
        }

        /// <summary>바뀐 것이 있으면 저장하고 다시 임포트합니다.</summary>
        public static void SaveIfChanged(TextureImporter importer, bool changed)
        {
            if (changed)
            {
                importer.SaveAndReimport();
            }
        }

        #endregion
    }
}
