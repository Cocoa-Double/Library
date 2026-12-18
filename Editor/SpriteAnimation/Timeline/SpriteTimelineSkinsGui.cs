using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 타임라인 에셋의 스킨 쌍 목록을 그리고 굽는 공용 GUI 입니다. 인스펙터와 타임라인 창이 함께 씁니다.
    /// </summary>
    /// <remarks>
    /// 쌍마다 이름, 재료 시트(비우면 결과 시트), 결과 시트, 상태(설정 문제 / 굽기 필요 / 최신)와 굽기·빼기 버튼을 보여 주고, 아래에 쌍 추가와 "모두 굽기"(기본 쌍 포함)가 있습니다.
    /// 다시 굽기 필요 계산은 요약을 만들어 비교하므로 매번 하지 않고 Refresh 에서만 합니다. 타임라인 부분의 요약은 쌍들이 함께 씁니다.
    /// 버튼으로 에셋을 바꾸면 그리기를 끊고(ExitGUI) 다음 Draw 가 true 를 돌려줘, 부른 쪽이 Refresh 를 부르게 합니다.
    /// 다른 에셋(결과 시트, 다른 타임라인 에셋)이 바뀌어도 상태가 달라지므로, 부른 쪽은 EditorApplication.projectChanged 에서도 Refresh 를 부릅니다
    /// (SpriteTimelineAssetEditor 는 ScheduleRefresh → RefreshStatus, SpriteTimelineWindow 는 OnProjectChanged → _isStaleDirty).
    /// </remarks>
    public sealed class SpriteTimelineSkinsGui
    {
        #region Fields

        private readonly Dictionary<string, string> _statusById = new Dictionary<string, string>();
        private readonly Dictionary<string, bool> _staleById = new Dictionary<string, bool>();
        private readonly Dictionary<string, string> _errorById = new Dictionary<string, string>();
        private string _lastSummary;
        private MessageType _lastSummaryType;
        private bool _foldout = true;

        //== 버튼 처리 뒤 GUIUtility.ExitGUI 로 그리기를 끊으면 Draw 가 true 를 돌려주지 못하므로, 다음 Draw 에서 돌려줘 부른 쪽이 상태를 다시 계산하게 합니다.
        private bool _changedBeforeExit;

        #endregion

        #region Public API

        /// <summary>쌍마다 상태를 다시 계산합니다. 에셋이나 프로젝트가 바뀐 뒤 부르세요.</summary>
        public void Refresh(SpriteTimelineAsset asset)
        {
            _statusById.Clear();
            _staleById.Clear();
            _errorById.Clear();
            if (asset == null)
            {
                return;
            }

            //== 타임라인 부분의 요약은 쌍마다 같으므로 한 번만 만듭니다.
            SpriteTimelineBaker.SignatureCache signatureCache = new SpriteTimelineBaker.SignatureCache(asset);

            foreach (SpriteTimelineSkin skin in asset.Skins)
            {
                if (skin == null || string.IsNullOrEmpty(skin.id) || _statusById.ContainsKey(skin.id))
                {
                    continue;
                }

                string error = SpriteTimelineBaker.ValidateSkin(asset, skin);
                SpriteTimelineBakeTarget target = new SpriteTimelineBakeTarget(asset, skin);
                bool stale = error == null && SpriteTimelineBaker.IsStale(target, signatureCache);
                _staleById[skin.id] = stale;
                _errorById[skin.id] = error;
                if (error != null)
                {
                    _statusById[skin.id] = error;
                }
                else if (string.IsNullOrEmpty(skin.BakedSignature))
                {
                    _statusById[skin.id] = "아직 굽지 않았습니다.";
                }
                else if (stale)
                {
                    _statusById[skin.id] = SpriteTimelineBaker.IsPartial(target) ? "지난 굽기에서 일부 타임라인이 실패했습니다." : "타임라인이나 재료가 바뀌었습니다. 다시 구워야 합니다.";
                }
                else
                {
                    _statusById[skin.id] = $"최신. 애니메이션 {skin.OwnedClips.Count} 개, 프레임 {skin.OwnedFrames.Count} 개, 텍스처 {skin.pages?.Count ?? 0} 장.";
                }
            }
        }

        /// <summary>스킨 목록을 그립니다. 에셋을 바꿨거나 구웠으면 true(부른 쪽이 상태를 다시 계산).</summary>
        public bool Draw(SpriteTimelineAsset asset)
        {
            if (asset == null)
            {
                return false;
            }

            _foldout = EditorGUILayout.Foldout(_foldout, $"스킨 쌍 ({asset.Skins.Count})", true);
            if (!_foldout)
            {
                return false;
            }

            bool changed = _changedBeforeExit;
            _changedBeforeExit = false;
            EditorGUILayout.HelpBox("같은 타임라인을 다른 시트(보통 변형 에셋의 결과 시트)에도 굽습니다. 쌍마다 결과가 따로라 한쪽을 다시 구워도 다른 쪽은 그대로입니다. 재료 시트를 비우면 결과 시트를 재료로 씁니다.", MessageType.None);
            for (int i = 0; i < asset.Skins.Count; i++)
            {
                SpriteTimelineSkin skin = asset.Skins[i];
                if (skin == null)
                {
                    continue;
                }

                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    //== 이름은 표시와 다음 굽기의 텍스처 파일 이름에만 쓰여 다시 굽기 필요 여부와 상관없으므로, 상태를 다시 계산하지 않습니다.
                    //== 글자마다 Undo 기록이 쌓이지 않도록 입력을 마칠 때 반영합니다.
                    EditorGUI.BeginChangeCheck();
                    string name = EditorGUILayout.DelayedTextField(new GUIContent("이름", "표시용 이름. 다음 굽기부터 구운 텍스처 파일 이름에도 쓰입니다. 비우면 결과 시트 이름."), skin.name);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(asset, "스킨 쌍 이름 바꾸기");
                        skin.name = name;
                        EditorUtility.SetDirty(asset);
                    }

                    EditorGUI.BeginChangeCheck();
                    SpriteSheetAsset material = (SpriteSheetAsset)EditorGUILayout.ObjectField(new GUIContent("재료 시트", "블록의 애니메이션·프레임을 찾을 시트. 비우면 결과 시트."), skin.materialSheet, typeof(SpriteSheetAsset), false);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(asset, "스킨 쌍 재료 시트 바꾸기");
                        skin.materialSheet = material;
                        EditorUtility.SetDirty(asset);
                        changed = true;
                    }

                    EditorGUI.BeginChangeCheck();
                    SpriteSheetAsset output = (SpriteSheetAsset)EditorGUILayout.ObjectField(new GUIContent("결과 시트", "결과를 넣을 시트. 기본 Sheet 나 다른 쌍과 달라야 합니다."), skin.outputSheet, typeof(SpriteSheetAsset), false);
                    if (EditorGUI.EndChangeCheck())
                    {
                        //== 대화 상자를 띄울 수 있고 목록이 바뀌므로 이번 그리기를 끊고, 상태는 다음 Draw 의 반환값으로 다시 계산하게 합니다.
                        SpriteTimelineBaker.ChangeSkinOutput(asset, skin, output);
                        _changedBeforeExit = true;
                        GUIUtility.ExitGUI();
                    }

                    _statusById.TryGetValue(skin.id ?? string.Empty, out string status);
                    _staleById.TryGetValue(skin.id ?? string.Empty, out bool stale);
                    //== 설정 검사는 프로젝트의 다른 타임라인 에셋도 훑으므로 그릴 때마다 하지 않고 Refresh 의 결과를 씁니다. 아직 계산 전이면 한 번 합니다.
                    if (!_errorById.TryGetValue(skin.id ?? string.Empty, out string error))
                    {
                        error = SpriteTimelineBaker.ValidateSkin(asset, skin);
                    }

                    if (status != null)
                    {
                        EditorGUILayout.LabelField(status, error != null || stale ? EditorStyles.boldLabel : EditorStyles.miniLabel);
                    }

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUI.DisabledScope(error != null))
                        {
                            if (GUILayout.Button(stale ? "굽기 (필요)" : "굽기"))
                            {
                                SpriteSheetBaker.Report report = SpriteTimelineBaker.BakeSkin(asset, skin);
                                SetSummary(new SpriteTimelineBakeTarget(asset, skin), report);
                                _changedBeforeExit = true;
                                GUIUtility.ExitGUI();
                            }
                        }

                        if (GUILayout.Button("빼기", GUILayout.Width(48f)))
                        {
                            int choice = EditorUtility.DisplayDialogComplex("스킨 쌍 빼기", $"스킨 쌍 '{skin.DisplayName}' 을 목록에서 뺍니다. 이 쌍이 결과 시트에 넣은 애니메이션·프레임과 텍스처도 지울까요?", "결과도 지우기", "취소", "목록에서만 빼기");
                            if (choice != 1)
                            {
                                SpriteTimelineBaker.RemoveSkin(asset, skin, choice == 0);
                                _changedBeforeExit = true;
                                GUIUtility.ExitGUI();
                            }
                        }
                    }
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("+ 스킨 쌍 추가"))
                {
                    SpriteTimelineBaker.AddSkin(asset, null);
                    changed = true;
                }

                if (GUILayout.Button(new GUIContent("모두 굽기", "기본 쌍(Sheet)과 모든 스킨 쌍을 차례로 굽습니다.")))
                {
                    List<KeyValuePair<SpriteTimelineBakeTarget, SpriteSheetBaker.Report>> results = SpriteTimelineBaker.BakeAll(asset);
                    SetSummary(results);
                    _changedBeforeExit = true;
                    GUIUtility.ExitGUI();
                }
            }

            if (_lastSummary != null)
            {
                EditorGUILayout.HelpBox(_lastSummary, _lastSummaryType);
            }

            return changed;
        }

        #endregion

        #region Private Helpers

        private void SetSummary(SpriteTimelineBakeTarget target, SpriteSheetBaker.Report report)
        {
            SetSummary(new List<KeyValuePair<SpriteTimelineBakeTarget, SpriteSheetBaker.Report>> { new KeyValuePair<SpriteTimelineBakeTarget, SpriteSheetBaker.Report>(target, report) });
        }

        private void SetSummary(List<KeyValuePair<SpriteTimelineBakeTarget, SpriteSheetBaker.Report>> results)
        {
            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            bool failed = false;
            bool warned = false;
            foreach (KeyValuePair<SpriteTimelineBakeTarget, SpriteSheetBaker.Report> pair in results)
            {
                SpriteSheetBaker.Report report = pair.Value;
                if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                if (!report.Success)
                {
                    failed = true;
                    builder.Append($"{pair.Key.Label}: 실패 — {report.Error}");
                    Debug.LogError($"[SpriteTimeline] '{pair.Key.Label}' 굽기 실패: {report.Error}", pair.Key.Asset);
                    continue;
                }

                builder.Append($"{pair.Key.Label}: 결과 프레임 {report.FrameCount} 개, 텍스처 {report.PageCount} 장, 경고 {report.Warnings.Count} 개");
                if (report.Warnings.Count > 0)
                {
                    warned = true;
                    Debug.LogWarning($"[SpriteTimeline] '{pair.Key.Label}' 굽기 경고:\n{string.Join("\n", report.Warnings)}", pair.Key.Asset);
                }
            }

            _lastSummary = builder.Length > 0 ? builder.ToString() : "구울 대상이 없습니다.";
            _lastSummaryType = failed ? MessageType.Error : warned ? MessageType.Warning : MessageType.Info;
        }

        #endregion
    }
}
