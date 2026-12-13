using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// Project 창에서 프레임 이미지 폴더, JSON, GIF 를 우클릭해 스프라이트 시트를 바로 만들고 굽습니다. 만든 뒤 편집 창을 엽니다.
    /// </summary>
    /// <remarks>Sprite Animation 창에 파일을 끌어다 놓는 것이 기본 방법이고, 이 메뉴는 그 대안입니다.</remarks>
    public static class SpriteSheetMenu
    {
        #region Constants

        private const string FromFolderMenu = "Assets/Create/Cocoa/Lib/Sprite Sheet from Folder";
        private const string FromJsonMenu = "Assets/Create/Cocoa/Lib/Sprite Sheet from JSON (Aseprite, TexturePacker)";
        private const string FromGifMenu = "Assets/Create/Cocoa/Lib/Sprite Sheet from GIF";
        private const string FromSlicedMenu = "Assets/Create/Cocoa/Lib/Sprite Sheet from Sliced Texture";

        #endregion

        #region Menu Items

        [MenuItem(FromFolderMenu, false, 211)]
        private static void CreateFromFolder()
        {
            string folder = GetSelectedFolder();
            SpriteSheetAsset sheet = folder != null ? CreateSheet(folder) : null;
            if (sheet != null)
            {
                SpriteAnimationWindow.Open(sheet);
            }
        }

        #endregion

        #region Public API

        /// <summary>
        /// 폴더 옆에 "폴더이름.asset" 시트를 만들고 굽습니다. 같은 이름이 있으면 번호를 붙입니다. 실패하면 로그를 남기고 만든 시트는 그대로 둡니다.
        /// </summary>
        public static SpriteSheetAsset CreateSheet(string folder)
        {
            if (string.IsNullOrEmpty(folder) || folder == "Assets" || !AssetDatabase.IsValidFolder(folder))
            {
                return null;
            }

            string parent = System.IO.Path.GetDirectoryName(folder)?.Replace('\\', '/');
            string name = System.IO.Path.GetFileName(folder);
            string path = AssetDatabase.GenerateUniqueAssetPath($"{parent}/{name}.asset");

            SpriteSheetAsset sheet = ScriptableObject.CreateInstance<SpriteSheetAsset>();
            sheet.BakeSettings.sourceFolder = folder;
            AssetDatabase.CreateAsset(sheet, path);

            SpriteSheetBaker.Report report = SpriteSheetBaker.Bake(sheet);
            if (!report.Success)
            {
                Debug.LogError($"[SpriteSheet] '{path}' 굽기 실패: {report.Error}", sheet);
            }

            Selection.activeObject = sheet;
            EditorGUIUtility.PingObject(sheet);
            return sheet;
        }

        #endregion

        #region Menu Items - Json

        [MenuItem(FromJsonMenu, false, 212)]
        private static void CreateFromJson()
        {
            string path = GetSelectedJson();
            SpriteSheetAsset sheet = path != null ? SpriteSheetImporter.CreateFromJson(path) : null;
            if (sheet != null)
            {
                Selection.activeObject = sheet;
                SpriteAnimationWindow.Open(sheet);
            }
        }

        [MenuItem(FromJsonMenu, true)]
        private static bool ValidateCreateFromJson()
        {
            return GetSelectedJson() != null;
        }

        private static string GetSelectedJson()
        {
            if (!(Selection.activeObject is TextAsset))
            {
                return null;
            }

            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            return path.EndsWith(".json", System.StringComparison.OrdinalIgnoreCase) ? path : null;
        }

        #endregion

        #region Menu Items - Gif

        //== 고른 GIF 들(여러 개면 한 시트에 파일마다 애니메이션 하나)로 시트를 만듭니다.
        [MenuItem(FromGifMenu, false, 213)]
        private static void CreateFromGif()
        {
            List<string> paths = GetSelectedGifs();
            SpriteSheetAsset sheet = paths.Count > 0 ? SpriteSheetCreator.CreateFromGifs(paths) : null;
            if (sheet != null)
            {
                Selection.activeObject = sheet;
                EditorGUIUtility.PingObject(sheet);
                SpriteAnimationWindow.Open(sheet);
            }
        }

        [MenuItem(FromGifMenu, true)]
        private static bool ValidateCreateFromGif()
        {
            return GetSelectedGifs().Count > 0;
        }

        private static List<string> GetSelectedGifs()
        {
            List<string> paths = new List<string>();
            foreach (string guid in Selection.assetGUIDs)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (SpriteSheetBaker.IsGifPath(path))
                {
                    paths.Add(path);
                }
            }

            return paths;
        }

        #endregion

        #region Menu Items - Sliced

        //== Sprite Editor 에서 이미 나눈 텍스처로, 굽지 않고 그 스프라이트를 그대로 쓰는 시트를 만듭니다.
        [MenuItem(FromSlicedMenu, false, 215)]
        private static void CreateFromSliced()
        {
            string path = GetSelectedSlicedTexture();
            SpriteSheetAsset sheet = path != null ? SpriteSheetCreator.CreateFromSlicedTexture(path) : null;
            if (sheet != null)
            {
                Selection.activeObject = sheet;
                EditorGUIUtility.PingObject(sheet);
                SpriteAnimationWindow.Open(sheet);
            }
        }

        [MenuItem(FromSlicedMenu, true)]
        private static bool ValidateCreateFromSliced()
        {
            return GetSelectedSlicedTexture() != null;
        }

        //== 고른 텍스처(또는 그 스프라이트)가 Sprite Mode = Multiple 로 나뉘어 있으면 그 경로.
        private static string GetSelectedSlicedTexture()
        {
            if (Selection.activeObject == null)
            {
                return null;
            }

            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            return SpriteSheetBaker.IsSlicedTexture(path) ? path : null;
        }

        #endregion

        #region Menu Validation

        [MenuItem(FromFolderMenu, true)]
        private static bool ValidateCreateFromFolder()
        {
            return GetSelectedFolder() != null;
        }

        #endregion

        #region Private Helpers

        private static string GetSelectedFolder()
        {
            if (Selection.assetGUIDs.Length != 1)
            {
                return null;
            }

            string path = AssetDatabase.GUIDToAssetPath(Selection.assetGUIDs[0]);
            return AssetDatabase.IsValidFolder(path) && path != "Assets" ? path : null;
        }

        #endregion
    }
}
