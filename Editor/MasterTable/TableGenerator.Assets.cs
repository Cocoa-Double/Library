using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.MasterTable;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.MasterTable
{
    //== TableGenerator 의 보류 파일, 생성 에셋, 폴더, CSV 백업 같은 파일 입출력입니다. 전체 흐름은 TableGenerator.cs 의 설명을 보세요.
    public static partial class TableGenerator
    {
        #region Private Helpers - 파일 / 에셋

        //== 새로 만든 폴더와 파일을 AssetDatabase 에 알립니다. 건너뛰면 방금 만든 폴더를 모르는 상태로 남습니다.
        private static void ImportWrittenAssets(List<string> writtenPaths)
        {
            AssetDatabase.Refresh();
            for (int i = 0; i < writtenPaths.Count; i++)
            {
                if (writtenPaths[i].StartsWith("Assets/"))
                {
                    AssetDatabase.ImportAsset(writtenPaths[i], ImportAssetOptions.ForceUpdate);
                }
            }
        }

        private static void SavePending(PendingBatch batch)
        {
            string directory = Path.GetDirectoryName(_pendingPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_pendingPath, JsonUtility.ToJson(batch));
        }

        private static void ClearPending()
        {
            if (File.Exists(_pendingPath))
            {
                File.Delete(_pendingPath);
            }
        }

        private static MasterTableBase LoadOrCreateAsset(Type masterType, string assetPath)
        {
            //== 생성된 MasterTable 클래스는 항상 MasterTableSO 를 상속합니다. 여기서 걸리면 설정이나 생성 코드가 어긋난 것입니다.
            if (!typeof(MasterTableBase).IsAssignableFrom(masterType))
            {
                Log.Error($"[TableGen] {masterType.FullName} 이 MasterTableBase 를 상속하지 않습니다.");
                return null;
            }

            MasterTableBase existing = AssetDatabase.LoadAssetAtPath(assetPath, masterType) as MasterTableBase;
            if (existing != null)
            {
                return existing;
            }

            if (!EnsureAssetFolder(Path.GetDirectoryName(assetPath)))
            {
                Log.Error($"[TableGen] 에셋 폴더를 만들지 못했습니다: {assetPath}");
                return null;
            }

            MasterTableBase created = ScriptableObject.CreateInstance(masterType) as MasterTableBase;
            if (created == null)
            {
                Log.Error($"[TableGen] 에셋 생성 실패: {assetPath}");
                return null;
            }

            AssetDatabase.CreateAsset(created, assetPath);
            return created;
        }

        //== Assets 밖(Packages 등)은 AssetDatabase 로 폴더를 만들 수 없어 파일 시스템에 바로 만듭니다.
        private static bool EnsureAssetFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder))
            {
                return false;
            }

            if (!EditorAssetPaths.IsUnderAssets(folder))
            {
                Directory.CreateDirectory(folder);
                return true;
            }

            return EditorAssetPaths.EnsureFolder(folder) != null;
        }

        private static void BackupCsv(TableGenSettings settings, string sheetName, List<List<string>> rows)
        {
            if (!settings.EnableCsvBackup)
            {
                return;
            }

            //== 백업은 생성 결과에 영향을 주지 않으므로 실패해도 파이프라인을 멈추지 않습니다.
            try
            {
                TableCsvBackup.Save(sheetName, rows, settings.CsvBackupPath);
            }
            catch (Exception e)
            {
                Log.Warning($"[TableGen] '{sheetName}' CSV 백업 실패: {e.Message}");
            }
        }

        #endregion
    }
}
