using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// Project 창에서 프레임 이미지 폴더를 우클릭해 스프라이트 시트를 바로 만들고 굽습니다. 만든 뒤 편집 창을 엽니다.
    /// </summary>
    public static class SpriteSheetMenu
    {
        #region Constants

        private const string FromFolderMenu = "Assets/Create/Cocoa/Lib/Sprite Sheet from Folder";
        private const string FromJsonMenu = "Assets/Create/Cocoa/Lib/Sprite Sheet from JSON (Aseprite, TexturePacker)";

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
