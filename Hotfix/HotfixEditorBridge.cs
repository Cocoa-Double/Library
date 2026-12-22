#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// 에디터 전용 시험 경로입니다. 에디터 메뉴가 만든 패치 DLL 을 서명 없이 Play 모드에서 올립니다. 빌드에는 이 코드가 없습니다.
    /// </summary>
    /// <remarks>
    /// 메뉴 Cocoa/Lib/Hotfix/에디터에서 패치 시험 이 Library/CocoaHotfix/EditorTest/CocoaHotfixPatch.dll 을 만들고 SessionState 에 켜짐을 적습니다.
    /// 부팅 단계는 그 표시가 있을 때만 이 DLL 을 올리고, 캐시의 서명된 패치는 보지 않습니다. 에디터 세션을 닫거나 메뉴로 끄면 다시 서명된 흐름으로 돌아갑니다.
    /// 에디터 어셈블리에 주입하려면 프로젝트 설정 Hotfix 의 "에디터에서도 주입"을 켜야 합니다.
    /// </remarks>
    internal static class HotfixEditorBridge
    {
        #region Constants

        public const string SessionKey = "CocoaLib.Hotfix.EditorPatchPath";

        #endregion

        #region Public API

        public static bool TryApplyPendingEditorPatch(out int count)
        {
            count = 0;
            string path = UnityEditor.SessionState.GetString(SessionKey, string.Empty);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return false;
            }

            try
            {
                byte[] dll = File.ReadAllBytes(path);
                string pdbPath = Path.ChangeExtension(path, ".pdb");
                byte[] pdb = File.Exists(pdbPath) ? File.ReadAllBytes(pdbPath) : null;
                Assembly assembly = HotfixRuntime.Loader.Load(dll, pdb);
                count = HotfixRuntime.InvokeEntry(assembly);
                if (count < 0)
                {
                    Log.Warning($"[Hotfix] 에디터 시험 패치가 지금 주입 결과와 맞지 않습니다(스크립트가 다시 컴파일됨). 패치를 다시 만드세요: {path}");
                    count = 0;
                    return false;
                }

                Log.Warning($"[Hotfix] 에디터 시험: 서명 없이 패치를 올렸습니다(슬롯 {count} 개). 빌드에서는 서명된 패치만 올라갑니다.");
                return true;
            }
            catch (Exception e)
            {
                Log.Error($"[Hotfix] 에디터 시험 패치를 올리지 못했습니다: {e}");
                return false;
            }
        }

        #endregion
    }
}
#endif
