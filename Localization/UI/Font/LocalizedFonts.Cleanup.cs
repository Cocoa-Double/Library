using System;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;

using Cocoa.Lib.Collection;
using Cocoa.Lib.Util;

using Conditional = System.Diagnostics.ConditionalAttribute;

#if COCOALIB_UNITASK
using BoolTask = Cysharp.Threading.Tasks.UniTask<bool>;
using LocalizationTask = Cysharp.Threading.Tasks.UniTask;
#else
using BoolTask = System.Threading.Tasks.Task<bool>;
using LocalizationTask = System.Threading.Tasks.Task;
#endif

namespace Cocoa.Lib.Localization
{
    public static partial class LocalizedFonts
    {
        #region Private Helpers - Cleanup

        //== 이전 그룹의 주 폰트를 옮기기 기준으로 잡고, 주 폰트와 그 폴백 폰트(재귀), 그 머티리얼을 정리 대상에 더합니다.
        private static void CollectStaleAssets(FontGroup previous)
        {
            _retargetFont = previous.Font;

            _fontScratch.Clear();
            CollectFonts(previous.Font, _fontScratch);
            foreach (TMP_FontAsset font in _fontScratch)
            {
                _staleFonts.Add(font);
                if (font.material != null)
                {
                    _staleMaterials.Add(font.material);
                }
            }

            _fontScratch.Clear();
            _materialScratch.Clear();
            previous.CollectMaterials(_materialScratch);
            foreach (Material material in _materialScratch)
            {
                _staleMaterials.Add(material);
            }

            _materialScratch.Clear();
        }

        //== 지금 쓰는 폰트(새 그룹, 대기 그룹, TMP 기본 폰트와 각 폴백)와 그 머티리얼을 정리 대상에서 뺍니다.
        private static void ExcludeKeptAssets()
        {
            _fontScratch.Clear();
            _materialScratch.Clear();
            if (_current != null)
            {
                CollectFonts(_current.Font, _fontScratch);
                _current.CollectMaterials(_materialScratch);
            }

            if (_pending != null)
            {
                CollectFonts(_pending.Font, _fontScratch);
                _pending.CollectMaterials(_materialScratch);
            }

            CollectFonts(GetDefaultFont(), _fontScratch);
            foreach (TMP_FontAsset font in _fontScratch)
            {
                _staleFonts.Remove(font);
                if (font.material != null)
                {
                    _materialScratch.Add(font.material);
                }
            }

            foreach (Material material in _materialScratch)
            {
                _staleMaterials.Remove(material);
            }

            if (_retargetFont != null && _fontScratch.Contains(_retargetFont))
            {
                _retargetFont = null;
            }

            _fontScratch.Clear();
            _materialScratch.Clear();
        }

        private static void ClearStaleAssets()
        {
            _staleFonts.Clear();
            _staleMaterials.Clear();
            _retargetFont = null;
        }

        //== 폰트와 폴백 폰트를 재귀로 모읍니다. 이미 모은 폰트는 다시 들어가지 않아 순환 폴백에서도 끝납니다.
        private static void CollectFonts(TMP_FontAsset font, HashSet<TMP_FontAsset> into)
        {
            if (font == null || !into.Add(font))
            {
                return;
            }

            List<TMP_FontAsset> fallbacks = font.fallbackFontAssetTable;
            if (fallbacks == null)
            {
                return;
            }

            for (int i = 0; i < fallbacks.Count; i++)
            {
                CollectFonts(fallbacks[i], into);
            }
        }

        //== 이미 내려간(파괴된) 폰트도 찾아야 하므로 Unity 의 null 비교가 아니라 참조 비교로 비어 있는지만 봅니다.
        private static bool IsStale(TMP_FontAsset font)
        {
            return (object)font != null && _staleFonts.Contains(font);
        }

        private static bool IsStale(Material material)
        {
            return (object)material != null && _staleMaterials.Contains(material);
        }

        private static bool IsDestroyedText(TMP_Text text)
        {
            return text == null;
        }

        //== Unity 6.4 부터 정렬 인자(FindObjectsSortMode)를 받는 오버로드가 폐기됐습니다. 그 버전에서는 정렬 인자 없는 오버로드를 씁니다(6.4 문서가 권하는 형태).
        private static T[] FindAll<T>(FindObjectsInactive inactive) where T : UnityEngine.Object
        {
#if UNITY_6000_4_OR_NEWER
            return UnityEngine.Object.FindObjectsByType<T>(inactive);
#else
            return UnityEngine.Object.FindObjectsByType<T>(inactive, FindObjectsSortMode.None);
#endif
        }

        //== 정리 대상 폰트를 붙잡은 TMP 글자와 서브메시를 정리합니다. 씬의 TMP 글자를 한 번 훑으므로 언어 전환 때(또는 CleanupNow)만 부릅니다.
        private static void CleanupTexts(TMP_FontAsset currentFont)
        {
            StaleTextCleanup scope = StaleTextCleanup;
            if (scope == StaleTextCleanup.None || _staleFonts.Count == 0)
            {
                return;
            }

            _excludedTexts.RemoveWhere(_isDestroyedText);

            bool includeInactive = scope == StaleTextCleanup.IncludeInactive;
            if (includeInactive)
            {
                WarnMissingFieldsOnce();
            }

            TMP_Text[] texts = FindAll<TMP_Text>(includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude);
            for (int i = 0; i < texts.Length; i++)
            {
                TMP_Text text = texts[i];
                if (text == null || _excludedTexts.Contains(text))
                {
                    continue;
                }

                //== 옮기기는 이전 그룹의 주 폰트를 쓰는 글자만 합니다. 폴백 폰트는 다른 프리팹의 주 폰트일 수 있어 옮기지 않습니다.
                TMP_FontAsset font = text.font;
                bool retarget = (object)_retargetFont != null && currentFont != null && ReferenceEquals(font, _retargetFont);
                if (text.isActiveAndEnabled)
                {
                    //== 1) 켜진 글자는 새 폰트로 옮기고 메시를 바로 다시 만들어, 놓을 폰트로 그려진 메시가 남지 않게 합니다.
                    if (retarget)
                    {
                        text.font = currentFont;
                        text.ForceMeshUpdate();
                    }

                    continue;
                }

                if (!includeInactive)
                {
                    continue;
                }

                //== 2) 꺼진 글자. 폰트도 내부 현재 폰트도 정리 대상이 아니면 통째로 건너뜁니다.
                TMP_FontAsset internalFont = _currentFontAssetField != null ? _currentFontAssetField.GetValue(text) as TMP_FontAsset : null;
                if (!IsStale(font) && !IsStale(internalFont))
                {
                    continue;
                }

                if (retarget)
                {
                    text.font = currentFont;
                }

                if (_currentFontAssetField != null)
                {
                    _currentFontAssetField.SetValue(text, text.font);
                }

                if (_currentMaterialField != null && IsStale(_currentMaterialField.GetValue(text) as Material))
                {
                    _currentMaterialField.SetValue(text, text.fontSharedMaterial);
                }

                if (_cachedTextElementField != null)
                {
                    _cachedTextElementField.SetValue(text, null);
                }

                if (_textInfoField != null)
                {
                    ClearTextInfo(_textInfoField.GetValue(text) as TMP_TextInfo);
                }
            }

            if (includeInactive)
            {
                CleanupSubMeshes();
            }
        }

        //== 마지막으로 만든 글자·메시 정보에 남은 정리 대상 폰트와 머티리얼 참조를 지웁니다. 다시 켜지면 TMP 가 새로 채웁니다.
        private static void ClearTextInfo(TMP_TextInfo info)
        {
            if (info == null)
            {
                return;
            }

            TMP_CharacterInfo[] characters = info.characterInfo;
            if (characters != null)
            {
                for (int i = 0; i < characters.Length; i++)
                {
                    if (IsStale(characters[i].fontAsset))
                    {
                        characters[i].fontAsset = null;
                        characters[i].material = null;
                        characters[i].textElement = null;
                    }
                }
            }

            TMP_MeshInfo[] meshes = info.meshInfo;
            if (meshes != null)
            {
                for (int i = 0; i < meshes.Length; i++)
                {
                    if (IsStale(meshes[i].material))
                    {
                        meshes[i].material = null;
                    }
                }
            }
        }

        //== 꺼진 서브메시(폴백 폰트·스프라이트용 자식 메시)는 정리 대상 폰트와 머티리얼을 계속 들고 있어 비웁니다. 켜진 서브메시는 부모 글자의 메시 갱신이 다시 정합니다.
        private static void CleanupSubMeshes()
        {
            TMP_SubMeshUI[] uiSubMeshes = FindAll<TMP_SubMeshUI>(FindObjectsInactive.Include);
            for (int i = 0; i < uiSubMeshes.Length; i++)
            {
                TMP_SubMeshUI subMesh = uiSubMeshes[i];
                if (subMesh == null || subMesh.isActiveAndEnabled)
                {
                    continue;
                }

                if (IsStale(subMesh.fontAsset))
                {
                    subMesh.fontAsset = null;
                }

                if (IsStale(subMesh.sharedMaterial))
                {
                    subMesh.sharedMaterial = null;
                }
            }

            TMP_SubMesh[] worldSubMeshes = FindAll<TMP_SubMesh>(FindObjectsInactive.Include);
            for (int i = 0; i < worldSubMeshes.Length; i++)
            {
                TMP_SubMesh subMesh = worldSubMeshes[i];
                if (subMesh == null || subMesh.isActiveAndEnabled)
                {
                    continue;
                }

                if (IsStale(subMesh.fontAsset))
                {
                    subMesh.fontAsset = null;
                }

                if (IsStale(subMesh.sharedMaterial))
                {
                    subMesh.sharedMaterial = null;
                }
            }
        }

        //== TMP 는 쓴 폰트를 TMP_ResourceManager 에 등록해 두어, 놓은 뒤에도 참조가 남습니다. 기본 폰트(TMP_Settings)와 지금 폰트는 빼지 않습니다.
        //== TMP_ResourceManager.RemoveFontAsset 은 uGUI 2.0 문서에 있는 공개 API 입니다. 폴백 폰트는 기본 폰트의 폴백일 수도 있어 빼지 않습니다.
        private static void UnregisterFromResourceManager(TMP_FontAsset previousFont, TMP_FontAsset currentFont)
        {
            if (previousFont == null || previousFont == currentFont || previousFont == GetDefaultFont())
            {
                return;
            }

            TMP_ResourceManager.RemoveFontAsset(previousFont);
        }

        //== TMP Settings 에셋이 없으면 기본 폰트도 없는 것으로 봅니다.
        private static TMP_FontAsset GetDefaultFont()
        {
            try
            {
                return TMP_Settings.defaultFontAsset;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void WarnMissingFieldsOnce()
        {
            if (_hasWarnedReflection)
            {
                return;
            }

            if (_currentFontAssetField != null && _currentMaterialField != null && _cachedTextElementField != null && _textInfoField != null)
            {
                return;
            }

            _hasWarnedReflection = true;
            Log.Warning($"{LogTag} 이 TMP 버전에서 일부 내부 필드를 찾지 못해 그 정리는 건너뜁니다(m_currentFontAsset: {_currentFontAssetField != null}, m_currentMaterial: {_currentMaterialField != null}, m_cached_TextElement: {_cachedTextElementField != null}, m_textInfo: {_textInfoField != null}).");
        }

        //== 언어 이름 글자(정리 제외)가 그룹 폰트를 쓰면 다른 문자의 언어 이름이 깨질 수 있어 알립니다.
        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnExcludedTextsUsingGroupFont()
        {
            if (_hasWarnedExcludedFont || _current == null || _current.Font == null)
            {
                return;
            }

            foreach (TMP_Text text in _excludedTexts)
            {
                if (text != null && text.font == _current.Font)
                {
                    _hasWarnedExcludedFont = true;
                    Log.Warning($"{LogTag} 언어 이름 글자 '{text.name}' 가 언어 그룹 폰트({_current.Font.name})를 씁니다. 모든 문자를 담은 별도 폰트를 Name Font 로 지정하세요.");
                    return;
                }
            }
        }

        #endregion
    }
}
