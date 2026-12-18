using System;
using System.Collections.Generic;
using UnityEditor;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 임포트·삭제·이동된 에셋 경로를 순서대로 남깁니다. 시트 목록의 다시 굽기 필요 표시가 바뀐 경로와 관련된 시트만 다시 계산하는 데 씁니다.
    /// </summary>
    /// <remarks>
    /// 읽는 쪽은 자기 위치(Position)를 들고 있다가 그 뒤에 바뀐 경로를 TryCollect 로 받습니다. 기록이 너무 길어지면 비우며, 그보다 앞 위치를 가진 쪽은 "모두 다시 계산" 으로 처리합니다.
    /// OnPostprocessAllAssets 만 쓰므로 임포트 결과(의존 해시)에는 영향이 없습니다.
    /// </remarks>
    internal static class SpriteSheetChangeLog
    {
        #region Constants

        //== 이보다 많이 쌓이면 비웁니다. 읽는 쪽은 모두 다시 계산합니다.
        private const int MaxEntries = 4096;

        private static readonly List<string> Paths = new List<string>();

        #endregion

        #region Fields

        //== Paths[0] 의 전체 기록 위치.
        private static int _start;

        #endregion

        #region Properties

        /// <summary>지금까지 남긴 기록의 끝 위치. 읽는 쪽은 다시 계산한 뒤 이 값을 들고 있습니다.</summary>
        public static int Position
        {
            get { return _start + Paths.Count; }
        }

        #endregion

        #region Public API

        /// <summary>바뀐 경로를 남깁니다.</summary>
        public static void Add(string[] paths)
        {
            if (paths == null)
            {
                return;
            }

            Paths.AddRange(paths);
            if (Paths.Count > MaxEntries)
            {
                _start += Paths.Count;
                Paths.Clear();
            }
        }

        /// <summary>
        /// cursor 뒤에 바뀐 경로를 changed 에 담습니다. cursor 가 0 보다 작거나(처음) 기록이 비워져 알 수 없으면 false 이며, 부른 쪽은 모두 다시 계산합니다.
        /// </summary>
        public static bool TryCollect(int cursor, HashSet<string> changed)
        {
            changed.Clear();
            if (cursor < _start)
            {
                return false;
            }

            for (int i = cursor - _start; i < Paths.Count; i++)
            {
                changed.Add(Paths[i]);
            }

            return true;
        }

        /// <summary>
        /// 이 시트의 다시 굽기 필요 여부가 changed 의 경로 때문에 바뀌었을 수 있는지. 시트 에셋 자체, 페이지, 그리고 원본마다(첫 원본과 추가 원본) 원본 폴더 안, 파일 목록, GIF·격자 이미지, 나눈 텍스처, JSON 이 있는 폴더, Multipack JSON 을 봅니다.
        /// </summary>
        public static bool MayAffect(SpriteSheetAsset sheet, string sheetPath, HashSet<string> changed)
        {
            if (changed.Count == 0)
            {
                return false;
            }

            if (changed.Contains(sheetPath))
            {
                return true;
            }

            SpriteSheetBakeSettings settings = sheet.BakeSettings;

            //== JSON 시트는 텍스처(Pages)의 의존 해시도 요약에 넣습니다.
            foreach (UnityEngine.Texture2D page in sheet.Pages)
            {
                if (page != null && changed.Contains(AssetDatabase.GetAssetPath(page)))
                {
                    return true;
                }
            }

            if (MayAffectSource(settings.sourceFolder, settings.sourceFiles, settings.images, settings.slicedTexture, settings.importSource, settings.relatedJsons, changed))
            {
                return true;
            }

            //== 추가 원본도 같은 규칙으로 봅니다.
            if (settings.extraSources != null)
            {
                foreach (SpriteSheetSource source in settings.extraSources)
                {
                    if (source != null && MayAffectSource(source.sourceFolder, source.sourceFiles, source.images, source.slicedTexture, source.importSource, source.relatedJsons, changed))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        #endregion

        #region Private Helpers

        //== 원본 하나(첫 원본 또는 추가 원본)의 칸: 원본 폴더 안, 파일 목록, GIF·격자 이미지, 나눈 텍스처, JSON 이 있는 폴더(텍스처 포함), Multipack JSON.
        private static bool MayAffectSource(string sourceFolder, List<string> sourceFiles, List<SpriteSheetImageSource> images, string slicedTexture, string importSource, List<string> relatedJsons, HashSet<string> changed)
        {
            if (!string.IsNullOrEmpty(slicedTexture) && changed.Contains(slicedTexture))
            {
                return true;
            }

            if (sourceFiles != null)
            {
                foreach (string file in sourceFiles)
                {
                    if (!string.IsNullOrEmpty(file) && changed.Contains(file.Replace('\\', '/')))
                    {
                        return true;
                    }
                }
            }

            if (images != null)
            {
                foreach (SpriteSheetImageSource image in images)
                {
                    if (image != null && !string.IsNullOrEmpty(image.path) && changed.Contains(image.path))
                    {
                        return true;
                    }
                }
            }

            if (relatedJsons != null)
            {
                foreach (string related in relatedJsons)
                {
                    if (!string.IsNullOrEmpty(related) && changed.Contains(related))
                    {
                        return true;
                    }
                }
            }

            //== 폴더 시트는 폴더 안 모든 파일, JSON 시트는 JSON 과 같은 폴더(텍스처)의 파일을 봅니다.
            string folder = !string.IsNullOrEmpty(sourceFolder) ? sourceFolder.Replace('\\', '/').TrimEnd('/') : null;
            string jsonFolder = !string.IsNullOrEmpty(importSource) ? System.IO.Path.GetDirectoryName(importSource)?.Replace('\\', '/') : null;
            foreach (string path in changed)
            {
                if (folder != null && (path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal)))
                {
                    return true;
                }

                if (jsonFolder != null && (path == importSource || path.StartsWith(jsonFolder + "/", StringComparison.Ordinal)))
                {
                    return true;
                }
            }

            return false;
        }

        #endregion
    }

    /// <summary>임포트·삭제·이동된 경로를 SpriteSheetChangeLog 에 남깁니다.</summary>
    internal sealed class SpriteSheetChangeLogPostprocessor : AssetPostprocessor
    {
        #region Unity Messages

        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            SpriteSheetChangeLog.Add(importedAssets);
            SpriteSheetChangeLog.Add(deletedAssets);
            SpriteSheetChangeLog.Add(movedAssets);
            SpriteSheetChangeLog.Add(movedFromAssetPaths);
        }

        #endregion
    }
}
