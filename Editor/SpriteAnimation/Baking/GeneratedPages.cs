using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 굽기가 만든 텍스처(페이지)를 쓰고 알아보는 공통 코드입니다. 임포터 userData 에 "앞부분 + 에셋GUID" 표시를 남겨 소유를 확인합니다.
    /// </summary>
    internal static class GeneratedPages
    {
        #region Constants

        /// <summary>시트가 구운 텍스처의 표시 앞부분. 뒤에 시트 에셋 GUID 가 붙습니다.</summary>
        public const string SheetStampPrefix = "cocoalib.sheet:";

        /// <summary>타임라인 에셋이 구운 텍스처의 표시 앞부분. 뒤에 타임라인 에셋 GUID 가 붙습니다.</summary>
        public const string TimelineStampPrefix = "cocoalib.timeline:";

        /// <summary>변형 에셋이 구운 텍스처의 표시 앞부분. 뒤에 변형 에셋 GUID 가 붙습니다.</summary>
        public const string VariantStampPrefix = "cocoalib.variant:";

        #endregion

        #region Public API - Stamp

        /// <summary>이 시트가 구운 텍스처의 표시.</summary>
        public static string GetSheetStamp(SpriteSheetAsset sheet)
        {
            return SheetStampPrefix + AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(sheet));
        }

        /// <summary>텍스처 임포터의 userData. 텍스처 임포터가 아니면 null.</summary>
        public static string GetStamp(string path)
        {
            return AssetImporter.GetAtPath(path) is TextureImporter importer ? importer.userData : null;
        }

        /// <summary>텍스처 임포터의 표시가 stamp 와 같은지.</summary>
        public static bool IsStamped(string path, string stamp)
        {
            return AssetImporter.GetAtPath(path) is TextureImporter importer && importer.userData == stamp;
        }

        /// <summary>시트, 타임라인, 변형 에셋 중 하나가 구운 텍스처인지.</summary>
        public static bool IsGenerated(string path)
        {
            string stamp = GetStamp(path);
            return stamp != null
                && (stamp.StartsWith(SheetStampPrefix, StringComparison.Ordinal)
                    || stamp.StartsWith(TimelineStampPrefix, StringComparison.Ordinal)
                    || stamp.StartsWith(VariantStampPrefix, StringComparison.Ordinal));
        }

        #endregion

        #region Public API - Write

        /// <summary>
        /// 텍스처를 PNG 로 쓰고 임포트합니다. 이미 있는 파일과 내용이 같으면 쓰지도 다시 임포트하지도 않습니다. 새 파일이었으면 true(부른 쪽이 처음 임포트 설정을 정함).
        /// </summary>
        public static bool WritePng(string pagePath, Color32[] pixels, Vector2Int size)
        {
            byte[] bytes = EncodePng(pixels, size);
            string physicalPath = FileUtil.GetPhysicalPath(pagePath);
            bool isNew = !File.Exists(physicalPath);
            //== 파일이 같아도 아직 임포트되지 않은 파일(에셋 데이터베이스가 모름)이면 임포트합니다.
            if (!isNew && PixelOps.SameBytes(File.ReadAllBytes(physicalPath), bytes) && !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(pagePath)))
            {
                return false;
            }

            File.WriteAllBytes(physicalPath, bytes);
            AssetDatabase.ImportAsset(pagePath, ImportAssetOptions.ForceSynchronousImport);
            return isNew;
        }

        /// <summary>
        /// 에셋이 표시로 소유하는 텍스처들을 "에셋이름_번호.png" 로 씁니다(타임라인·변형 굽기). 예전 텍스처(표시가 있는 것)는 같은 파일을 덮어쓰고,
        /// 에셋 이름이나 위치가 바뀌었으면 새 경로로 옮깁니다. 장 수가 줄면 남는 텍스처(표시가 있는 것)를 지웁니다. 표시가 없는 파일은 덮어쓰거나 지우지 않습니다.
        /// </summary>
        /// <param name="render">번호마다 픽셀을 그립니다.</param>
        /// <param name="configure">쓴 텍스처의 임포트 설정을 맞춥니다(번호, 경로, 새 파일인지).</param>
        public static List<Texture2D> WriteOwned(IList<Texture2D> oldPages, string ownerPath, string stamp, IList<Vector2Int> sizes,
            Func<int, Color32[]> render, Action<int, string, bool> configure)
        {
            string directory = Path.GetDirectoryName(ownerPath)?.Replace('\\', '/');
            string baseName = Path.GetFileNameWithoutExtension(ownerPath);
            List<string> oldPaths = new List<string>(oldPages.Count);
            foreach (Texture2D old in oldPages)
            {
                string oldPath = old != null ? AssetDatabase.GetAssetPath(old) : null;
                oldPaths.Add(!string.IsNullOrEmpty(oldPath) && IsStamped(oldPath, stamp) ? oldPath : null);
            }

            List<string> pagePaths = new List<string>(sizes.Count);
            for (int page = 0; page < sizes.Count; page++)
            {
                Vector2Int size = sizes[page];
                Color32[] pixels = render(page);
                string expected = $"{directory}/{baseName}_{page}.png";
                string pagePath = ResolvePagePath(page < oldPaths.Count ? oldPaths[page] : null, expected, stamp, pagePaths);
                bool isNew = WritePng(pagePath, pixels, size);
                configure(page, pagePath, isNew);
                pagePaths.Add(pagePath);
            }

            foreach (string oldPath in oldPaths)
            {
                if (!string.IsNullOrEmpty(oldPath) && !pagePaths.Contains(oldPath) && File.Exists(FileUtil.GetPhysicalPath(oldPath)) && IsStamped(oldPath, stamp))
                {
                    AssetDatabase.DeleteAsset(oldPath);
                }
            }

            List<Texture2D> pages = new List<Texture2D>(pagePaths.Count);
            foreach (string pagePath in pagePaths)
            {
                Texture2D page = AssetDatabase.LoadAssetAtPath<Texture2D>(pagePath);
                if (page == null)
                {
                    throw new SpriteBakeException($"구운 텍스처 '{pagePath}' 를 불러오지 못했습니다.");
                }

                pages.Add(page);
            }

            return pages;
        }

        #endregion

        #region Private Helpers

        //== 왼쪽 아래 행부터 담긴 픽셀을 PNG 로 만듭니다. EncodeToPNG 는 CPU 쪽 픽셀을 읽으므로 Apply(GPU 로 올리기)는 하지 않습니다.
        private static byte[] EncodePng(Color32[] pixels, Vector2Int size)
        {
            Texture2D texture = new Texture2D(size.x, size.y, TextureFormat.RGBA32, false);
            try
            {
                texture.SetPixels32(pixels);
                return texture.EncodeToPNG();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        //== 이 번호의 텍스처를 쓸 경로를 정합니다.
        //== 예전 텍스처가 있으면 그것을 쓰되 기대 경로와 다르면(에셋 이름·위치 변경) 기대 경로로 옮깁니다. 없으면 기대 경로를 쓰고, 그 자리에 남의 파일이 있으면 다른 이름을 씁니다.
        private static string ResolvePagePath(string oldPath, string expected, string stamp, List<string> taken)
        {
            bool expectedExists = File.Exists(FileUtil.GetPhysicalPath(expected));
            bool expectedIsOurs = expectedExists && IsStamped(expected, stamp) && !taken.Contains(expected);
            if (!string.IsNullOrEmpty(oldPath) && !taken.Contains(oldPath))
            {
                if (oldPath == expected)
                {
                    return oldPath;
                }

                if (!expectedExists && string.IsNullOrEmpty(AssetDatabase.MoveAsset(oldPath, expected)))
                {
                    return expected;
                }

                if (expectedIsOurs)
                {
                    return expected;
                }

                return oldPath;
            }

            if (!expectedExists || expectedIsOurs)
            {
                return expected;
            }

            return AssetDatabase.GenerateUniqueAssetPath(expected);
        }

        #endregion
    }
}
