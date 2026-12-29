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
    //== GIF·격자 애니메이션 이름 붙이기, 이름 바꾸기, 만들기, 정리.
    public static partial class SpriteSheetBaker
    {
        #region Private Helpers - Generated Clips

        //== "이름_00". 100 장이 넘으면 자릿수를 늘려 이름 순서가 재생 순서와 같게 합니다.
        private static string MakeIndexedName(string baseName, int index, int count)
        {
            int digits = Mathf.Max(2, (Mathf.Max(1, count) - 1).ToString().Length);
            return (string.IsNullOrEmpty(baseName) ? "frame" : baseName) + "_" + index.ToString().PadLeft(digits, '0');
        }

        private static bool ResolveLoop(SpriteSheetClipLoop mode, bool sourceLoop)
        {
            switch (mode)
            {
                case SpriteSheetClipLoop.Loop:
                    return true;
                case SpriteSheetClipLoop.Once:
                    return false;
                default:
                    return sourceLoop;
            }
        }

        //== "이전이름_숫자" 를 "새이름_숫자" 로. 해당하지 않으면 null.
        private static string RenameIndexed(string name, string oldPrefix, string newPrefix)
        {
            if (name == null || !name.StartsWith(oldPrefix, StringComparison.Ordinal))
            {
                return null;
            }

            string rest = name.Substring(oldPrefix.Length);
            if (rest.Length == 0)
            {
                return null;
            }

            foreach (char c in rest)
            {
                if (c < '0' || c > '9')
                {
                    return null;
                }
            }

            return newPrefix + rest;
        }

        /// <summary>
        /// GIF·격자 애니메이션 이름을 제자리에서 바꿉니다. 바꾸는 범위는 예전 애니메이션의 칸이 가리키는 프레임("예전이름_00")뿐입니다.
        /// 그 프레임, 다른 애니메이션의 칸 중 그 프레임을 가리키는 것, 그 프레임의 스프라이트 하위 에셋 이름만 바꾸고, 이름 규칙만 맞는 다른 프레임은 건드리지 않습니다.
        /// 새 이름의 애니메이션이 이미 있으면(타임라인이 만든 것 등) 바꾸지 않고, 우리가 만든 예전 애니메이션을 지운 뒤 경고합니다(프레임은 굽기가 새 이름으로 만듦).
        /// </summary>
        private static void RenameGeneratedClip(SpriteSheetAsset sheet, string sheetPath, string oldName, string newName, List<SpriteTimelineAsset> timelineOwners, Report report)
        {
            SpriteClip clip = sheet.FindClip(oldName);
            if (clip == null)
            {
                return;
            }

            if (sheet.FindClip(newName) != null)
            {
                if (!SpriteTimelineBaker.IsTimelineOutputClip(timelineOwners, oldName))
                {
                    sheet.Clips.Remove(clip);
                    sheet.MarkDirty();
                }

                report.Warnings.Add($"애니메이션 이름 '{oldName}' → '{newName}': 새 이름이 이미 있어 예전 애니메이션 '{oldName}' 을 지우고 '{newName}' 을 새로 만들었습니다. 예전 칸의 이벤트는 옮기지 못했습니다.");
                return;
            }

            //== 예전 애니메이션의 칸이 가리키는 프레임만 새 이름으로 짝지어 둡니다.
            string oldPrefix = oldName + "_";
            string newPrefix = newName + "_";
            Dictionary<string, string> renamedFrames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (SpriteClipFrame clipFrame in clip.frames)
            {
                string renamed = clipFrame != null ? RenameIndexed(clipFrame.frame, oldPrefix, newPrefix) : null;
                if (renamed != null && !renamedFrames.ContainsKey(clipFrame.frame))
                {
                    renamedFrames.Add(clipFrame.frame, renamed);
                }
            }

            clip.name = newName;
            foreach (SpriteFrame frame in sheet.Frames)
            {
                if (frame != null && frame.name != null && renamedFrames.TryGetValue(frame.name, out string renamed))
                {
                    frame.name = renamed;
                }
            }

            foreach (SpriteClip other in sheet.Clips)
            {
                if (other?.frames == null)
                {
                    continue;
                }

                foreach (SpriteClipFrame clipFrame in other.frames)
                {
                    if (clipFrame != null && clipFrame.frame != null && renamedFrames.TryGetValue(clipFrame.frame, out string renamed))
                    {
                        clipFrame.frame = renamed;
                    }
                }
            }

            //== 스프라이트 하위 에셋 이름은 프레임 이름의 / 를 . 로 바꾼 것입니다. 같은 이름으로 바꿔 두면 굽기가 그 스프라이트를 다시 씁니다.
            Dictionary<string, string> renamedSprites = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in renamedFrames)
            {
                renamedSprites[pair.Key.Replace('/', '.')] = pair.Value.Replace('/', '.');
            }

            foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(sheetPath))
            {
                if (asset is Sprite sprite && renamedSprites.TryGetValue(sprite.name, out string renamed))
                {
                    sprite.name = renamed;
                    EditorUtility.SetDirty(sprite);
                }
            }

            sheet.MarkDirty();
            report.Warnings.Add($"애니메이션 '{oldName}' 의 이름을 '{newName}' 로 바꿨습니다. 이 이름을 자동 재생하는 씬 오브젝트, 타임라인 블록, 코드의 이름도 고치세요.");
        }

        //== 원본을 빼서 더는 만들지 않는 GIF·격자 애니메이션을 지웁니다. 우리가 만든 기록에 있고 타임라인이 만들지 않은 것만 지웁니다.
        private static void RemoveOrphanClips(SpriteSheetAsset sheet, HashSet<string> previous, HashSet<string> current, List<SpriteTimelineAsset> timelineOwners, Report report)
        {
            foreach (string clipName in previous)
            {
                if (current.Contains(clipName) || SpriteTimelineBaker.IsTimelineOutputClip(timelineOwners, clipName))
                {
                    continue;
                }

                SpriteClip clip = sheet.FindClip(clipName);
                if (clip != null)
                {
                    sheet.Clips.Remove(clip);
                    report.Warnings.Add($"원본이 빠져 애니메이션 '{clipName}' 을 지웠습니다. 이 이름을 쓰는 씬 오브젝트와 코드도 고치세요.");
                }
            }

            sheet.MarkDirty();
        }

        /// <summary>
        /// GIF·격자 이미지의 애니메이션을 만들거나 고칩니다. GIF 는 지연(ms)으로 FPS 와 칸 길이를 정하고(FixedFps 가 0), 격자는 FixedFps 와 칸 길이 1 을 씁니다.
        /// 같은 위치 칸의 이벤트는 남기고, 타임라인 에셋이 만든 같은 이름의 애니메이션이면 그 소유를 풀고 새로 만듭니다(JSON 태그와 같은 규칙).
        /// </summary>
        private static void UpdateGeneratedClip(SpriteSheetAsset sheet, ImageResult result, List<SpriteTimelineAsset> timelineOwners, Report report)
        {
            string clipName = result.ClipName;
            List<string> frameNames = result.FrameNames;
            List<int> durations = result.Durations;
            if (string.IsNullOrEmpty(clipName) || frameNames.Count == 0)
            {
                return;
            }

            sheet.MarkDirty();
            float fixedFps = result.FixedFps;
            int baseMs = fixedFps > 0f ? -1 : SpriteSheetImporter.ChooseBaseMs(durations);
            SpriteClip clip = sheet.FindClip(clipName);
            bool fromTimeline = clip != null && SpriteTimelineBaker.ReleaseClipName(timelineOwners, clipName, report);
            if (clip == null)
            {
                clip = new SpriteClip { name = clipName, loop = result.Loop };
                sheet.Clips.Add(clip);
            }

            clip.fps = fixedFps > 0f ? fixedFps : (baseMs > 0 ? 1000f / baseMs : 0f);
            clip.loop = result.Loop;

            List<SpriteClipFrame> previous = !fromTimeline && clip.frames != null ? clip.frames : new List<SpriteClipFrame>();
            List<SpriteClipFrame> rebuilt = new List<SpriteClipFrame>(frameNames.Count);
            for (int i = 0; i < frameNames.Count; i++)
            {
                int ms = i < durations.Count ? durations[i] : -1;
                SpriteClipFrame clipFrame = new SpriteClipFrame
                {
                    frame = frameNames[i],
                    duration = fixedFps <= 0f && baseMs > 0 && ms > 0 ? (float)ms / baseMs : 1f,
                };

                if (i < previous.Count && previous[i]?.events != null)
                {
                    clipFrame.events = previous[i].events;
                }

                rebuilt.Add(clipFrame);
            }

            clip.frames = rebuilt;
            if (previous.Count > frameNames.Count)
            {
                report.Warnings.Add($"애니메이션 '{clipName}' 의 칸이 {previous.Count} 개에서 {frameNames.Count} 개로 줄어 뒤쪽 칸의 이벤트가 사라졌습니다.");
            }

            sheet.MarkDirty();
        }

        #endregion
    }
}
