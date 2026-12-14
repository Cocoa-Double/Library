using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 스프라이트 애니메이션 에디터 도구가 함께 쓰는 그리기와 이름 도우미입니다.
    /// </summary>
    internal static class SpriteEditorGui
    {
        #region Static Fields

        private static GUIStyle _centeredMiniLabel;
        private static GUIStyle _titleLabel;
        private static GUIStyle _guideLabel;
        private static GUIStyle _hintLabel;
        private static Texture2D _checker;

        //== EditorGUI.EndEditingActiveTextField. Unity 6000.0 공개 API 문서에 없어 리플렉션으로 찾고, 없으면 null.
        private static MethodInfo _endEditingMethod;
        private static bool _isEndEditingResolved;

        #endregion

        #region Public API - Text Field

        /// <summary>
        /// 편집 중인 글자 칸(Delayed 칸 포함)의 입력을 끝냅니다. 그 칸이 다음에 그려질 때 값이 반영됩니다.
        /// EditorGUI.EndEditingActiveTextField 가 공개 API 가 아닐 수 있어 리플렉션으로 부르며, 편집 중인 칸이 없거나 메서드를 찾지 못하면 false.
        /// </summary>
        public static bool EndEditingActiveTextField()
        {
            if (!EditorGUIUtility.editingTextField)
            {
                return false;
            }

            if (!_isEndEditingResolved)
            {
                _isEndEditingResolved = true;
                _endEditingMethod = typeof(EditorGUI).GetMethod("EndEditingActiveTextField", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            }

            if (_endEditingMethod == null)
            {
                return false;
            }

            _endEditingMethod.Invoke(null, null);
            return true;
        }

        #endregion

        #region Properties

        public static GUIStyle CenteredMiniLabel
        {
            get
            {
                if (_centeredMiniLabel == null)
                {
                    _centeredMiniLabel = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.UpperCenter, clipping = TextClipping.Clip };
                }

                return _centeredMiniLabel;
            }
        }

        /// <summary>빈 화면의 큰 제목.</summary>
        public static GUIStyle TitleLabel
        {
            get
            {
                if (_titleLabel == null)
                {
                    _titleLabel = new GUIStyle(EditorStyles.boldLabel) { fontSize = 18, alignment = TextAnchor.MiddleCenter, wordWrap = true };
                }

                return _titleLabel;
            }
        }

        /// <summary>빈 화면의 큰 안내 글.</summary>
        public static GUIStyle GuideLabel
        {
            get
            {
                if (_guideLabel == null)
                {
                    _guideLabel = new GUIStyle(EditorStyles.label) { fontSize = 14, alignment = TextAnchor.MiddleCenter, wordWrap = true };
                }

                return _guideLabel;
            }
        }

        /// <summary>트랙 위 안내처럼 흐린 가운데 정렬 글. 줄바꿈합니다.</summary>
        public static GUIStyle HintLabel
        {
            get
            {
                if (_hintLabel == null)
                {
                    _hintLabel = new GUIStyle(EditorStyles.centeredGreyMiniLabel) { fontSize = 12, wordWrap = true, alignment = TextAnchor.MiddleCenter };
                }

                return _hintLabel;
            }
        }

        //== 2x2 반복 텍스처. 한 칸이 8 픽셀이 되도록 16 픽셀마다 한 번 반복해 그립니다.
        private static Texture2D CheckerTexture
        {
            get
            {
                if (_checker != null)
                {
                    return _checker;
                }

                Color dark = EditorGUIUtility.isProSkin ? new Color(0.18f, 0.18f, 0.18f) : new Color(0.75f, 0.75f, 0.75f);
                Color light = EditorGUIUtility.isProSkin ? new Color(0.22f, 0.22f, 0.22f) : new Color(0.85f, 0.85f, 0.85f);
                _checker = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Repeat,
                };
                _checker.SetPixels(new[] { dark, light, light, dark });
                _checker.Apply();
                return _checker;
            }
        }

        #endregion

        #region Public API - Draw

        /// <summary>스프라이트를 area 안에 비율을 지켜 그립니다. 텍스처의 읽기 설정이 꺼져 있어도 됩니다.</summary>
        public static void DrawSpriteFit(Rect area, Sprite sprite)
        {
            if (sprite == null || sprite.texture == null || UnityEngine.Event.current.type != EventType.Repaint)
            {
                return;
            }

            Rect textureRect = sprite.textureRect;
            float scale = Mathf.Min(area.width / textureRect.width, area.height / textureRect.height);
            Vector2 size = textureRect.size * scale;
            Rect drawRect = new Rect(area.center - size * 0.5f, size);
            DrawSpriteRect(drawRect, sprite);
        }

        /// <summary>스프라이트를 drawRect 에 그대로 그립니다.</summary>
        public static void DrawSpriteRect(Rect drawRect, Sprite sprite)
        {
            if (sprite == null || sprite.texture == null || UnityEngine.Event.current.type != EventType.Repaint)
            {
                return;
            }

            Texture2D texture = sprite.texture;
            Rect textureRect = sprite.textureRect;
            Rect uv = new Rect(textureRect.x / texture.width, textureRect.y / texture.height, textureRect.width / texture.width, textureRect.height / texture.height);
            GUI.DrawTextureWithTexCoords(drawRect, texture, uv, true);
        }

        /// <summary>체크무늬 배경. 투명한 부분을 알아보기 쉽게 합니다. 반복 텍스처 한 장으로 그려 가볍습니다.</summary>
        public static void DrawChecker(Rect area)
        {
            if (UnityEngine.Event.current.type != EventType.Repaint)
            {
                return;
            }

            GUI.DrawTextureWithTexCoords(area, CheckerTexture, new Rect(0f, 0f, area.width / 16f, area.height / 16f));
        }

        #endregion

        #region Public API - Names

        /// <summary>시트의 애니메이션 이름 목록. 비어 있는 이름은 뺍니다.</summary>
        public static List<string> GetClipNames(SpriteSheetAsset sheet)
        {
            List<string> names = new List<string>();
            if (sheet == null)
            {
                return names;
            }

            foreach (SpriteClip clip in sheet.Clips)
            {
                if (clip != null && !string.IsNullOrEmpty(clip.name))
                {
                    names.Add(clip.name);
                }
            }

            return names;
        }

        /// <summary>시트 전체에서 쓰인 이벤트 이름 목록(겹치지 않게, 정렬).</summary>
        public static List<string> GetEventNames(SpriteSheetAsset sheet)
        {
            SortedSet<string> names = new SortedSet<string>(StringComparer.Ordinal);
            if (sheet != null)
            {
                foreach (SpriteClip clip in sheet.Clips)
                {
                    if (clip?.frames == null)
                    {
                        continue;
                    }

                    foreach (SpriteClipFrame frame in clip.frames)
                    {
                        if (frame?.events == null)
                        {
                            continue;
                        }

                        foreach (SpriteEventKey key in frame.events)
                        {
                            if (key != null && !string.IsNullOrEmpty(key.name))
                            {
                                names.Add(key.name);
                            }
                        }
                    }
                }
            }

            return new List<string>(names);
        }

        /// <summary>이름 끝의 숫자와 구분 기호를 떼어 애니메이션 이름 후보를 만듭니다. 예: run_01 → run</summary>
        public static string SuggestClipName(IList<string> frameNames)
        {
            if (frameNames == null || frameNames.Count == 0)
            {
                return "new";
            }

            string prefix = frameNames[0];
            for (int i = 1; i < frameNames.Count; i++)
            {
                int length = 0;
                string other = frameNames[i];
                while (length < prefix.Length && length < other.Length && prefix[length] == other[length])
                {
                    length++;
                }

                prefix = prefix.Substring(0, length);
            }

            int slash = prefix.LastIndexOf('/');
            if (slash >= 0)
            {
                prefix = prefix.Substring(slash + 1);
            }

            prefix = prefix.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '_', '-', ' ', '.');
            return prefix.Length > 0 ? prefix : "new";
        }

        /// <summary>이미 있는 이름과 겹치지 않게 뒤에 번호를 붙입니다.</summary>
        public static string MakeUnique(string name, ICollection<string> existing)
        {
            if (!existing.Contains(name))
            {
                return name;
            }

            for (int i = 2; ; i++)
            {
                string candidate = $"{name}_{i}";
                if (!existing.Contains(candidate))
                {
                    return candidate;
                }
            }
        }

        /// <summary>C# 식별자로 쓸 수 없는 문자는 밑줄로 바꾸고, 숫자로 시작하거나 비어 있으면 앞에 밑줄을 붙입니다. 첫 글자는 대문자로 바꿉니다.</summary>
        public static string ToIdentifier(string text)
        {
            StringBuilder builder = new StringBuilder(text.Length + 1);
            bool upper = true;
            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c))
                {
                    builder.Append(upper ? char.ToUpperInvariant(c) : c);
                    upper = false;
                }
                else
                {
                    //== 구분 기호 다음 글자를 대문자로 만들어 run_fast → RunFast 처럼 이어 붙입니다.
                    upper = true;
                }
            }

            if (builder.Length == 0 || char.IsDigit(builder[0]))
            {
                builder.Insert(0, '_');
            }

            return builder.ToString();
        }

        #endregion
    }
}
