using UnityEngine;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// 패치를 올린 실행이 안정됐는지 지켜보고 부팅 가드 파일을 고치는 숨은 컴포넌트입니다.
    /// </summary>
    /// <remarks>
    /// StableSeconds(실제 시간) 동안 살아 있거나 정상 종료하면 실행 중 표시를 0 으로, 실패 수를 0 으로 씁니다.
    /// 앱이 백그라운드로 가면 0 으로 바꾸고 돌아오면(아직 안정 전이면) 1 로 되돌려, 백그라운드에서 OS 가 앱을 정리한 것을 크래시로 세지 않습니다(CrashReporter 와 같은 규칙).
    /// 씬이 바뀌어도 남도록 DontDestroyOnLoad 이고, 계층 창에 보이지 않습니다.
    /// </remarks>
    [AddComponentMenu("")]
    internal sealed class HotfixBootGuardDriver : MonoBehaviour
    {
        #region Fields

        private string _guardPath;
        private float _stableAt;
        private bool _stable;

        #endregion

        #region Public API

        public static void Launch(string guardPath, float stableSeconds)
        {
            GameObject host = new GameObject("[CocoaLib.Hotfix]") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            HotfixBootGuardDriver driver = host.AddComponent<HotfixBootGuardDriver>();
            driver._guardPath = guardPath;
            driver._stableAt = Time.realtimeSinceStartup + Mathf.Max(0f, stableSeconds);
#if UNITY_EDITOR
            //== 에디터에서 Play 를 끝낼 때 정리합니다. HideAndDontSave 오브젝트는 Play 를 끝내도 남고, Edit 모드에서는 Destroy 를 쓸 수 없어 DestroyImmediate 입니다.
            UnityEditor.EditorApplication.playModeStateChanged += driver.OnPlayModeChanged;
#endif
        }

        #endregion

        #region Unity Callbacks

        private void Update()
        {
            if (!_stable && Time.realtimeSinceStartup >= _stableAt)
            {
                MarkStable();
            }
        }

        private void OnApplicationPause(bool isPaused)
        {
            if (_stable)
            {
                return;
            }

            HotfixBootGuard.SetRunning(_guardPath, !isPaused, false);
        }

        private void OnApplicationQuit()
        {
            MarkStable();

            //== 에디터에서 HideAndDontSave 오브젝트는 Play 를 끝내도 남으므로 직접 파괴합니다.
            Destroy(gameObject);
        }

        #endregion

        #region Private Helpers

#if UNITY_EDITOR
        private void OnPlayModeChanged(UnityEditor.PlayModeStateChange change)
        {
            if (change != UnityEditor.PlayModeStateChange.ExitingPlayMode)
            {
                return;
            }

            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            MarkStable();
            if (this != null)
            {
                DestroyImmediate(gameObject);
            }
        }
#endif

        private void MarkStable()
        {
            if (_stable)
            {
                return;
            }

            _stable = true;
            HotfixBootGuard.SetRunning(_guardPath, false, true);
            enabled = false;
        }

        #endregion
    }
}
