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
    //== 다시 굽기 필요 판단에 쓰는 요약 값.
    public static partial class SpriteTimelineBaker
    {
        #region Private Helpers - Signature

        private static void AppendFrameSignature(StringBuilder builder, SpriteSheetAsset sheet, string frameName, List<string> texturePaths)
        {
            builder.Append("|F").Append(frameName).Append(':');
            SpriteFrame frame = sheet.GetFrame(sheet.FindFrameIndex(frameName));
            if (frame == null)
            {
                builder.Append("null");
                return;
            }

            Sprite sprite = frame.sprite;
            if (sprite == null)
            {
                builder.Append("nosprite");
            }
            else
            {
                Rect rect = sprite.rect;
                builder.Append(FormatFloat(rect.x)).Append(',').Append(FormatFloat(rect.y)).Append(',')
                    .Append(FormatFloat(rect.width)).Append(',').Append(FormatFloat(rect.height)).Append(',')
                    .Append(FormatFloat(sprite.pivot.x)).Append(',').Append(FormatFloat(sprite.pivot.y));

                string texturePath = sprite.texture != null ? AssetDatabase.GetAssetPath(sprite.texture) : null;
                builder.Append('@').Append(texturePath ?? "null");
                if (!string.IsNullOrEmpty(texturePath) && !texturePaths.Contains(texturePath))
                {
                    texturePaths.Add(texturePath);
                }
            }

            if (frame.sockets != null)
            {
                foreach (SpriteSocket socket in frame.sockets)
                {
                    if (socket != null)
                    {
                        builder.Append(';').Append(socket.name).Append('=').Append(FormatFloat(socket.position.x)).Append(',').Append(FormatFloat(socket.position.y));
                    }
                }
            }
        }

        private static string FormatFloat(float value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        #endregion

        #region Public API - Signature

        /// <summary>타임라인, 굽기 설정, 시트, 재료 프레임과 텍스처를 요약한 값. 마지막 굽기와 다르면 다시 구워야 합니다.</summary>
        public static string ComputeSignature(SpriteTimelineAsset asset)
        {
            StringBuilder builder = new StringBuilder();
            builder.Append(JsonUtility.ToJson(asset.Output));
            SpriteSheetAsset sheet = asset.Sheet;
            if (sheet == null)
            {
                builder.Append("|sheet:null");
                return Hash128.Compute(builder.ToString()).ToString();
            }

            builder.Append("|sheet:").Append(AssetDatabase.GetAssetPath(sheet));
            builder.Append('|').Append(sheet.BakedSignature);
            builder.Append('|').Append(FormatFloat(sheet.DefaultFps));
            builder.Append('|').Append(SpriteSheetBaker.GetSettingsSignature(sheet.BakeSettings));

            //== 타임라인 내용과, 블록이 쓰는 애니메이션과 프레임을 모읍니다(꺼진 레이어 포함).
            List<string> clipNames = new List<string>();
            List<string> frameNames = new List<string>();
            HashSet<string> seenClips = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> seenFrames = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteTimeline timeline in asset.Timelines)
            {
                builder.Append("|T").Append(timeline != null ? JsonUtility.ToJson(timeline) : "null");
                if (timeline?.layers == null)
                {
                    continue;
                }

                foreach (SpriteTimelineLayer layer in timeline.layers)
                {
                    if (layer?.blocks == null)
                    {
                        continue;
                    }

                    foreach (SpriteTimelineBlock block in layer.blocks)
                    {
                        if (block == null || string.IsNullOrEmpty(block.source))
                        {
                            continue;
                        }

                        if (block.kind == SpriteTimelineBlockKind.Clip)
                        {
                            if (seenClips.Add(block.source))
                            {
                                clipNames.Add(block.source);
                            }
                        }
                        else if (seenFrames.Add(block.source))
                        {
                            frameNames.Add(block.source);
                        }
                    }
                }
            }

            foreach (string clipName in clipNames)
            {
                SpriteClip clip = sheet.FindClip(clipName);
                builder.Append("|C").Append(clipName).Append(':').Append(clip != null ? JsonUtility.ToJson(clip) : "null");
                if (clip?.frames == null)
                {
                    continue;
                }

                foreach (SpriteClipFrame clipFrame in clip.frames)
                {
                    if (clipFrame != null && !string.IsNullOrEmpty(clipFrame.frame) && seenFrames.Add(clipFrame.frame))
                    {
                        frameNames.Add(clipFrame.frame);
                    }
                }
            }

            List<string> texturePaths = new List<string>();
            foreach (string frameName in frameNames)
            {
                AppendFrameSignature(builder, sheet, frameName, texturePaths);
            }

            foreach (string texturePath in texturePaths)
            {
                builder.Append("|X").Append(texturePath).Append(':').Append(AssetDatabase.GetAssetDependencyHash(texturePath).ToString());
            }

            return Hash128.Compute(builder.ToString()).ToString();
        }

        #endregion
    }
}
