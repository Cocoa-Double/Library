using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Editor.SpriteAnimation;
using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 변형 에셋 굽기(색 바꾸기)와 스킨 흐름(타임라인을 구운 시트 → 변형)을 실제 에셋으로 확인합니다.
    /// 결과 시트가 원본과 같은 이름·크기·피벗을 갖고 지정한 색만 바뀌는지, 타임라인 결과도 옮기는지, 타임라인을 다시 굽거나 원본을 다시 가져오면 변형이 자동으로 다시 구워지는지 봅니다.
    /// </summary>
    /// <remarks>
    /// Assets 아래 임시 폴더에 8x8 칸 4 개 PNG 와 Aseprite JSON(태그 idle = 0~1, walk = 2~3)을 만들고, 끝나면 폴더를 지웁니다.
    /// 칸 i 의 색은 (40 + 50i, 80, 160) 입니다.
    /// </remarks>
    public sealed class SpriteSheetVariantBakeTests
    {
        #region Constants

        private const int CellSize = 8;
        private const int FrameCount = 4;

        #endregion

        #region Fields

        private string _folder;
        private string _jsonPath;
        private string _texturePath;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            string name = "__CocoaLibTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            _folder = "Assets/" + name;
            _texturePath = _folder + "/sheet.png";
            _jsonPath = _folder + "/sheet.json";
            WriteTexture(_texturePath, 40);
            WriteJson();
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_folder) && AssetDatabase.IsValidFolder(_folder))
            {
                AssetDatabase.DeleteAsset(_folder);
            }
        }

        #endregion

        #region Tests

        [Test]
        public void Variant_KeepsLayout_AndChangesOnlyMappedColorsOutsideExcludedRegion()
        {
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(_jsonPath);
            Assert.IsNotNull(sheet);
            SpriteSheetVariantAsset variant = CreateVariant(sheet);

            SpriteSheetBaker.Report report = SpriteSheetVariantBaker.Bake(variant);
            Assert.IsTrue(report.Success, report.Error);
            SpriteSheetAsset output = variant.Output;
            Assert.AreEqual(sheet.Frames.Count, output.Frames.Count);
            Assert.AreEqual(sheet.Clips.Count, output.Clips.Count);
            for (int i = 0; i < sheet.Frames.Count; i++)
            {
                SpriteFrame source = sheet.Frames[i];
                SpriteFrame result = output.Frames[i];
                Assert.AreEqual(source.name, result.name);
                Assert.AreEqual(source.sprite.rect, result.sprite.rect);
                Assert.AreEqual(source.sprite.pivot, result.sprite.pivot);
                Assert.AreEqual(source.sprite.pixelsPerUnit, result.sprite.pixelsPerUnit);
            }

            Assert.AreEqual(sheet.FindClip("idle").frames.Count, output.FindClip("idle").frames.Count);
            Assert.AreEqual(sheet.GetClipDuration("walk"), output.GetClipDuration("walk"), 1e-6f);

            //== 칸 1 은 아래 절반만 빨강이고(위 절반은 제외 영역), 칸 0 은 그대로입니다.
            Color32[] pixels = ReadPng(AssetDatabase.GetAssetPath(variant.Pages[0]), out int width, out _);
            Assert.AreEqual(new Color32(250, 10, 10, 255), pixels[1 * CellSize + 1]);
            Assert.AreEqual(new Color32(90, 80, 160, 255), pixels[6 * width + 1 * CellSize + 1]);
            Assert.AreEqual(new Color32(40, 80, 160, 255), pixels[1]);
            Assert.IsFalse(SpriteSheetVariantBaker.IsStale(variant));
            StringAssert.StartsWith("cocoalib.variant:", ((TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(variant.Pages[0]))).userData);
        }

        [Test]
        public void Variant_CarriesTimelineOutputs_AndFollowsTimelineRebake()
        {
            //== 스킨 흐름: 타임라인을 기본 시트에 굽고, 그 시트를 원본으로 하는 변형이 타임라인 결과까지 색만 바꿔 옮깁니다.
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(_jsonPath);
            SpriteTimelineAsset asset = CreateTimeline(sheet);
            Assert.IsTrue(SpriteTimelineBaker.Bake(asset).Success);
            SpriteSheetVariantAsset variant = CreateVariant(sheet);
            Assert.IsTrue(variant.IncludeTimelineOutputs, "새 변형 에셋은 타임라인 결과 포함이 기본입니다.");
            Assert.IsTrue(SpriteSheetVariantBaker.Bake(variant).Success);

            SpriteSheetAsset output = variant.Output;
            Assert.IsNotNull(output.FindClip("mix"));
            Assert.AreEqual(sheet.FindClip("mix").frames.Count, output.FindClip("mix").frames.Count);
            foreach (string frameName in asset.OwnedFrames)
            {
                SpriteFrame source = sheet.GetFrame(sheet.FindFrameIndex(frameName));
                SpriteFrame result = output.GetFrame(output.FindFrameIndex(frameName));
                Assert.IsNotNull(result?.sprite, frameName);
                Assert.AreEqual(source.sprite.rect.size, result.sprite.rect.size);
                Assert.AreEqual(source.sprite.pivot, result.sprite.pivot);
                Assert.AreEqual(AssetDatabase.GetAssetPath(variant), AssetDatabase.GetAssetPath(result.sprite));
            }

            //== 타임라인을 고쳐 다시 구우면 변형도 이어서 다시 구워져 최신이 됩니다.
            string variantSignature = variant.BakedSignature;
            asset.Timelines[0].layers[1].blocks[0].offset = new Vector2Int(3, 0);
            Assert.IsTrue(SpriteTimelineBaker.Bake(asset).Success);
            Assert.AreNotEqual(variantSignature, variant.BakedSignature);
            Assert.IsFalse(SpriteSheetVariantBaker.IsStale(variant));
            Assert.IsNotNull(output.FindClip("mix"));
        }

        [Test]
        public void Variant_WithoutTimelineOutputs_SkipsTimelineResults()
        {
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(_jsonPath);
            SpriteTimelineAsset asset = CreateTimeline(sheet);
            Assert.IsTrue(SpriteTimelineBaker.Bake(asset).Success);
            SpriteSheetVariantAsset variant = CreateVariant(sheet);
            variant.IncludeTimelineOutputs = false;
            Assert.IsTrue(SpriteSheetVariantBaker.Bake(variant).Success);
            Assert.IsNull(variant.Output.FindClip("mix"));
            Assert.IsNotNull(variant.Output.FindClip("idle"));
        }

        [Test]
        public void ReimportingSource_RebakesTimelineThenVariantAutomatically()
        {
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(_jsonPath);
            SpriteTimelineAsset asset = CreateTimeline(sheet);
            Assert.IsTrue(SpriteTimelineBaker.Bake(asset).Success);
            SpriteSheetVariantAsset variant = CreateVariant(sheet);
            Assert.IsTrue(SpriteSheetVariantBaker.Bake(variant).Success);
            string variantSignature = variant.BakedSignature;
            string timelineSignature = asset.BakedSignature;

            //== 원본 텍스처를 다시 그리고 가져오면 타임라인 → 변형 순서로 다시 구워져 모두 최신이 됩니다.
            WriteTexture(_texturePath, 45);
            SpriteSheetBaker.Report report = SpriteSheetImporter.Import(sheet);
            Assert.IsTrue(report.Success, report.Error);
            Assert.AreNotEqual(timelineSignature, asset.BakedSignature);
            Assert.IsFalse(SpriteTimelineBaker.IsStale(asset));
            Assert.AreNotEqual(variantSignature, variant.BakedSignature);
            Assert.IsFalse(SpriteSheetVariantBaker.IsStale(variant));
            Assert.IsNotNull(variant.Output.FindClip("mix"));
        }

        #endregion

        #region Helpers

        //== 칸 1 의 색을 빨강으로 바꾸되, 프레임 "f 1" 의 위쪽(4 번째 줄부터)은 제외 영역으로 뺍니다. 영역은 피벗 기준이라 실제 피벗에서 계산합니다.
        private SpriteSheetVariantAsset CreateVariant(SpriteSheetAsset sheet)
        {
            SpriteSheetVariantAsset variant = ScriptableObject.CreateInstance<SpriteSheetVariantAsset>();
            variant.Source = sheet;
            Vector2 pivot = sheet.Frames[1].sprite.pivot;
            SpriteColorSwapRule rule = new SpriteColorSwapRule { label = "cell1" };
            rule.colors.Add(new SpriteColorPair { from = new Color32(90, 80, 160, 255), to = new Color32(250, 10, 10, 255) });
            rule.regions.Add(new SpriteColorRegion { exclude = true, rect = new RectInt(-100, Mathf.RoundToInt(4f - pivot.y), 200, 100), frameFilter = "f 1" });
            variant.ColorRules.Add(rule);
            AssetDatabase.CreateAsset(variant, _folder + "/variant.asset");
            Assert.IsNotNull(SpriteSheetVariantBaker.CreateOutputSheet(variant));
            return variant;
        }

        private SpriteTimelineAsset CreateTimeline(SpriteSheetAsset sheet)
        {
            SpriteTimelineAsset asset = ScriptableObject.CreateInstance<SpriteTimelineAsset>();
            asset.Sheet = sheet;
            asset.Timelines.Add(MakeTimeline());
            AssetDatabase.CreateAsset(asset, _folder + "/timeline.asset");
            return asset;
        }

        //== 프레임 f 1 위에 프레임 f 2 를 2 픽셀 옮겨 겹친 100 ms 타임라인. f 1 이 스킨에서 빨강이라 변형 결과에서 색이 바뀝니다.
        private static SpriteTimeline MakeTimeline()
        {
            SpriteTimeline timeline = new SpriteTimeline { name = "mix", loop = true };
            SpriteTimelineLayer bottom = new SpriteTimelineLayer { name = "bottom" };
            bottom.blocks.Add(new SpriteTimelineBlock { kind = SpriteTimelineBlockKind.Frame, source = "f 1", startMs = 0, durationMs = 100 });
            SpriteTimelineLayer top = new SpriteTimelineLayer { name = "top" };
            top.blocks.Add(new SpriteTimelineBlock { kind = SpriteTimelineBlockKind.Frame, source = "f 2", startMs = 0, durationMs = 100, offset = new Vector2Int(2, 0) });
            timeline.layers.Add(bottom);
            timeline.layers.Add(top);
            return timeline;
        }

        private static Color32[] ReadPng(string assetPath, out int width, out int height)
        {
            Texture2D texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert.IsTrue(texture.LoadImage(File.ReadAllBytes(FileUtil.GetPhysicalPath(assetPath))));
                width = texture.width;
                height = texture.height;
                return texture.GetPixels32();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        private static void WriteTexture(string assetPath, int baseShade)
        {
            Texture2D texture = new Texture2D(CellSize * FrameCount, CellSize, TextureFormat.RGBA32, false);
            try
            {
                Color32[] pixels = new Color32[texture.width * texture.height];
                for (int i = 0; i < pixels.Length; i++)
                {
                    byte shade = (byte)(baseShade + (i % texture.width) / CellSize * 50);
                    pixels[i] = new Color32(shade, 80, 160, 255);
                }

                texture.SetPixels32(pixels);
                File.WriteAllBytes(FileUtil.GetPhysicalPath(assetPath), texture.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
        }

        private void WriteJson()
        {
            StringBuilder builder = new StringBuilder();
            builder.Append("{\"frames\":[");
            for (int i = 0; i < FrameCount; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                builder.Append("{\"filename\":\"f ").Append(i).Append(".aseprite\",")
                    .Append("\"frame\":{\"x\":").Append(i * CellSize).Append(",\"y\":0,\"w\":").Append(CellSize).Append(",\"h\":").Append(CellSize).Append("},")
                    .Append("\"rotated\":false,\"trimmed\":false,")
                    .Append("\"spriteSourceSize\":{\"x\":0,\"y\":0,\"w\":").Append(CellSize).Append(",\"h\":").Append(CellSize).Append("},")
                    .Append("\"sourceSize\":{\"w\":").Append(CellSize).Append(",\"h\":").Append(CellSize).Append("},")
                    .Append("\"duration\":100}");
            }

            builder.Append("],\"meta\":{\"image\":\"sheet.png\",\"size\":{\"w\":").Append(CellSize * FrameCount).Append(",\"h\":").Append(CellSize).Append("},\"frameTags\":[")
                .Append("{\"name\":\"idle\",\"from\":0,\"to\":1,\"direction\":\"forward\"},")
                .Append("{\"name\":\"walk\",\"from\":2,\"to\":3,\"direction\":\"forward\"}")
                .Append("]}}");
            File.WriteAllText(FileUtil.GetPhysicalPath(_jsonPath), builder.ToString());
            AssetDatabase.ImportAsset(_jsonPath, ImportAssetOptions.ForceSynchronousImport);
        }

        #endregion
    }
}
