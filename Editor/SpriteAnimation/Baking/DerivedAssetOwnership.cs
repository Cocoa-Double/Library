using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 다른 시트에 결과를 넣는 에셋(타임라인·변형 에셋)의 소유 기록을 다루는 공통 코드입니다.
    /// </summary>
    internal static class DerivedAssetOwnership
    {
        #region Public API

        /// <summary>기록된 GUID 가 있고 지금 GUID 와 다른지(복제한 에셋). 에셋을 고치지 않습니다.</summary>
        public static bool IsDuplicatedOwner(SpriteSheetDerivedAsset asset, string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath) || string.IsNullOrEmpty(asset.OwnerGuid))
            {
                return false;
            }

            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            return !string.IsNullOrEmpty(guid) && asset.OwnerGuid != guid;
        }

        /// <summary>
        /// 에셋을 복제하면 소유 기록과 텍스처 목록이 원본 것을 가리키므로, GUID 가 다르면 물려받은 기록을 버리고 true 를 돌려줍니다.
        /// GUID 가 비어 있는 예전 에셋은 migrateLegacy 가 있으면 그것으로 확인할 수 있는 소유만 남깁니다.
        /// </summary>
        public static bool EnsureOwnerGuid(SpriteSheetDerivedAsset asset, string assetPath, Action<SpriteSheetDerivedAsset, string> migrateLegacy = null)
        {
            if (string.IsNullOrEmpty(assetPath))
            {
                return false;
            }

            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            if (string.IsNullOrEmpty(guid) || asset.OwnerGuid == guid)
            {
                return false;
            }

            bool cleared = false;
            if (!string.IsNullOrEmpty(asset.OwnerGuid))
            {
                asset.ClearOwnedOutput();
                asset.Pages.Clear();
                cleared = true;
            }
            else if (migrateLegacy != null && (asset.OwnedFrames.Count > 0 || asset.OwnedClips.Count > 0))
            {
                migrateLegacy(asset, assetPath);
            }

            asset.OwnerGuid = guid;
            EditorUtility.SetDirty(asset);
            return cleared;
        }

        /// <summary>이 프레임이 이 에셋이 만든 것인지. 스프라이트가 이 에셋의 하위 에셋이거나, 스프라이트가 사라졌고 이름이 소유 목록에 있으면(결과 시트가 지금 시트일 때) 그렇습니다.</summary>
        public static bool IsOwnFrame(SpriteSheetDerivedAsset asset, string assetPath, SpriteFrame frame)
        {
            if (frame == null)
            {
                return false;
            }

            if (frame.sprite != null)
            {
                return AssetDatabase.GetAssetPath(frame.sprite) == assetPath;
            }

            return asset.OwnsFrame(frame.name);
        }

        /// <summary>
        /// 이 에셋이 시트에 넣은 프레임과 애니메이션을 시트에서 뺍니다. 같은 이름의 애니메이션이 여럿이면 첫 번째만 뺍니다.
        /// 타임라인 에셋은 스프라이트가 사라진 프레임을 결과 시트가 지금 시트인지 따지지 않고 소유 목록 이름으로 찾습니다(Sheet 가 도구 밖에서 바뀐 경우에도 이전 시트를 비우도록).
        /// </summary>
        public static void RemoveOutput(SpriteSheetDerivedAsset asset, string assetPath, SpriteSheetAsset sheet)
        {
            if (asset is SpriteTimelineAsset)
            {
                HashSet<string> ownedFrames = new HashSet<string>(asset.OwnedFrames, StringComparer.Ordinal);
                sheet.Frames.RemoveAll(frame => frame != null
                    && (frame.sprite != null ? AssetDatabase.GetAssetPath(frame.sprite) == assetPath : ownedFrames.Contains(frame.name)));
            }
            else
            {
                sheet.Frames.RemoveAll(frame => IsOwnFrame(asset, assetPath, frame));
            }

            foreach (string clipName in asset.OwnedClips)
            {
                int index = sheet.Clips.FindIndex(clip => clip != null && string.Equals(clip.name, clipName, StringComparison.Ordinal));
                if (index >= 0)
                {
                    sheet.Clips.RemoveAt(index);
                }
            }

            sheet.MarkDirty();
            EditorUtility.SetDirty(sheet);
        }

        /// <summary>
        /// 결과를 넣을 시트를 바꿉니다. 이전 시트에 이 에셋이 넣은 결과가 있으면 지울지 묻고, 어느 쪽이든 소유 기록은 지워 새 시트의 이름을 자기 것으로 여기지 않게 합니다.
        /// 시트 바꾸기와 결과 지우기는 한 번의 Undo 로 되돌릴 수 있습니다.
        /// </summary>
        /// <param name="describeOutput">이전 시트, 애니메이션 수, 프레임 수로 확인 창 본문을 만듭니다.</param>
        public static void ChangeTarget(SpriteSheetDerivedAsset asset, string title, Func<SpriteSheetAsset, int, int, string> describeOutput, Action changeTarget,
            Action<SpriteSheetDerivedAsset, string> migrateLegacy = null)
        {
            Undo.RecordObject(asset, title);
            string assetPath = AssetDatabase.GetAssetPath(asset);
            EnsureOwnerGuid(asset, assetPath, migrateLegacy);
            SpriteSheetAsset oldSheet = asset.BakedSheet;
            if (oldSheet != null && (asset.OwnedClips.Count > 0 || asset.OwnedFrames.Count > 0)
                && EditorUtility.DisplayDialog(title, describeOutput(oldSheet, asset.OwnedClips.Count, asset.OwnedFrames.Count), "지우기", "남겨 두기"))
            {
                Undo.RecordObject(oldSheet, title);
                RemoveOutput(asset, assetPath, oldSheet);
            }

            asset.ClearOwnedOutput();
            changeTarget();
            EditorUtility.SetDirty(asset);
        }

        /// <summary>소유한 애니메이션이 시트에서 사라졌거나 구운 텍스처가 없어졌는지. 다시 굽기 필요 판단의 끝부분입니다.</summary>
        public static bool HasMissingClipsOrPages(SpriteSheetDerivedAsset asset, SpriteSheetAsset sheet)
        {
            foreach (string clipName in asset.OwnedClips)
            {
                if (sheet.FindClip(clipName) == null)
                {
                    return true;
                }
            }

            foreach (Texture2D page in asset.Pages)
            {
                if (page == null)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 굽기 끝: 텍스처 목록과 요약(텍스처 목록을 바꾼 뒤 구함)을 기록하고 저장합니다. 굽기는 Undo 로 되돌릴 수 없으므로, Undo 가 소유 기록만 되돌려 시트와 어긋나지 않게 에셋과 시트들의 Undo 기록을 지웁니다.
        /// </summary>
        public static void FinishBake(SpriteSheetDerivedAsset asset, List<Texture2D> pages, Func<string> computeSignature, SpriteSheetAsset sheet, SpriteSheetAsset previousSheet)
        {
            asset.Pages.Clear();
            asset.Pages.AddRange(pages);
            asset.BakedSignature = computeSignature();
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            Undo.ClearUndo(asset);
            Undo.ClearUndo(sheet);
            if (previousSheet != null && previousSheet != sheet)
            {
                Undo.ClearUndo(previousSheet);
            }
        }

        #endregion
    }
}
