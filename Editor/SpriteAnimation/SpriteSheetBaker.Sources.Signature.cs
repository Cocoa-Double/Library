using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 여러 원본 시트의 요약 값.
    public static partial class SpriteSheetBaker
    {
        #region Private Helpers - Sources Settings Signature

        //== 요약을 원본들 규칙으로 계산해야 하는지. 추가 원본이 있거나, 첫 원본 JSON 을 Multipack 으로 가져온 기록이 있으면 그렇습니다(JSON 을 읽지 않음).
        private static bool UsesSourcesSignature(SpriteSheetBakeSettings settings)
        {
            return HasExtraSources(settings)
                || (GetSourceKind(settings) == SpriteSheetSourceKind.Json && settings.relatedJsons != null && settings.relatedJsons.Count > 0);
        }

        //== 비어 있지 않은 추가 원본이 있을 때만 그 원본 칸들을 덧붙여, 추가 원본이 없는 시트의 요약이 예전과 글자까지 같게 합니다.
        private static string AppendSourcesSignature(string json, SpriteSheetBakeSettings settings)
        {
            if (!HasExtraSources(settings))
            {
                return json;
            }

            SourcesSignature signature = new SourcesSignature();
            foreach (SpriteSheetSource source in settings.extraSources)
            {
                if (source == null || source.IsEmpty)
                {
                    continue;
                }

                SourceSignature item = new SourceSignature
                {
                    sourceFolder = source.sourceFolder,
                    includeSubfolders = source.includeSubfolders,
                    sourceFiles = source.sourceFiles,
                    images = new List<ExtendedImage>(),
                    slicedTexture = source.slicedTexture,
                    importSource = source.importSource,
                };

                if (source.images != null)
                {
                    foreach (SpriteSheetImageSource image in source.images)
                    {
                        item.images.Add(image == null ? new ExtendedImage() : new ExtendedImage { path = image.path, clipName = image.clipName, loop = image.loop, fps = image.fps, grid = image.grid });
                    }
                }

                signature.items.Add(item);
            }

            return json + "|sources:" + JsonUtility.ToJson(signature);
        }

        #endregion

        #region Private Helpers - Sources Signature

        //== 원본들 규칙의 요약. 원본을 다시 찾습니다(다시 굽기 필요 계산).
        private static string ComputeSourcesSignature(SpriteSheetAsset sheet)
        {
            List<SourceView> views = BuildViews(sheet);
            foreach (SourceView view in views)
            {
                CollectViewPaths(sheet, view);
            }

            return ComputeSourcesSignature(sheet, views);
        }

        //== 설정 요약 뒤에 원본마다 "|#번호" 와 파일·의존 해시를, 끝에 이 시트가 굽지 않은 페이지(JSON 텍스처)의 의존 해시를 붙입니다.
        private static string ComputeSourcesSignature(SpriteSheetAsset sheet, List<SourceView> views)
        {
            StringBuilder builder = new StringBuilder();
            builder.Append(GetSettingsSignature(sheet.BakeSettings));
            foreach (SourceView view in views)
            {
                builder.Append("|#").Append(view.Index);
                foreach (string path in view.Paths)
                {
                    builder.Append('|').Append(path).Append(':').Append(AssetDatabase.GetAssetDependencyHash(path).ToString());
                }
            }

            string stamp = GeneratedPages.GetSheetStamp(sheet);
            foreach (Texture2D page in sheet.Pages)
            {
                string pagePath = page != null ? AssetDatabase.GetAssetPath(page) : null;
                if (!string.IsNullOrEmpty(pagePath) && !GeneratedPages.IsStamped(pagePath, stamp))
                {
                    builder.Append("|P").Append(pagePath).Append(':').Append(AssetDatabase.GetAssetDependencyHash(pagePath).ToString());
                }
            }

            return Hash128.Compute(builder.ToString()).ToString();
        }

        //== 굽지 않고 원본마다의 파일 목록만 찾습니다(요약용). 굽기의 ReadView 와 같은 순서입니다.
        private static void CollectViewPaths(SpriteSheetAsset sheet, SourceView view)
        {
            SpriteSheetBakeSettings settings = view.Settings;
            switch (view.Kind)
            {
                case SpriteSheetSourceKind.Folder:
                    view.Paths.AddRange(FindFolderImages(sheet, settings));
                    break;
                case SpriteSheetSourceKind.Files:
                    view.Paths.AddRange(FindListedImages(settings, null));
                    break;
                case SpriteSheetSourceKind.Json:
                    view.Paths.Add(settings.importSource);
                    view.Paths.AddRange(settings.relatedJsons ?? new List<string>());
                    return;
                case SpriteSheetSourceKind.Sliced:
                    if (File.Exists(FileUtil.GetPhysicalPath(settings.slicedTexture)))
                    {
                        view.Paths.Add(settings.slicedTexture);
                    }

                    return;
                case SpriteSheetSourceKind.Images:
                    break;
                default:
                    return;
            }

            foreach (SpriteSheetImageSource image in settings.images)
            {
                if (image != null && !string.IsNullOrEmpty(image.path) && File.Exists(FileUtil.GetPhysicalPath(image.path)))
                {
                    view.Paths.Add(image.path);
                }
            }
        }

        #endregion
    }
}
