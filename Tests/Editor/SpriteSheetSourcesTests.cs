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
    /// 시트 하나에 여러 원본을 합쳐 굽는 경로(SpriteSheetBaker.BakeSources)를 실제 에셋으로 확인합니다.
    /// 두 JSON 합치기, 원본끼리 이름 충돌, 원본별 사라진 태그 정리, 추가 원본이 없을 때 요약 값 불변, TexturePacker Multipack, JSON 과 폴더 섞기,
    /// 한 원본 굽기로 돌아갈 때 사용자 JSON 텍스처(예전 이름 규칙에 맞는 것 포함)를 덮어쓰거나 지우지 않는지 봅니다.
    /// </summary>
    /// <remarks>
    /// Assets 아래 임시 폴더에 8x8 칸 PNG 와 Aseprite JSON(Array)을 만들고, 끝나면 폴더를 지웁니다. 프레임 이름은 "접두사 번호" 입니다.
    /// </remarks>
    public sealed class SpriteSheetSourcesTests
    {
        #region Constants

        private const int CellSize = 8;
        private const int FrameCount = 4;

        #endregion

        #region Fields

        private string _folder;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            string name = "__CocoaLibTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            _folder = "Assets/" + name;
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
        public void TwoJsonSources_MergeIntoOneSheet()
        {
            string a = WriteJson("a", "a", null, "idle");
            string b = WriteJson("b", "b", null, "walk");
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(a);
            Assert.IsNotNull(sheet);
            sheet.BakeSettings.extraSources.Add(new SpriteSheetSource { importSource = b });

            SpriteSheetBaker.Report report = SpriteSheetBaker.Bake(sheet);
            Assert.IsTrue(report.Success, report.Error);
            Assert.AreEqual(FrameCount * 2, sheet.Frames.Count);
            Assert.AreEqual("a 0", sheet.Frames[0].name);
            Assert.AreEqual("b 0", sheet.Frames[FrameCount].name);
            Assert.IsNotNull(sheet.FindClip("idle"));
            Assert.IsNotNull(sheet.FindClip("walk"));
            Assert.AreEqual(2, sheet.Pages.Count);

            //== 태그는 JSON 마다 자기 프레임 번호 기준입니다(b 의 0~1 은 시트의 4~5 번째 프레임).
            Assert.AreEqual("b 0", sheet.FindClip("walk").frames[0].frame);
            CollectionAssert.AreEqual(new[] { "idle" }, sheet.BakeSettings.importedClips);
            CollectionAssert.AreEqual(new[] { "walk" }, sheet.BakeSettings.extraSources[0].importedClips);
            CollectionAssert.AreEqual(new[] { FrameCount, FrameCount }, sheet.BakeSettings.sourceFrameCounts);
            Assert.IsFalse(SpriteSheetBaker.IsStale(sheet));
        }

        [Test]
        public void FrameNameConflictBetweenSources_FailsAndNamesBoth()
        {
            string a = WriteJson("a", "same", null, "idle");
            string b = WriteJson("b", "same", null, "walk");
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(a);
            sheet.BakeSettings.extraSources.Add(new SpriteSheetSource { importSource = b });
            int framesBefore = sheet.Frames.Count;

            SpriteSheetBaker.Report report = SpriteSheetBaker.Bake(sheet);
            Assert.IsFalse(report.Success);
            StringAssert.Contains("'same 0'", report.Error);
            StringAssert.Contains("원본 1", report.Error);
            StringAssert.Contains("원본 2", report.Error);
            Assert.AreEqual(framesBefore, sheet.Frames.Count, "실패하면 시트를 바꾸지 않습니다.");
        }

        [Test]
        public void ClipNameConflictBetweenSources_Fails()
        {
            string a = WriteJson("a", "a", null, "idle");
            string b = WriteJson("b", "b", null, "idle");
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(a);
            sheet.BakeSettings.extraSources.Add(new SpriteSheetSource { importSource = b });
            SpriteSheetBaker.Report report = SpriteSheetBaker.Bake(sheet);
            Assert.IsFalse(report.Success);
            StringAssert.Contains("'idle'", report.Error);
        }

        [Test]
        public void TagVanishedInOneSource_RemovesOnlyThatClip()
        {
            string a = WriteJson("a", "a", null, "idle");
            string b = WriteJson("b", "b", null, "walk", "run");
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(a);
            sheet.BakeSettings.extraSources.Add(new SpriteSheetSource { importSource = b });
            Assert.IsTrue(SpriteSheetBaker.Bake(sheet).Success);

            //== b 에서 run 태그를 지우고, a 에는 태그를 그대로 둡니다.
            WriteJson("b", "b", null, "walk");
            SpriteSheetBaker.Report report = SpriteSheetBaker.Bake(sheet);
            Assert.IsTrue(report.Success, report.Error);
            Assert.IsNull(sheet.FindClip("run"));
            Assert.IsNotNull(sheet.FindClip("walk"));
            Assert.IsNotNull(sheet.FindClip("idle"));
            CollectionAssert.AreEqual(new[] { "walk" }, sheet.BakeSettings.extraSources[0].importedClips);
            CollectionAssert.AreEqual(new[] { "idle" }, sheet.BakeSettings.importedClips);
        }

        [Test]
        public void SingleSource_SignatureUnchanged_ByEmptyExtraSource()
        {
            string a = WriteJson("a", "a", null, "idle");
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(a);
            string settingsSignature = SpriteSheetBaker.GetSettingsSignature(sheet.BakeSettings);
            string signature = SpriteSheetBaker.ComputeSignature(sheet);
            Assert.AreEqual(sheet.BakedSignature, signature);

            //== 빈 추가 원본은 요약에 들어가지 않아, 추가 원본 기능이 생겨도 예전 시트가 다시 굽기 필요로 바뀌지 않습니다.
            sheet.BakeSettings.extraSources.Add(new SpriteSheetSource());
            Assert.AreEqual(settingsSignature, SpriteSheetBaker.GetSettingsSignature(sheet.BakeSettings));
            Assert.AreEqual(signature, SpriteSheetBaker.ComputeSignature(sheet));
            Assert.IsFalse(SpriteSheetBaker.IsStale(sheet));

            sheet.BakeSettings.extraSources[0].importSource = WriteJson("b", "b", null, "walk");
            Assert.AreNotEqual(settingsSignature, SpriteSheetBaker.GetSettingsSignature(sheet.BakeSettings));
            Assert.IsTrue(SpriteSheetBaker.IsStale(sheet));
        }

        [Test]
        public void Multipack_FollowsRelatedJsons()
        {
            //== TexturePacker Multipack: 첫 JSON 이 함께 내보낸 JSON 을 가리킵니다(태그 없음 → 이름 묶음).
            string first = WriteJson("pack-0", "run_", new[] { "pack-1.json" });
            WriteJson("pack-1", "jump_", new[] { "pack-0.json" });
            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(first);
            Assert.IsNotNull(sheet);
            Assert.AreEqual(FrameCount * 2, sheet.Frames.Count);
            Assert.AreEqual(2, sheet.Pages.Count);
            CollectionAssert.AreEqual(new[] { _folder + "/pack-1.json" }, sheet.BakeSettings.relatedJsons);
            Assert.IsNotNull(sheet.FindClip("run"));
            Assert.IsNotNull(sheet.FindClip("jump"));
            Assert.AreNotSame(sheet.Frames[0].sprite.texture, sheet.Frames[FrameCount].sprite.texture);
            Assert.IsFalse(SpriteSheetBaker.IsStale(sheet));
        }

        [Test]
        public void JsonAndFolderSources_PackFolderIntoOwnPage()
        {
            string a = WriteJson("a", "a", null, "idle");
            string folder = _folder + "/frames";
            AssetDatabase.CreateFolder(_folder, "frames");
            WriteSingleImage(folder + "/run_1.png", 200);
            WriteSingleImage(folder + "/run_2.png", 220);

            SpriteSheetAsset sheet = SpriteSheetImporter.CreateFromJson(a);
            sheet.BakeSettings.extraSources.Add(new SpriteSheetSource { sourceFolder = folder });
            SpriteSheetBaker.Report report = SpriteSheetBaker.Bake(sheet);
            Assert.IsTrue(report.Success, report.Error);
            Assert.AreEqual(FrameCount + 2, sheet.Frames.Count);
            Assert.AreEqual("run_1", sheet.Frames[FrameCount].name);

            //== 시트가 구운 텍스처가 앞, JSON 텍스처가 뒤입니다.
            Assert.AreEqual(2, sheet.Pages.Count);
            StringAssert.StartsWith("cocoalib.sheet:", ((TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(sheet.Pages[0]))).userData);
            Assert.AreEqual(_folder + "/a.png", AssetDatabase.GetAssetPath(sheet.Pages[1]));
            Assert.IsFalse(SpriteSheetBaker.IsStale(sheet));

            //== 추가 원본을 빼고(애니메이션도 지움) 다시 구우면 한 원본 시트로 돌아갑니다.
            SpriteSheetBaker.RemoveExtraSource(sheet, 0, true);
            Assert.IsTrue(SpriteSheetBaker.Bake(sheet).Success);
            Assert.AreEqual(FrameCount, sheet.Frames.Count);
            Assert.IsNotNull(sheet.FindClip("idle"));
        }

        [Test]
        public void MultipackThenFolder_KeepsUserJsonTextures()
        {
            //== 재현 1: 시트 이름이 "Neko" 이고 Multipack 텍스처가 Neko_0.png·Neko_1.png 이면 예전 이름 규칙("시트이름_숫자")에 맞습니다.
            //== 폴더 원본으로 바꿔 구워도 이 사용자 텍스처를 덮어쓰거나 지우면 안 됩니다.
            string first = WriteJson("Neko_0", "run_", new[] { "Neko_1.json" });
            WriteJson("Neko_1", "jump_", new[] { "Neko_0.json" });
            byte[] before0 = File.ReadAllBytes(FileUtil.GetPhysicalPath(_folder + "/Neko_0.png"));
            byte[] before1 = File.ReadAllBytes(FileUtil.GetPhysicalPath(_folder + "/Neko_1.png"));
            SpriteSheetAsset sheet = ScriptableObject.CreateInstance<SpriteSheetAsset>();
            sheet.BakeSettings.importSource = first;
            AssetDatabase.CreateAsset(sheet, _folder + "/Neko.asset");
            Assert.IsTrue(SpriteSheetImporter.Import(sheet).Success);
            Assert.AreEqual(2, sheet.Pages.Count);

            string folder = _folder + "/frames";
            AssetDatabase.CreateFolder(_folder, "frames");
            WriteSingleImage(folder + "/idle_1.png", 200);
            sheet.BakeSettings.importSource = string.Empty;
            sheet.BakeSettings.sourceFolder = folder;
            SpriteSheetBaker.Report report = SpriteSheetBaker.Bake(sheet);
            Assert.IsTrue(report.Success, report.Error);

            CollectionAssert.AreEqual(before0, File.ReadAllBytes(FileUtil.GetPhysicalPath(_folder + "/Neko_0.png")));
            CollectionAssert.AreEqual(before1, File.ReadAllBytes(FileUtil.GetPhysicalPath(_folder + "/Neko_1.png")));
            Assert.AreEqual(1, sheet.Pages.Count);
            StringAssert.StartsWith("cocoalib.sheet:", ((TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(sheet.Pages[0]))).userData);
            CollectionAssert.IsEmpty(sheet.BakeSettings.relatedJsons);
        }

        [Test]
        public void RemovingExtraJson_KeepsItsTexture()
        {
            //== 재현 2: 폴더 시트 "s" 에 JSON 원본 s_1.json(텍스처 s_1.png)을 더했다가 빼고 다시 구워도 s_1.png 는 그대로여야 합니다.
            string folder = _folder + "/frames";
            AssetDatabase.CreateFolder(_folder, "frames");
            WriteSingleImage(folder + "/run_1.png", 200);
            WriteSingleImage(folder + "/run_2.png", 220);
            SpriteSheetAsset sheet = ScriptableObject.CreateInstance<SpriteSheetAsset>();
            sheet.BakeSettings.sourceFolder = folder;
            AssetDatabase.CreateAsset(sheet, _folder + "/s.asset");
            Assert.IsTrue(SpriteSheetBaker.Bake(sheet).Success);

            string json = WriteJson("s_1", "j", null, "jump");
            byte[] before = File.ReadAllBytes(FileUtil.GetPhysicalPath(_folder + "/s_1.png"));
            sheet.BakeSettings.extraSources.Add(new SpriteSheetSource { importSource = json });
            Assert.IsTrue(SpriteSheetBaker.Bake(sheet).Success);
            Assert.AreEqual(2, sheet.Pages.Count);

            SpriteSheetBaker.RemoveExtraSource(sheet, 0, true);
            SpriteSheetBaker.Report report = SpriteSheetBaker.Bake(sheet);
            Assert.IsTrue(report.Success, report.Error);
            Assert.IsTrue(File.Exists(FileUtil.GetPhysicalPath(_folder + "/s_1.png")));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(FileUtil.GetPhysicalPath(_folder + "/s_1.png")));
            Assert.AreEqual(1, sheet.Pages.Count);
            Assert.IsNull(sheet.FindClip("jump"));
            Assert.AreEqual(2, sheet.Frames.Count);
        }

        #endregion

        #region Private Helpers

        //== "이름.png"(8x8 칸 4 개)와 "이름.json"(Aseprite Array) 을 만들고 JSON 경로를 돌려줍니다. 프레임 이름은 "접두사 번호", 태그는 모두 프레임 0~1 입니다.
        private string WriteJson(string name, string framePrefix, string[] related, params string[] tags)
        {
            string texturePath = $"{_folder}/{name}.png";
            if (!File.Exists(FileUtil.GetPhysicalPath(texturePath)))
            {
                WriteStrip(texturePath);
            }

            //== 접두사가 '_' 로 끝나면(이름 묶음 시험용) 공백 없이 번호를 붙입니다.
            string separator = framePrefix.EndsWith("_", StringComparison.Ordinal) ? string.Empty : " ";
            StringBuilder builder = new StringBuilder();
            builder.Append("{\"frames\":[");
            for (int i = 0; i < FrameCount; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                builder.Append("{\"filename\":\"").Append(framePrefix).Append(separator).Append(i).Append(".png\",")
                    .Append("\"frame\":{\"x\":").Append(i * CellSize).Append(",\"y\":0,\"w\":").Append(CellSize).Append(",\"h\":").Append(CellSize).Append("},")
                    .Append("\"rotated\":false,\"trimmed\":false,")
                    .Append("\"spriteSourceSize\":{\"x\":0,\"y\":0,\"w\":").Append(CellSize).Append(",\"h\":").Append(CellSize).Append("},")
                    .Append("\"sourceSize\":{\"w\":").Append(CellSize).Append(",\"h\":").Append(CellSize).Append("},")
                    .Append("\"duration\":100}");
            }

            builder.Append("],\"meta\":{\"image\":\"").Append(name).Append(".png\",\"size\":{\"w\":").Append(CellSize * FrameCount).Append(",\"h\":").Append(CellSize).Append("}");
            if (related != null)
            {
                builder.Append(",\"related_multi_packs\":[");
                for (int i = 0; i < related.Length; i++)
                {
                    builder.Append(i > 0 ? "," : string.Empty).Append('"').Append(related[i]).Append('"');
                }

                builder.Append(']');
            }

            builder.Append(",\"frameTags\":[");
            for (int i = 0; i < tags.Length; i++)
            {
                builder.Append(i > 0 ? "," : string.Empty).Append("{\"name\":\"").Append(tags[i]).Append("\",\"from\":0,\"to\":1,\"direction\":\"forward\"}");
            }

            builder.Append("]}}");
            string jsonPath = $"{_folder}/{name}.json";
            File.WriteAllText(FileUtil.GetPhysicalPath(jsonPath), builder.ToString());
            AssetDatabase.ImportAsset(jsonPath, ImportAssetOptions.ForceSynchronousImport);
            return jsonPath;
        }

        //== 가로로 칸 4 개(8x8)가 있는 불투명 PNG.
        private static void WriteStrip(string assetPath)
        {
            Texture2D texture = new Texture2D(CellSize * FrameCount, CellSize, TextureFormat.RGBA32, false);
            try
            {
                Color32[] pixels = new Color32[texture.width * texture.height];
                for (int i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = new Color32((byte)(40 + (i % texture.width) / CellSize * 50), 80, 160, 255);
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

        //== 한 색으로 칠한 8x8 PNG 한 장(폴더 원본용).
        private static void WriteSingleImage(string assetPath, byte shade)
        {
            Texture2D texture = new Texture2D(CellSize, CellSize, TextureFormat.RGBA32, false);
            try
            {
                Color32[] pixels = new Color32[CellSize * CellSize];
                for (int i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = new Color32(shade, 60, 60, 255);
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

        #endregion
    }
}
