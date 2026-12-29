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
    //== 타임라인 에셋의 소유 확인, 이름 풀기, 예전 소유 기록 옮기기.
    public static partial class SpriteTimelineBaker
    {
        #region Internal API

        /// <summary>
        /// 시트 가져오기가 태그를 실제로 이 이름의 애니메이션에 적용하기 직전에 부릅니다. 타임라인 에셋이 만든 애니메이션이면 그 에셋의 소유에서 빼고 true 를 돌려줍니다.
        /// 그러면 다음 타임라인 굽기는 태그의 애니메이션을 덮어쓰지 않고 이름 충돌을 알립니다.
        /// </summary>
        internal static bool ReleaseClipName(List<SpriteTimelineAsset> owners, string clipName, SpriteSheetBaker.Report report)
        {
            bool released = false;
            foreach (SpriteTimelineAsset asset in owners)
            {
                if (asset == null || !asset.OwnsClip(clipName))
                {
                    continue;
                }

                asset.ReleaseClip(clipName);
                EditorUtility.SetDirty(asset);
                released = true;
                report.Warnings.Add($"태그 '{clipName}' 가 타임라인 에셋 '{asset.name}' 이 만든 애니메이션과 이름이 같아 태그 내용으로 새로 만들었습니다. 타임라인 이름을 바꾸고 다시 구우세요.");
            }

            return released;
        }

        //== 타임라인 이름과 같은 애니메이션이 이미 있을 때 원인별 안내: JSON 태그로 만든 것, 칸이 모두 사라진 빈 애니메이션, 그 밖.
        private static string DescribeClipConflict(SpriteSheetAsset sheet, string name)
        {
            List<string> imported = sheet.BakeSettings.importedClips;
            if (imported != null && imported.Contains(name))
            {
                return $"JSON 태그 또는 이름 묶음 '{name}' 와 이름이 같습니다. 태그나 타임라인 이름을 바꾸세요.";
            }

            if (SpriteSheetImporter.HasOnlyMissingFrames(sheet, sheet.FindClip(name)))
            {
                return $"빈 애니메이션 '{name}' 가 남아 있습니다. 시트 다시 가져오기로 정리되지 않으면 시트 편집 창에서 지우세요.";
            }

            return $"시트에 이 타임라인 에셋이 만들지 않은 애니메이션 '{name}' 이 이미 있어 덮어쓰지 않습니다. 타임라인 이름을 바꾸세요.";
        }

        /// <summary>이 프레임이 이 타임라인 에셋이 만든 것인지. 스프라이트가 이 에셋의 하위 에셋이거나, 스프라이트가 사라졌고 이름이 소유 목록에 있으면(결과 시트가 지금 시트일 때) 그렇습니다.</summary>
        internal static bool IsOwnFrame(SpriteTimelineAsset asset, string assetPath, SpriteFrame frame)
        {
            return DerivedAssetOwnership.IsOwnFrame(asset, assetPath, frame);
        }

        /// <summary>타임라인 에셋 목록 캐시를 비웁니다. .asset 이 임포트·삭제·이동되면 부릅니다.</summary>
        internal static void InvalidateAssetCache()
        {
            AllAssets.Invalidate();
        }

        #endregion

        #region Private Helpers - Ownership

        //== 에셋을 복제하면 소유 기록과 텍스처 목록이 원본 것을 가리키므로, GUID 가 다르면 물려받은 기록을 버리고 true 를 돌려줍니다.
        //== GUID 가 비어 있는 예전 에셋은 확인할 수 있는 소유만 남깁니다(MigrateLegacyOwnership).
        private static bool EnsureOwnerGuid(SpriteTimelineAsset asset)
        {
            return DerivedAssetOwnership.EnsureOwnerGuid(asset, AssetDatabase.GetAssetPath(asset), MigrateLegacyOwnership);
        }

        //== GUID 기록이 없던 때의 소유 목록을 확인합니다. 프레임은 결과 시트(없으면 대상 시트)의 그 프레임 스프라이트가 이 에셋의 하위 에셋일 때만,
        //== 애니메이션은 모든 칸이 그런 프레임일 때만 남기고 나머지는 버립니다.
        private static void MigrateLegacyOwnership(SpriteSheetDerivedAsset derived, string assetPath)
        {
            SpriteTimelineAsset asset = (SpriteTimelineAsset)derived;
            SpriteSheetAsset sheet = asset.BakedSheet != null ? asset.BakedSheet : asset.Sheet;
            if (sheet == null)
            {
                asset.ClearOwnedOutput();
                return;
            }

            sheet.MarkDirty();
            HashSet<string> frames = new HashSet<string>(StringComparer.Ordinal);
            foreach (string frameName in asset.OwnedFrames)
            {
                SpriteFrame frame = sheet.GetFrame(sheet.FindFrameIndex(frameName));
                if (frame != null && frame.sprite != null && AssetDatabase.GetAssetPath(frame.sprite) == assetPath)
                {
                    frames.Add(frameName);
                }
            }

            List<string> clips = new List<string>();
            foreach (string clipName in asset.OwnedClips)
            {
                SpriteClip clip = sheet.FindClip(clipName);
                if (clip?.frames == null || clip.frames.Count == 0)
                {
                    continue;
                }

                bool allOwn = true;
                foreach (SpriteClipFrame clipFrame in clip.frames)
                {
                    if (clipFrame == null || !frames.Contains(clipFrame.frame))
                    {
                        allOwn = false;
                        break;
                    }
                }

                if (allOwn)
                {
                    clips.Add(clipName);
                }
            }

            asset.SetOwnedOutput(sheet, new List<string>(frames), clips);
        }

        #endregion
    }
}
