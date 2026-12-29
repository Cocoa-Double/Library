using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 다시 굽기 필요 판단에 쓰는 설정·원본 요약 값.
    public static partial class SpriteSheetBaker
    {
        #region Nested Types - Signature

        //== 굽기 설정 요약에 쓰는 예전 설정 칸. 필드 이름, 형식, 순서가 예전 SpriteSheetBakeSettings 와 같아야 JsonUtility 결과가 글자까지 같습니다.
        [Serializable]
        private sealed class LegacySettings
        {
            public string sourceFolder;
            public string importSource;
            public bool includeSubfolders;
            public int maxSize;
            public int padding;
            public int extrude;
            public bool trim;
            public int alphaThreshold;
            public bool removeDuplicates;
            public bool powerOfTwo;
            public float pixelsPerUnit;
            public FilterMode filterMode;
            public SpritePivotMode pivotMode;
            public Vector2 customPivot;
        }

        //== 나중에 더한 설정 칸. 하나라도 기본값이 아니면 요약에 덧붙입니다.
        [Serializable]
        private sealed class ExtendedSettings
        {
            public List<string> sourceFiles;
            public List<ExtendedImage> images;
            public bool pixelArt;
        }

        //== 요약용 이미지 원본. 굽기 도구가 채우는 generatedClipName 은 넣지 않습니다.
        [Serializable]
        private sealed class ExtendedImage
        {
            public string path;
            public string clipName;
            public SpriteSheetClipLoop loop;
            public float fps;
            public SpriteSheetGridSettings grid;
        }

        #endregion

        #region Public API - Signature

        /// <summary>
        /// 굽기 설정의 요약 글. 예전부터 있던 칸은 예전과 같은 글이 되고, 나중에 더한 칸은 기본값이 아닐 때만 덧붙입니다.
        /// 그래서 새 칸이 생겨도 예전에 구운 시트와 그 시트를 쓰는 타임라인이 다시 굽기 필요로 바뀌지 않습니다.
        /// </summary>
        public static string GetSettingsSignature(SpriteSheetBakeSettings settings)
        {
            LegacySettings legacy = new LegacySettings
            {
                sourceFolder = settings.sourceFolder,
                importSource = settings.importSource,
                includeSubfolders = settings.includeSubfolders,
                maxSize = settings.maxSize,
                padding = settings.padding,
                extrude = settings.extrude,
                trim = settings.trim,
                alphaThreshold = settings.alphaThreshold,
                removeDuplicates = settings.removeDuplicates,
                powerOfTwo = settings.powerOfTwo,
                pixelsPerUnit = settings.pixelsPerUnit,
                filterMode = settings.filterMode,
                pivotMode = settings.pivotMode,
                customPivot = settings.customPivot,
            };

            string json = JsonUtility.ToJson(legacy);
            bool hasFiles = settings.sourceFiles != null && settings.sourceFiles.Count > 0;
            bool hasImages = settings.images != null && settings.images.Count > 0;
            if (!hasFiles && !hasImages && !settings.pixelArt)
            {
                return AppendSourcesSignature(AppendSlicedSignature(json, settings), settings);
            }

            ExtendedSettings extended = new ExtendedSettings
            {
                sourceFiles = settings.sourceFiles,
                images = new List<ExtendedImage>(),
                pixelArt = settings.pixelArt,
            };

            if (hasImages)
            {
                foreach (SpriteSheetImageSource image in settings.images)
                {
                    extended.images.Add(image == null ? new ExtendedImage() : new ExtendedImage { path = image.path, clipName = image.clipName, loop = image.loop, fps = image.fps, grid = image.grid });
                }
            }

            json += "|ext:" + JsonUtility.ToJson(extended);
            return AppendSourcesSignature(AppendSlicedSignature(json, settings), settings);
        }

        //== 나눈 텍스처 경로는 비어 있지 않을 때만 따로 덧붙여, 예전 시트와 이전 버전의 ext 글이 그대로 남게 합니다.
        private static string AppendSlicedSignature(string json, SpriteSheetBakeSettings settings)
        {
            return string.IsNullOrEmpty(settings.slicedTexture) ? json : json + "|sliced:" + settings.slicedTexture;
        }

        #endregion

        #region Public API - Stale

        /// <summary>원본 파일, 원본 임포트 설정, 굽기 설정을 요약한 값. 마지막 굽기와 다르면 다시 구워야 합니다.</summary>
        public static string ComputeSignature(SpriteSheetAsset sheet)
        {
            //== 여러 원본(추가 원본이나 Multipack)으로 구운 시트는 원본마다의 파일을 모두 요약합니다.
            if (UsesSourcesSignature(sheet.BakeSettings))
            {
                return ComputeSourcesSignature(sheet);
            }

            if (GetSourceKind(sheet) == SpriteSheetSourceKind.Json)
            {
                return SpriteSheetImporter.ComputeSignature(sheet);
            }

            return ComputeSignature(sheet, FindSourceImages(sheet));
        }

        /// <summary>폴더 대신 Aseprite, TexturePacker JSON 에서 가져온 시트인지.</summary>
        public static bool IsImported(SpriteSheetAsset sheet)
        {
            return sheet != null && !string.IsNullOrEmpty(sheet.BakeSettings.importSource);
        }

        /// <summary>이미 찾은 원본 목록으로 요약 값을 만듭니다.</summary>
        public static string ComputeSignature(SpriteSheetAsset sheet, List<string> sourcePaths)
        {
            StringBuilder builder = new StringBuilder();
            builder.Append(GetSettingsSignature(sheet.BakeSettings));
            foreach (string path in sourcePaths)
            {
                builder.Append('|').Append(path).Append(':').Append(AssetDatabase.GetAssetDependencyHash(path).ToString());
            }

            return Hash128.Compute(builder.ToString()).ToString();
        }

        /// <summary>원본이나 설정이 마지막 굽기 뒤에 바뀌었는지.</summary>
        public static bool IsStale(SpriteSheetAsset sheet)
        {
            return string.IsNullOrEmpty(sheet.BakedSignature) || sheet.BakedSignature != ComputeSignature(sheet);
        }

        #endregion
    }
}
