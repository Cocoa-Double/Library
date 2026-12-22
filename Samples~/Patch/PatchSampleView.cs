using System;
using System.IO;
using UnityEngine;

using Cocoa.Lib.Patch;

namespace Cocoa.Lib.Samples.Patch
{
    /// <summary>
    /// 원격 설정과 킬 스위치 샘플입니다. 로컬 폴더(또는 http 서버)에 게시한 서명된 매니페스트를 받아 값을 바꿉니다.
    /// </summary>
    /// <remarks>
    /// 1. 메뉴 Cocoa/Lib/Samples/Patch/로컬 서버 폴더에 게시 (dev 키) — 샘플의 ServerData/publish.json 을 개발용 키로 서명해 프로젝트 루트의 PatchServer/live 에 씁니다.
    /// 2. 이 컴포넌트를 빈 오브젝트에 붙이고 Play → "확인·적용". 화면의 값이 ServerData 의 값으로 바뀝니다.
    /// 3. ServerData/config/main.json 이나 publish.json(config, killSwitch)을 고치고 다시 게시 → "확인·적용" 을 누르면 반영됩니다.
    /// 4. publish.json 의 killSwitch.disabledFeatures 에 "event" 를 넣고 게시하면 이벤트 버튼이 꺼집니다. 빼고 다시 게시하면 돌아옵니다(원격에서는 끄기만 가능).
    /// 서버를 끄거나 폴더를 지워도 마지막으로 검증된 값이 남습니다. 개발용 키(dev-)라 에디터와 Development Build 에서만 받아들여집니다.
    /// </remarks>
    public sealed class PatchSampleView : MonoBehaviour
    {
        #region Fields

        [Tooltip("매니페스트 위치. http(s) 주소이거나, 비우면 프로젝트 루트의 PatchServer/live 폴더")]
        [SerializeField] private string _baseUrl = string.Empty;

        [SerializeField] private string _channel = "live";

        private PatchClient _client;
        private string _status = "대기";
        private bool _busy;

        #endregion

        #region Unity Callbacks

        private void Awake()
        {
            //== 내장 기본값. 원격 값이 없거나 받지 못하면 이 값을 씁니다.
            RemoteConfig.SetDefault("welcome_text", "안녕하세요 (내장 기본값)");
            RemoteConfig.SetDefault("gold_rate", 1f);
            RemoteConfig.SetDefault("event_name", "없음");

            //== 샘플 게시 메뉴가 Resources 에 둔 개발용 공개키를 신뢰 목록에 넣습니다. 실제 게임은 PatchTrustStore 에셋(Resources/CocoaPatchTrustStore)을 씁니다.
            TextAsset key = Resources.Load<TextAsset>("CocoaPatchSamplePublicKey");
            if (key != null)
            {
                PatchKeyRing.Default.TryRegister(JsonUtility.FromJson<PatchPublicKey>(key.text));
            }

            bool http = _baseUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase);
            string baseUrl = string.IsNullOrEmpty(_baseUrl) ? Path.Combine(Path.GetDirectoryName(Application.dataPath), "PatchServer", _channel) : _baseUrl;
            _client = new PatchClient(new PatchClientOptions
            {
                BaseUrl = baseUrl,
                Channel = _channel,
                Transport = http ? (IPatchTransport)new UnityWebRequestPatchTransport() : new FolderPatchTransport(baseUrl)
            }).AddHandler(new RemoteConfigPatchHandler());
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(20, 20, 520, 400), GUI.skin.box);
            GUILayout.Label("CocoaLib Patch 샘플");
            GUILayout.Label("welcome_text: " + RemoteConfig.GetString("welcome_text"));
            GUILayout.Label("gold_rate: " + RemoteConfig.GetFloat("gold_rate"));
            GUILayout.Label("event_name: " + RemoteConfig.GetString("event_name"));
            GUILayout.Label("킬 스위치 — 이벤트: " + (PatchKillSwitch.IsFeatureEnabled("event") ? "켜짐" : "꺼짐") + ", 데이터 패치: " + (PatchKillSwitch.IsDataPatchEnabled ? "켜짐" : "꺼짐"));

            GUI.enabled = PatchKillSwitch.IsFeatureEnabled("event");
            GUILayout.Button("이벤트 참여 (킬 스위치 \"event\" 로 꺼짐)");
            GUI.enabled = !_busy;
            if (GUILayout.Button("확인·적용"))
            {
                CheckAndApply();
            }

            GUI.enabled = true;
            GUILayout.Label("상태: " + _status);
            GUILayout.EndArea();
        }

        #endregion

        #region Private Helpers

        private async void CheckAndApply()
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
                    _status = "인라인 설정·킬 스위치 반영, 새 파일 없음";
                    return;
                }

                PatchApplyResult result = await _client.ApplyAsync(plan);
                _status = result.ToString();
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
