using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 원본에서 옮길 프레임·애니메이션 고르기와 캐시 비우기.
    public static partial class SpriteSheetVariantBaker
    {
        #region Internal API

        /// <summary>변형 에셋 목록 캐시를 비웁니다. .asset 이 임포트·삭제·이동되면 부릅니다.</summary>
        internal static void InvalidateAssetCache()
        {
            AllAssets.Invalidate();
        }

        /// <summary>미리보기·색 뽑기용 텍스처 픽셀 캐시를 비웁니다. 인스펙터가 닫힐 때 불러 큰 텍스처를 메모리에 남기지 않습니다.</summary>
        internal static void ClearPreviewCache()
        {
            PreviewCache.Clear();
            PreviewCacheOrder.Clear();
            _previewCachePixels = 0;
        }

        /// <summary>원본에서 옮길 프레임. 이름이 없는 프레임과, 설정에 따라 타임라인 결과 프레임을 뺍니다. timelineOwners 가 null 이면 타임라인 결과도 옮깁니다.</summary>
        internal static List<SpriteFrame> CollectFrames(SpriteSheetAsset source, List<SpriteTimelineAsset> timelineOwners)
        {
            return CollectFrames(source, timelineOwners, null);
        }

        /// <summary>CollectFrames 와 같고, 타임라인 결과라 뺀 프레임 이름을 excluded 에 모읍니다(null 이면 모으지 않음).</summary>
        internal static List<SpriteFrame> CollectFrames(SpriteSheetAsset source, List<SpriteTimelineAsset> timelineOwners, HashSet<string> excluded)
        {
            List<SpriteFrame> frames = new List<SpriteFrame>();
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteFrame frame in source.Frames)
            {
                if (frame == null || string.IsNullOrEmpty(frame.name) || !names.Add(frame.name))
                {
                    continue;
                }

                if (timelineOwners != null && SpriteTimelineBaker.IsTimelineOutputFrame(timelineOwners, frame))
                {
                    excluded?.Add(frame.name);
                    continue;
                }

                frames.Add(frame);
            }

            return frames;
        }

        /// <summary>원본에서 옮길 애니메이션. 이름이 없거나 겹치는 것과, 설정에 따라 타임라인 결과 애니메이션을 뺍니다.</summary>
        internal static List<SpriteClip> CollectClips(SpriteSheetAsset source, List<SpriteTimelineAsset> timelineOwners)
        {
            return CollectClips(source, timelineOwners, null, null);
        }

        /// <summary>
        /// CollectClips 와 같고, 뺀 프레임(excludedFrames, 타임라인 결과 프레임)을 칸에 쓰는 애니메이션도 뺍니다. 옮기면 결과 시트에서 빈 칸이 되기 때문입니다.
        /// 뺄 때마다 warnings 에 이유를 더합니다(null 이면 더하지 않음).
        /// </summary>
        internal static List<SpriteClip> CollectClips(SpriteSheetAsset source, List<SpriteTimelineAsset> timelineOwners, HashSet<string> excludedFrames, List<string> warnings)
        {
            List<SpriteClip> clips = new List<SpriteClip>();
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteClip clip in source.Clips)
            {
                if (clip == null || string.IsNullOrEmpty(clip.name) || !names.Add(clip.name))
                {
                    continue;
                }

                if (timelineOwners != null && SpriteTimelineBaker.IsTimelineOutputClip(timelineOwners, clip.name))
                {
                    continue;
                }

                string excludedFrame = FindExcludedFrame(clip, excludedFrames);
                if (excludedFrame != null)
                {
                    warnings?.Add($"애니메이션 '{clip.name}' 이 타임라인 결과 프레임 '{excludedFrame}' 을 써서 옮기지 않았습니다. 옮기려면 'Include Timeline Outputs' 를 켜세요.");
                    continue;
                }

                clips.Add(clip);
            }

            return clips;
        }

        //== 애니메이션 칸 중 뺀 프레임을 쓰는 첫 이름. 없으면 null.
        private static string FindExcludedFrame(SpriteClip clip, HashSet<string> excludedFrames)
        {
            if (excludedFrames == null || excludedFrames.Count == 0 || clip.frames == null)
            {
                return null;
            }

            foreach (SpriteClipFrame clipFrame in clip.frames)
            {
                if (clipFrame != null && !string.IsNullOrEmpty(clipFrame.frame) && excludedFrames.Contains(clipFrame.frame))
                {
                    return clipFrame.frame;
                }
            }

            return null;
        }

        #endregion
    }
}
