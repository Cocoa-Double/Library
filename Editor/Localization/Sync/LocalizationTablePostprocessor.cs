using System;
using System.Collections.Generic;
using UnityEditor;

namespace Cocoa.Lib.Editor.Localization
{
    /// <summary>
    /// 동기화 대상 마스터 테이블 에셋이 임포트되면(Table Generator 가 다시 만들었거나 외부에서 바뀜) 임포트가 끝난 뒤 String Table 과 자동으로 동기화합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 임포트 콜백 안에서는 다른 에셋을 고치고 저장하기에 안전하지 않으므로, 대상만 모아 두고 컴파일·에셋 갱신·스크립트 리로드가 끝난 다음 프레임에 비대화형으로 돌립니다(LocalizationTableSync 의 지연 목록).
    /// 에셋은 읽지 않고 메인 타입만 보고 대상을 고르며, 목록 저장은 임포트 묶음마다 한 번만 합니다.
    /// </para>
    /// <para>
    /// 같은 묶음에 스크립트(.cs)가 임포트됐으면 리로드를 기다리라고 표시합니다. 행 클래스나 enum 이 바뀐 직후 옛 타입으로 동기화하면 키를 잘못 읽을 수 있기 때문입니다.
    /// 동기화가 저장한 String Table 의 임포트는 MasterTable 이 아니라 다시 동기화를 부르지 않지만, 동기화 중의 임포트는 따로 막아 둡니다.
    /// 컬렉션이 없으면 만들지 묻지 않고 경고만 합니다. 처음 한 번은 메뉴로 동기화해 컬렉션을 만드세요.
    /// </para>
    /// </remarks>
    public sealed class LocalizationTablePostprocessor : AssetPostprocessor
    {
        #region Unity Messages

        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            if (LocalizationTableSync.IsSyncing || importedAssets == null || importedAssets.Length == 0)
            {
                return;
            }

            List<string> guids = null;
            bool hasScript = false;
            for (int i = 0; i < importedAssets.Length; i++)
            {
                string path = importedAssets[i];
                if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    hasScript = true;
                    continue;
                }

                if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                //== 타입만 보고 고릅니다. 대상이 아니면 에셋을 읽지 않습니다.
                if (!LocalizationTableSync.IsSyncTargetType(AssetDatabase.GetMainAssetTypeAtPath(path)))
                {
                    continue;
                }

                if (guids == null)
                {
                    guids = new List<string>();
                }

                guids.Add(AssetDatabase.AssetPathToGUID(path));
            }

            if (hasScript)
            {
                LocalizationTableSync.MarkAwaitReload();
            }

            if (guids != null)
            {
                LocalizationTableSync.EnqueueGuids(guids, false);
            }
        }

        #endregion
    }
}
