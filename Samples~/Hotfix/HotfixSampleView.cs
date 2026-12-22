using System;
using System.IO;
using UnityEngine;

using Cocoa.Lib.Hotfix;
using Cocoa.Lib.Patch;

namespace HotfixSample
{
    /// <summary>
    /// 코드 핫픽스 샘플 화면입니다. 버그가 있는 Hero 를 때려 보고, 서명된 패치를 받아 다음 실행에서 고쳐지는 것을 확인합니다.
    /// </summary>
    /// <remarks>
    /// 부팅 결과(HotfixRuntime.Status), 이 빌드의 빌드 ID(PatchBuildInfo.CodeBuildId), 적용한 슬롯 수를 보여 줍니다. "패치 확인·받기" 는 code 항목을 캐시 슬롯에 받아 두며,
    /// Mono 는 올린 코드를 내릴 수 없어 앱을 다시 켜야 적용됩니다. 순서는 이 샘플의 README.md 를 보세요.
    /// </remarks>
    public sealed class HotfixSampleView : MonoBehaviour
    {
        #region Fields

        [Tooltip("매니페스트 위치. http(s) 주소 또는 폴더 경로. 비우면 프로젝트(또는 실행 파일) 옆의 PatchServer/live")]
        [SerializeField] private string _baseUrl = string.Empty;

        private readonly Hero _hero = new Hero();
        private PatchClient _client;
        private string _status = "대기";
        private bool _busy;

        #endregion

        #region Unity Callbacks

        private void Awake()
        {
            bool http = _baseUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase);
            string baseUrl = string.IsNullOrEmpty(_baseUrl) ? Path.Combine(Path.GetDirectoryName(Application.dataPath), "PatchServer", "live") : _baseUrl;
            _client = new PatchClient(new PatchClientOptions
            {
                BaseUrl = baseUrl,
                Transport = http ? (IPatchTransport)new UnityWebRequestPatchTransport() : new FolderPatchTransport(baseUrl)
            }).AddHandler(new HotfixPatchHandler());
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(20, 20, 560, 420), GUI.skin.box);
            GUILayout.Label("CocoaLib Hotfix 샘플");
            GUILayout.Label($"부팅 결과: {HotfixRuntime.Status} (슬롯 {HotfixRuntime.AppliedSlotCount} 개, 실행기 {HotfixRuntime.Loader.Name})");
            GUILayout.Label("빌드 ID: " + (string.IsNullOrEmpty(PatchBuildInfo.CodeBuildId) ? "(주입 안 됨)" : PatchBuildInfo.CodeBuildId));
            GUILayout.Label($"영웅 HP: {_hero.Hp} (피격 {_hero.HitCount} 번) — 버그면 맞을수록 HP 가 오릅니다");
            if (GUILayout.Button("10 피해 주기"))
            {
                _hero.TakeHit(10);
            }

            GUI.enabled = !_busy;
            if (GUILayout.Button("패치 확인·받기"))
            {
                CheckAndDownload();
            }

            GUI.enabled = true;
            GUILayout.Label("상태: " + _status);
            GUILayout.EndArea();
        }

        #endregion

        #region Private Helpers

        private async void CheckAndDownload()
        {
            _busy = true;
            try
            {
                PatchPlan plan = await _client.CheckAsync();
                if (plan.Status != PatchStatus.Ok)
                {
                    _status = $"확인 실패: {plan.Status} {plan.Message}";
                    return;
                }

                if (!plan.HasUpdates)
                {
                    _status = "새 패치 없음";
                    return;
                }

                PatchApplyResult result = await _client.ApplyAsync(plan);
                _status = result.RequiresRestart ? "받았습니다. 앱을 다시 켜면 적용됩니다." : result.ToString();
            }
            catch (Exception e)
            {
                _status = "예외: " + e.Message;
            }
            finally
            {
                _busy = false;
            }
        }

        #endregion
    }
}
