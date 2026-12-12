using UnityEditor;
using UnityEngine;

using Cocoa.Lib.MasterTable;

namespace Cocoa.Lib.Editor.Localization
{
    /// <summary>
    /// 마스터 테이블 → String Table 동기화를 손으로 돌리는 메뉴입니다. 메뉴 실행은 대화형이라 컬렉션이 없으면 만들지 묻습니다.
    /// </summary>
    public static class LocalizationTableSyncMenu
    {
        #region Constants

        private const string SyncAllMenu = "Cocoa/Lib/Localization/테이블 → String Table 동기화 (전체)";
        private const string AssetsMenu = "Assets/Cocoa/Lib/String Table 동기화";
        private const string InspectorMenu = "CONTEXT/MasterTableBase/String Table 동기화";

        #endregion

        #region Menu Items

        [MenuItem(SyncAllMenu, false, 140)]
        private static void SyncAll()
        {
            LocalizationTableSync.SyncAll(true);
        }

        //== MasterTable 에셋 인스펙터의 톱니(⋮) 메뉴. 대상이 아닌 테이블이면 동기화가 경고만 남깁니다.
        [MenuItem(InspectorMenu)]
        private static void SyncContext(MenuCommand command)
        {
            LocalizationTableSync.Sync(command.context as MasterTableBase, true);
        }

        //== Project 창에서 고른 MasterTable 에셋들.
        [MenuItem(AssetsMenu, false, 213)]
        private static void SyncSelected()
        {
            Object[] selection = Selection.objects;
            for (int i = 0; i < selection.Length; i++)
            {
                MasterTableBase table = selection[i] as MasterTableBase;
                if (LocalizationTableSync.IsSyncTarget(table))
                {
                    LocalizationTableSync.Sync(table, true);
                }
            }
        }

        [MenuItem(AssetsMenu, true)]
        private static bool ValidateSyncSelected()
        {
            Object[] selection = Selection.objects;
            for (int i = 0; i < selection.Length; i++)
            {
                if (LocalizationTableSync.IsSyncTarget(selection[i] as MasterTableBase))
                {
                    return true;
                }
            }

            return false;
        }

        #endregion
    }
}
