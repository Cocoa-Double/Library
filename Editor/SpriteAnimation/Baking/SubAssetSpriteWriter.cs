using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 에셋의 하위 에셋 스프라이트를 이름으로 재사용하며 다시 씁니다. 시트·타임라인·변형 굽기와 JSON 가져오기가 함께 씁니다.
    /// </summary>
    /// <remarks>
    /// 같은 이름의 스프라이트가 있으면 새로 만들지 않고 내용만 덮어써(CopySerialized), 스프라이트를 직접 참조하던 곳도 끊기지 않습니다.
    /// 한 번 쓴 스프라이트는 다시 쓰지 않으므로 이름이 겹치면 새로 만듭니다. 다 놓은 뒤 DeleteUnused 로 이번에 쓰지 않은 스프라이트를 지웁니다.
    /// </remarks>
    internal sealed class SubAssetSpriteWriter
    {
        #region Fields

        private readonly UnityEngine.Object _owner;
        private readonly Dictionary<string, Sprite> _existing = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private readonly List<Sprite> _all = new List<Sprite>();
        private readonly HashSet<Sprite> _used = new HashSet<Sprite>();

        #endregion

        #region Constructors

        public SubAssetSpriteWriter(UnityEngine.Object owner, string ownerPath)
        {
            _owner = owner;
            foreach (UnityEngine.Object subAsset in AssetDatabase.LoadAllAssetRepresentationsAtPath(ownerPath))
            {
                if (!(subAsset is Sprite sprite))
                {
                    continue;
                }

                _all.Add(sprite);
                if (!_existing.ContainsKey(sprite.name))
                {
                    _existing.Add(sprite.name, sprite);
                }
            }
        }

        #endregion

        #region Public API

        /// <summary>스프라이트 하나를 만들거나 같은 이름의 하위 에셋에 내용만 덮어씁니다. 이름은 frameName 의 '/' 를 '.' 로 바꾼 것입니다.</summary>
        public Sprite Place(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit, string frameName, Vector4 border = default)
        {
            Sprite created = Sprite.Create(texture, rect, pivot, pixelsPerUnit, 0, SpriteMeshType.FullRect, border);
            string spriteName = frameName.Replace('/', '.');
            created.name = spriteName;

            Sprite result;
            if (_existing.TryGetValue(spriteName, out Sprite reuse) && !_used.Contains(reuse))
            {
                EditorUtility.CopySerialized(created, reuse);
                reuse.name = spriteName;
                EditorUtility.SetDirty(reuse);
                UnityEngine.Object.DestroyImmediate(created);
                result = reuse;
            }
            else
            {
                AssetDatabase.AddObjectToAsset(created, _owner);
                result = created;
            }

            _used.Add(result);
            return result;
        }

        /// <summary>이번에 쓰지 않은 하위 에셋 스프라이트를 지웁니다. 이름이 겹쳐 사전에 없던 스프라이트도 봅니다.</summary>
        public void DeleteUnused()
        {
            foreach (Sprite sprite in _all)
            {
                if (!_used.Contains(sprite))
                {
                    UnityEngine.Object.DestroyImmediate(sprite, true);
                }
            }
        }

        #endregion
    }
}
