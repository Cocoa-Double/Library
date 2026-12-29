using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 폴더째 시트 만들기.
    public static partial class SpriteSheetCreator
    {
        #region Public API - Folders

        /// <summary>폴더 선택 창을 띄워 Assets 안의 폴더를 고릅니다. 취소하면 null, Assets 밖이면 null 과 사유.</summary>
        public static string PickAssetsFolder(string title, string current, out string error)
        {
            error = null;
            string start = !string.IsNullOrEmpty(current) && AssetDatabase.IsValidFolder(current) ? Path.GetFullPath(current) : Application.dataPath;
            string absolute = EditorUtility.OpenFolderPanel(title, start, string.Empty);
            if (string.IsNullOrEmpty(absolute))
            {
                return null;
            }

            if (!TryToAssetPath(absolute, out string assetPath) || (assetPath != "Assets" && !assetPath.StartsWith("Assets/", StringComparison.Ordinal)))
            {
                error = "프로젝트의 Assets 안에 있는 폴더를 골라 주세요.";
                return null;
            }

            return assetPath;
        }

        /// <summary>절대 경로나 프로젝트 경로를 프로젝트 경로(Assets/...)로 바꿉니다. 프로젝트 밖이면 false.</summary>
        public static bool TryToAssetPath(string path, out string assetPath)
        {
            assetPath = null;
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            string normalized = path.Replace('\\', '/').TrimEnd('/');
            if (normalized == "Assets" || normalized.StartsWith("Assets/", StringComparison.Ordinal) || normalized.StartsWith("Packages/", StringComparison.Ordinal))
            {
                assetPath = normalized;
                return true;
            }

            if (!Path.IsPathRooted(normalized))
            {
                return false;
            }

            string projectRoot = _projectRoot ?? (_projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..")).Replace('\\', '/').TrimEnd('/'));
            string full = Path.GetFullPath(normalized).Replace('\\', '/');
            if (full.StartsWith(projectRoot + "/", StringComparison.OrdinalIgnoreCase))
            {
                assetPath = full.Substring(projectRoot.Length + 1);
                return assetPath == "Assets" || assetPath.StartsWith("Assets/", StringComparison.Ordinal) || assetPath.StartsWith("Packages/", StringComparison.Ordinal);
            }

            return false;
        }

        /// <summary>
        /// 프로젝트 밖의 파일과 폴더를 targetFolder(Assets 안) 로 복사하고 프로젝트 경로 목록을 돌려줍니다. 같은 이름이 있으면 번호를 붙입니다. 만든 경로는 created 에 남깁니다.
        /// JSON 은 언제나 새 하위 폴더를 만들어 JSON 과 텍스처를 함께 넣습니다. 그래야 그 폴더에 원래 있던 같은 이름의 텍스처를 가져오거나 설정을 바꾸지 않습니다.
        /// 텍스처를 찾지 못하면 이번에 복사한 것을 모두 지우고 사유를 돌려줍니다. 폴더는 .meta 를 뺀 파일을 통째로 복사합니다.
        /// </summary>
        public static List<string> ImportExternal(IList<string> absolutePaths, string targetFolder, SpriteSheetCreatedPaths created, out string error)
        {
            error = null;
            List<string> result = new List<string>();
            SpriteSheetCreatedPaths attempt = new SpriteSheetCreatedPaths();
            string folder = EditorAssetPaths.EnsureFolder(targetFolder, attempt.Folders);
            if (folder == null)
            {
                error = "복사할 폴더는 Assets 안이어야 합니다.";
                return result;
            }

            HashSet<string> reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string source in absolutePaths)
                {
                    if (Directory.Exists(source))
                    {
                        string target = MakeUniqueChild(folder, Path.GetFileName(source.TrimEnd('/', '\\')), reserved);
                        attempt.Assets.Add(target);
                        CopyDirectory(source, FileUtil.GetPhysicalPath(target));
                        result.Add(target);
                    }
                    else if (File.Exists(source) && source.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        string subfolder = MakeUniqueChild(folder, Path.GetFileNameWithoutExtension(source), reserved);
                        attempt.Assets.Add(subfolder);
                        Directory.CreateDirectory(FileUtil.GetPhysicalPath(subfolder));
                        string target = $"{subfolder}/{Path.GetFileName(source)}";
                        File.Copy(source, FileUtil.GetPhysicalPath(target));
                        string textureName = CopyJsonTexture(source, subfolder);
                        if (textureName == null)
                        {
                            error = $"JSON '{Path.GetFileName(source)}' 의 텍스처를 찾지 못했습니다. 텍스처(meta.image 또는 같은 이름의 PNG)를 함께 두고 다시 놓아 주세요.";
                            break;
                        }

                        //== 복사한 JSON 의 meta.image 를 같은 하위 폴더의 텍스처 이름으로 고쳐, 상대 경로("../tex.png")가 바깥의 같은 이름 텍스처를 가리키지 않게 합니다.
                        PointJsonToTexture(FileUtil.GetPhysicalPath(target), textureName);

                        result.Add(target);
                    }
                    else if (File.Exists(source))
                    {
                        string target = MakeUniqueChild(folder, Path.GetFileName(source), reserved);
                        attempt.Assets.Add(target);
                        File.Copy(source, FileUtil.GetPhysicalPath(target));
                        result.Add(target);
                    }
                }
            }
            catch (Exception exception)
            {
                error = "복사하지 못했습니다: " + exception.Message;
            }

            //== 프로젝트 전체를 새로 고치지 않고 이번에 복사한 파일과 폴더(하위 포함)만 임포트합니다. 실패했을 때 지우는 데도 임포트가 필요합니다.
            foreach (string copied in attempt.Assets)
            {
                AssetDatabase.ImportAsset(copied, ImportAssetOptions.ImportRecursive | ImportAssetOptions.ForceSynchronousImport);
            }

            if (error != null)
            {
                attempt.DeleteAll();
                result.Clear();
                return result;
            }

            created.Assets.AddRange(attempt.Assets);
            created.Folders.AddRange(attempt.Folders);
            return result;
        }

        #endregion
    }
}
