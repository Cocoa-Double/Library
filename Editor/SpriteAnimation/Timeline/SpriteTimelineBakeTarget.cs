using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 타임라인 에셋을 굽는 대상 하나(기본 쌍 또는 스킨 쌍)입니다. 굽기 코드는 이 클래스로 재료 시트, 결과 시트, 소유 기록, 텍스처 표시를 구분합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 기본 쌍(Skin 이 null)은 에셋의 Sheet 를 재료이자 결과로 쓰고, 기록은 에셋에 있습니다. 텍스처 표시와 스프라이트 이름은 예전과 똑같습니다.
    /// 스킨 쌍은 기록을 SpriteTimelineSkin 에 따로 두고, 텍스처 표시 끝에 "#쌍id" 를, 스프라이트 이름 앞에 "@쌍id:" 를 붙여 기본 쌍이나 다른 쌍의 것과 섞이지 않게 합니다.
    /// 기본 쌍은 "@" 로 시작하는 스프라이트를 자기 것으로 보지 않습니다.
    /// </para>
    /// </remarks>
    public sealed class SpriteTimelineBakeTarget
    {
        #region Constants

        //== 스킨 쌍의 스프라이트 이름 앞부분 기호. 기본 쌍의 스프라이트(결과 프레임 이름)는 이 기호로 시작하지 않습니다.
        internal const char SkinSpriteMark = '@';

        #endregion

        #region Fields

        private readonly SpriteTimelineAsset _asset;
        private readonly SpriteTimelineSkin _skin;

        #endregion

        #region Constructors

        /// <param name="asset">타임라인 에셋.</param>
        /// <param name="skin">스킨 쌍. null 이면 기본 쌍입니다.</param>
        public SpriteTimelineBakeTarget(SpriteTimelineAsset asset, SpriteTimelineSkin skin = null)
        {
            _asset = asset;
            _skin = skin;
        }

        #endregion

        #region Properties

        /// <summary>타임라인 에셋.</summary>
        public SpriteTimelineAsset Asset
        {
            get { return _asset; }
        }

        /// <summary>스킨 쌍. 기본 쌍이면 null.</summary>
        public SpriteTimelineSkin Skin
        {
            get { return _skin; }
        }

        /// <summary>기본 쌍인지.</summary>
        public bool IsDefault
        {
            get { return _skin == null; }
        }

        /// <summary>재료를 읽을 시트.</summary>
        public SpriteSheetAsset Material
        {
            get { return _skin != null ? _skin.MaterialSheet : _asset.Sheet; }
        }

        /// <summary>결과를 넣을 시트.</summary>
        public SpriteSheetAsset Output
        {
            get { return _skin != null ? _skin.outputSheet : _asset.Sheet; }
        }

        /// <summary>결과를 마지막으로 넣은 시트.</summary>
        public SpriteSheetAsset BakedSheet
        {
            get { return _skin != null ? _skin.BakedSheet : _asset.BakedSheet; }
        }

        /// <summary>마지막 굽기 요약.</summary>
        public string BakedSignature
        {
            get { return _skin != null ? _skin.BakedSignature : _asset.BakedSignature; }
            set
            {
                if (_skin != null)
                {
                    _skin.BakedSignature = value;
                }
                else
                {
                    _asset.BakedSignature = value;
                }
            }
        }

        /// <summary>이 대상이 구운 텍스처.</summary>
        public List<Texture2D> Pages
        {
            get
            {
                if (_skin == null)
                {
                    return _asset.Pages;
                }

                if (_skin.pages == null)
                {
                    _skin.pages = new List<Texture2D>();
                }

                return _skin.pages;
            }
        }

        /// <summary>결과 시트에 넣은 프레임 이름.</summary>
        public IReadOnlyList<string> OwnedFrames
        {
            get { return _skin != null ? _skin.OwnedFrames : _asset.OwnedFrames; }
        }

        /// <summary>결과 시트에 넣은 애니메이션 이름.</summary>
        public IReadOnlyList<string> OwnedClips
        {
            get { return _skin != null ? _skin.OwnedClips : _asset.OwnedClips; }
        }

        /// <summary>텍스처 표시 끝에 붙는 쌍 구분. 기본 쌍은 빈 문자열이라 예전 표시와 같습니다.</summary>
        public string StampSuffix
        {
            get { return _skin != null ? "#" + _skin.id : string.Empty; }
        }

        /// <summary>스프라이트 이름 앞부분. 기본 쌍은 빈 문자열입니다.</summary>
        public string SpritePrefix
        {
            get { return _skin != null ? SkinSpriteMark + _skin.id + ":" : string.Empty; }
        }

        /// <summary>로그와 보고서에 쓰는 이름.</summary>
        public string Label
        {
            get { return _skin != null ? $"{_asset.name} [{_skin.DisplayName}]" : _asset.name; }
        }

        #endregion

        #region Public API

        /// <summary>결과 시트에서 이 이름의 애니메이션을 이 대상이 만들었는지.</summary>
        public bool OwnsClip(string clipName)
        {
            return _skin != null ? _skin.OwnsClip(clipName) : _asset.OwnsClip(clipName);
        }

        /// <summary>결과 시트에서 이 이름의 프레임을 이 대상이 만들었는지(이름 기준).</summary>
        public bool OwnsFrame(string frameName)
        {
            return _skin != null ? _skin.OwnsFrame(frameName) : _asset.OwnsFrame(frameName);
        }

        /// <summary>
        /// 재료 시트에서 이 이름의 애니메이션이 타임라인 결과라 재료로 쓰면 안 되는지. 이 대상이 재료 시트에 넣은 것과,
        /// 같은 에셋의 다른 쌍(기본 쌍 포함)이 결과 시트로 재료 시트에 넣은 것을 막습니다. 굽기가 자기 결과를 다시 재료로 읽지 않게 합니다.
        /// </summary>
        public bool MaterialOwnsClip(string clipName)
        {
            SpriteSheetAsset material = Material;
            if (material == null)
            {
                return false;
            }

            if (material == Output && OwnsClip(clipName))
            {
                return true;
            }

            if (_skin != null && _asset.Sheet == material && _asset.OwnsClip(clipName))
            {
                return true;
            }

            foreach (SpriteTimelineSkin skin in _asset.Skins)
            {
                if (skin != null && !ReferenceEquals(skin, _skin) && skin.outputSheet == material && skin.OwnsClip(clipName))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>재료 시트에서 이 이름의 프레임이 타임라인 결과라 재료로 쓰면 안 되는지. 규칙은 MaterialOwnsClip 과 같습니다.</summary>
        public bool MaterialOwnsFrame(string frameName)
        {
            SpriteSheetAsset material = Material;
            if (material == null)
            {
                return false;
            }

            if (material == Output && OwnsFrame(frameName))
            {
                return true;
            }

            if (_skin != null && _asset.Sheet == material && _asset.OwnsFrame(frameName))
            {
                return true;
            }

            foreach (SpriteTimelineSkin skin in _asset.Skins)
            {
                if (skin != null && !ReferenceEquals(skin, _skin) && skin.outputSheet == material && skin.OwnsFrame(frameName))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>굽기 결과를 기록합니다.</summary>
        public void SetOwnedOutput(SpriteSheetAsset bakedSheet, List<string> frames, List<string> clips)
        {
            if (_skin != null)
            {
                _skin.SetOwnedOutput(bakedSheet, frames, clips);
            }
            else
            {
                _asset.SetOwnedOutput(bakedSheet, frames, clips);
            }
        }

        /// <summary>소유 기록을 지웁니다. 텍스처 목록은 지우지 않습니다.</summary>
        public void ClearOwnedOutput()
        {
            if (_skin != null)
            {
                _skin.ClearOwnedOutput();
            }
            else
            {
                _asset.ClearOwnedOutput();
            }
        }

        /// <summary>이 스프라이트 이름이 이 대상의 것인지. 같은 타임라인 에셋의 하위 에셋 중 어느 쌍의 것인지 이름으로 가립니다.</summary>
        public bool OwnsSpriteName(string spriteName)
        {
            return OwnsSpriteName(_skin != null ? _skin.id : null, spriteName);
        }

        /// <summary>
        /// 스프라이트 이름이 이 쌍의 것인지 가리는 순수 규칙입니다. skinId 가 비어 있으면 기본 쌍으로 "@" 로 시작하지 않는 이름, 아니면 "@skinId:" 로 시작하는 이름입니다.
        /// </summary>
        public static bool OwnsSpriteName(string skinId, string spriteName)
        {
            if (spriteName == null)
            {
                return false;
            }

            if (string.IsNullOrEmpty(skinId))
            {
                return spriteName.Length == 0 || spriteName[0] != SkinSpriteMark;
            }

            string prefix = SkinSpriteMark + skinId + ":";
            return spriteName.StartsWith(prefix, StringComparison.Ordinal);
        }

        /// <summary>구운 텍스처 파일 이름 앞부분. 기본 쌍은 에셋 이름(예전과 같음), 스킨 쌍은 "에셋이름_스킨이름" 입니다.</summary>
        public string GetPageBaseName(string assetBaseName)
        {
            if (_skin == null)
            {
                return assetBaseName;
            }

            return assetBaseName + "_" + SanitizeFileName(_skin.DisplayName, _skin.id);
        }

        /// <summary>파일 이름에 쓸 수 없는 글자를 _ 로 바꿉니다. 비면 fallback.</summary>
        public static string SanitizeFileName(string text, string fallback)
        {
            if (string.IsNullOrEmpty(text))
            {
                text = fallback ?? "skin";
            }

            StringBuilder builder = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                builder.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            }

            return builder.ToString();
        }

        #endregion
    }
}
