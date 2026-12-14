using System;
using System.Collections.Generic;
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
    /// JSON 다시 가져오기가 JSON 에서 사라진 태그의 애니메이션을 정리하고, 직접 만든 애니메이션과 타임라인 결과는 남기는지 확인합니다.
    /// </summary>
    /// <remarks>
    /// Assets 아래 임시 폴더에 작은 PNG(8x8 칸 4 개)와 Aseprite JSON(Array)을 만들어 가져오고, 끝나면 폴더를 지웁니다.
    /// </remarks>
    public sealed class SpriteSheetImporterTests
    {
        #region Constants

        private const int CellSize = 8;
        private const int FrameCount = 4;
        private const string VanishedText = "JSON 에서 사라져";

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
            WriteTexture(_texturePath);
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
        public void RenamedTag_RemovesOldClip_AndCreatesNewOne()
        {
            SpriteSheetAsset sheet = CreateSheet("a");

            WriteJson("b");
            SpriteSheetBaker.Report report = SpriteSheetImporter.Import(sheet);

            Assert.IsTrue(report.Success, report.Error);
            Assert.IsNull(sheet.FindClip("a"));
            Assert.IsNotNull(sheet.FindClip("b"));
            Assert.AreEqual(1, CountWarnings(report, VanishedText));
            CollectionAssert.AreEqual(new[] { "b" }, sheet.BakeSettings.importedClips);
        }

        [Test]
        public void UserClip_IsKept_OnReimport()
        {
            SpriteSheetAsset sheet = CreateSheet("a");
            sheet.Clips.Add(MakeClip("c", "f 0"));

            WriteJson("b");
            SpriteSheetBaker.Report report = SpriteSheetImporter.Import(sheet);

            Assert.IsTrue(report.Success, report.Error);
            Assert.IsNotNull(sheet.FindClip("c"));
            CollectionAssert.DoesNotContain(sheet.BakeSettings.importedClips, "c");
        }

        [Test]
        public void TimelineOwnedClip_IsKept_EvenWhenRecordedAsImported()
        {
            SpriteSheetAsset sheet = CreateSheet("a");
            SpriteTimelineAsset timeline = CreateTimelineAsset(sheet, "t");
            SpriteSheetBaker.Report bake = SpriteTimelineBaker.Bake(timeline);
            Assert.IsTrue(bake.Success, bake.Error);
            Assert.IsTrue(timeline.OwnsClip("t"));
            CollectionAssert.DoesNotContain(sheet.BakeSettings.importedClips, "t");

            //== 다시 가져와도 타임라인 결과는 남습니다.
            SpriteSheetBaker.Report report = SpriteSheetImporter.Import(sheet);
            Assert.IsTrue(report.Success, report.Error);
            Assert.IsNotNull(sheet.FindClip("t"));

            //== 예전에 태그 t 로 만든 기록이 남아 있어도(태그를 지운 경우) 소유가 타임라인이면 지우지 않습니다.
            sheet.BakeSettings.importedClips.Add("t");
            report = SpriteSheetImporter.Import(sheet);
            Assert.IsTrue(report.Success, report.Error);
            Assert.IsNotNull(sheet.FindClip("t"));
            Assert.AreEqual(0, CountWarnings(report, VanishedText));
        }

        [Test]
        public void LegacySheet_RemovesOnlyClipsWhoseFramesAreAllMissing()
        {
            SpriteSheetAsset sheet = CreateSheet("a");
            sheet.BakeSettings.importedClips.Clear();
            sheet.BakeSettings.importedClipsTracked = false;
            sheet.Clips.Add(MakeClip("user", "f 0"));
            sheet.Clips.Add(MakeClip("old", "gone 0", "gone 1"));
            sheet.MarkDirty();

            SpriteSheetBaker.Report report = SpriteSheetImporter.Import(sheet);

            Assert.IsTrue(report.Success, report.Error);
            Assert.IsNull(sheet.FindClip("old"));
            Assert.IsNotNull(sheet.FindClip("user"));
            Assert.IsNotNull(sheet.FindClip("a"));
            Assert.IsTrue(sheet.BakeSettings.importedClipsTracked);

            //== 정리는 한 번뿐입니다. 다시 빈 애니메이션을 넣어도 다음 가져오기는 지우지 않습니다.
            sheet.Clips.Add(MakeClip("old2", "gone 2"));
            sheet.MarkDirty();
            report = SpriteSheetImporter.Import(sheet);
            Assert.IsTrue(report.Success, report.Error);
            Assert.IsNotNull(sheet.FindClip("old2"));
        }

        [Test]
        public void TagNamedLikeUnbakedTimeline_Warns()
        {
            SpriteSheetAsset sheet = CreateSheet("a");
            CreateTimelineAsset(sheet, "a");

            SpriteSheetBaker.Report report = SpriteSheetImporter.Import(sheet);

            Assert.IsTrue(report.Success, report.Error);
            Assert.AreEqual(1, CountWarnings(report, "타임라인 이름과 같습니다"));
        }

        [Test]
        public void FailedImport_KeepsImportedClips()
        {
            SpriteSheetAsset sheet = CreateSheet("a");
            List<string> before = new List<string>(sheet.BakeSettings.importedClips);

            AssetDatabase.DeleteAsset(_texturePath);
            WriteJson("b");
            SpriteSheetBaker.Report report = SpriteSheetImporter.Import(sheet);

            Assert.IsFalse(report.Success);
            CollectionAssert.AreEqual(before, sheet.BakeSettings.importedClips);
            Assert.IsNotNull(sheet.FindClip("a"));
        }

        #endregion

        #region Private Helpers

        private SpriteSheetAsset CreateSheet(params string[] tags)
        {
            WriteJson(tags);
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(_jsonPath);
            Assert.IsNotNull(sheet, "JSON 에서 시트를 만들지 못했습니다.");
            CollectionAssert.AreEqual(tags, sheet.BakeSettings.importedClips);
            return sheet;
        }

        private SpriteTimelineAsset CreateTimelineAsset(SpriteSheetAsset sheet, string timelineName)
        {
            SpriteTimelineAsset asset = ScriptableObject.CreateInstance<SpriteTimelineAsset>();
            asset.Sheet = sheet;
            SpriteTimeline timeline = new SpriteTimeline { name = timelineName, loop = true, lengthMs = 0 };
            SpriteTimelineLayer layer = new SpriteTimelineLayer { name = "base", muted = false };
            layer.blocks.Add(new SpriteTimelineBlock
            {
                kind = SpriteTimelineBlockKind.Frame,
                source = "f 0",
                startMs = 0,
                durationMs = 100,
                alignSocket = string.Empty,
            });
            timeline.layers.Add(layer);
            asset.Timelines.Add(timeline);
            string path = $"{_folder}/{timelineName}_Timeline.asset";
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return asset;
        }

        private static SpriteClip MakeClip(string name, params string[] frames)
        {
            SpriteClip clip = new SpriteClip { name = name, fps = 10f, loop = true };
            foreach (string frame in frames)
            {
                clip.frames.Add(new SpriteClipFrame { frame = frame });
            }

            return clip;
        }

        private static int CountWarnings(SpriteSheetBaker.Report report, string text)
        {
            int count = 0;
            foreach (string warning in report.Warnings)
            {
                if (warning.Contains(text))
                {
                    count++;
                }
            }

            return count;
        }

        //== 가로로 칸 4 개(8x8)가 있는 불투명 PNG.
        private static void WriteTexture(string assetPath)
        {
            Texture2D texture = new Texture2D(CellSize * FrameCount, CellSize, TextureFormat.RGBA32, false);
            try
            {
                Color32[] pixels = new Color32[texture.width * texture.height];
                for (int i = 0; i < pixels.Length; i++)
                {
                    byte shade = (byte)(40 + (i % texture.width) / CellSize * 50);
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

        //== Aseprite Array 형식 JSON. 태그마다 프레임 0~1 을 씁니다(태그가 여러 개면 같은 범위).
        private void WriteJson(params string[] tags)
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

            builder.Append("],\"meta\":{\"image\":\"sheet.png\",\"size\":{\"w\":").Append(CellSize * FrameCount).Append(",\"h\":").Append(CellSize).Append("},\"frameTags\":[");
            for (int i = 0; i < tags.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                builder.Append("{\"name\":\"").Append(tags[i]).Append("\",\"from\":0,\"to\":1,\"direction\":\"forward\"}");
            }

            builder.Append("]}}");
            File.WriteAllText(FileUtil.GetPhysicalPath(_jsonPath), builder.ToString());
            AssetDatabase.ImportAsset(_jsonPath, ImportAssetOptions.ForceSynchronousImport);
        }

        #endregion
    }
}
