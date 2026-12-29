using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 테스트마다 Assets 아래 임시 폴더를 만들고 끝나면 지우는 바탕 클래스입니다. 이 클래스의 SetUp 이 이어받은 클래스의 SetUp 보다 먼저 돕니다.
    /// </summary>
    public abstract class SpriteTempAssetFixture
    {
        #region Properties

        /// <summary>이번 테스트의 임시 폴더("Assets/__CocoaLibTests_...").</summary>
        protected string Folder { get; private set; }

        #endregion

        #region Setup

        [SetUp]
        public void CreateTempFolder()
        {
            string name = "__CocoaLibTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            Folder = "Assets/" + name;
        }

        [TearDown]
        public void DeleteTempFolder()
        {
            if (!string.IsNullOrEmpty(Folder) && AssetDatabase.IsValidFolder(Folder))
            {
                AssetDatabase.DeleteAsset(Folder);
            }
        }

        #endregion
    }

    /// <summary>스프라이트 테스트가 함께 쓰는 에셋·데이터 만들기.</summary>
    internal static class SpriteTestAssets
    {
        #region Public API

        /// <summary>가로로 칸 frameCount 개(cellSize x cellSize)가 있는 불투명 PNG 를 쓰고 임포트합니다. 칸마다 빨강 값이 baseShade 부터 50 씩 커집니다.</summary>
        public static void WriteStripPng(string assetPath, int cellSize, int frameCount, int baseShade)
        {
            Texture2D texture = new Texture2D(cellSize * frameCount, cellSize, TextureFormat.RGBA32, false);
            try
            {
                Color32[] pixels = new Color32[texture.width * texture.height];
                for (int i = 0; i < pixels.Length; i++)
                {
                    byte shade = (byte)(baseShade + (i % texture.width) / cellSize * 50);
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

        /// <summary>10 FPS 반복 애니메이션. 칸마다 프레임 이름 하나.</summary>
        public static SpriteClip MakeClip(string name, params string[] frames)
        {
            SpriteClip clip = new SpriteClip { name = name, fps = 10f, loop = true };
            foreach (string frame in frames)
            {
                clip.frames.Add(new SpriteClipFrame { frame = frame });
            }

            return clip;
        }

        #endregion
    }
}
