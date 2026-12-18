using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 타임라인 에셋 인스펙터입니다. 편집 창 열기, 굽기 상태와 굽기, 원본 데이터를 보여 줍니다. 타임라인 편집은 창에서 합니다.
    /// </summary>
    /// <remarks>시트를 바꾸면 이전 시트에 넣은 결과를 지울지 묻습니다. 타임라인이 많으면 원본 데이터 대신 요약을 보여 줍니다.</remarks>
    [CustomEditor(typeof(SpriteTimelineAsset))]
    public sealed class SpriteTimelineAssetEditor : UnityEditor.Editor
    {
        #region Constants

        //== 블록이 이보다 많으면 원본 타임라인 목록을 그리지 않고 요약만 보여 줍니다(큰 목록은 인스펙터를 느리게 합니다).
        private const int MaxRawBlocks = 60;

        #endregion

        #region Fields

        private SerializedProperty _output;
        private SerializedProperty _timelines;
        private SerializedProperty _pages;
        private SerializedProperty _ownedFrames;
        private SerializedProperty _ownedClips;
        private bool _isStale;
        private int _emptyTimelineCount;
        private bool _showData;
        private bool _showLargeData;
        private int _lastDirtyCount = -1;
        private SpriteSheetBaker.Report _lastReport;
        private readonly SpriteTimelineSkinsGui _skinsGui = new SpriteTimelineSkinsGui();

        #endregion

        #region Unity Messages

        private void OnEnable()
        {
            _output = serializedObject.FindProperty("_output");
            _timelines = serializedObject.FindProperty("_timelines");
            _pages = serializedObject.FindProperty("_pages");
            _ownedFrames = serializedObject.FindProperty("_ownedFrames");
            _ownedClips = serializedObject.FindProperty("_ownedClips");
            RefreshStatus();
            EditorApplication.projectChanged += ScheduleRefresh;
        }

        private void OnDisable()
        {
            EditorApplication.projectChanged -= ScheduleRefresh;
            EditorApplication.delayCall -= RefreshStatus;
        }

        public override void OnInspectorGUI()
        {
            SpriteTimelineAsset asset = (SpriteTimelineAsset)target;

            //== 타임라인 창에서 고치면 에셋의 변경 횟수가 늘므로 그때 다시 굽기 필요 여부를 다시 계산합니다.
            int dirtyCount = EditorUtility.GetDirtyCount(asset);
            if (dirtyCount != _lastDirtyCount)
            {
                _lastDirtyCount = dirtyCount;
                RefreshStatus();
            }

            serializedObject.Update();
            if (GUILayout.Button("타임라인 창 열기", GUILayout.Height(28f)))
            {
                SpriteTimelineWindow.Open(asset);
                GUIUtility.ExitGUI();
            }

            EditorGUILayout.HelpBox($"타임라인 {asset.Timelines.Count} 개. 레이어와 블록은 타임라인 창에서 편집합니다(메뉴 Cocoa > Lib > Sprite Timeline, 또는 에셋 더블클릭).", MessageType.None);
            EditorGUILayout.Space();

            //== 시트를 바꿀 때는 이전 시트의 결과를 정리하는 경로를 거칩니다.
            EditorGUI.BeginChangeCheck();
            SpriteSheetAsset sheet = (SpriteSheetAsset)EditorGUILayout.ObjectField(new GUIContent("Sheet", "재료를 가져오고 결과를 넣을 시트."), asset.Sheet, typeof(SpriteSheetAsset), false);
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                SpriteTimelineBaker.ChangeSheet(asset, sheet);
                serializedObject.Update();
                RefreshStatus();
                GUIUtility.ExitGUI();
            }

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(_output, true);
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                RefreshStatus();
            }

            if (asset.Sheet != null)
            {
                string status = !_isStale
                    ? $"최신 상태입니다. 결과 애니메이션 {asset.OwnedClips.Count} 개, 프레임 {asset.OwnedFrames.Count} 개, 텍스처 {asset.Pages.Count} 장."
                    : (SpriteTimelineBaker.IsPartial(asset) ? "지난 굽기에서 일부 타임라인이 실패했습니다." : "타임라인이나 재료가 바뀌었습니다. 다시 구워야 합니다.");
                EditorGUILayout.HelpBox(status, _isStale ? MessageType.Warning : MessageType.None);
                if (_emptyTimelineCount > 0)
                {
                    EditorGUILayout.HelpBox($"비어 있는 타임라인 {_emptyTimelineCount}개: 예전 결과 유지. 블록을 넣거나 레이어를 켜야 다시 구워집니다.", MessageType.Warning);
                }
                if (GUILayout.Button(_isStale ? "굽기 (필요)" : "굽기", GUILayout.Height(26f)))
                {
                    serializedObject.ApplyModifiedProperties();
                    _lastReport = SpriteTimelineBaker.Bake(asset);
                    if (!_lastReport.Success)
                    {
                        Debug.LogError($"[SpriteTimeline] '{asset.name}' 굽기 실패: {_lastReport.Error}", asset);
                    }
                    else if (_lastReport.Warnings.Count > 0)
                    {
                        Debug.LogWarning($"[SpriteTimeline] '{asset.name}' 굽기 경고:\n{string.Join("\n", _lastReport.Warnings)}", asset);
                    }

                    serializedObject.Update();
                    RefreshStatus();
                    GUIUtility.ExitGUI();
                }

                if (_lastReport != null)
                {
                    EditorGUILayout.HelpBox(_lastReport.Success ? $"결과 프레임 {_lastReport.FrameCount} 개, 텍스처 {_lastReport.PageCount} 장. 경고 {_lastReport.Warnings.Count} 개(콘솔)." : "굽기 실패: " + _lastReport.Error, _lastReport.Success ? MessageType.Info : MessageType.Error);
                }
            }

            EditorGUILayout.Space();
            if (_skinsGui.Draw(asset))
            {
                serializedObject.Update();
                RefreshStatus();
            }

            //== 원본 데이터는 접어 두고, 필요할 때만 봅니다. 구운 결과 목록은 고치지 않습니다.
            _showData = EditorGUILayout.Foldout(_showData, "원본 데이터 (타임라인, 구운 결과)", true);
            if (_showData)
            {
                EditorGUI.indentLevel++;
                DrawRawTimelines(asset);
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.ObjectField("Baked Sheet", asset.BakedSheet, typeof(SpriteSheetAsset), false);
                    EditorGUILayout.PropertyField(_pages, true);
                    EditorGUILayout.PropertyField(_ownedClips, true);
                    EditorGUILayout.PropertyField(_ownedFrames, true);
                }

                EditorGUI.indentLevel--;
            }

            if (serializedObject.ApplyModifiedProperties())
            {
                RefreshStatus();
            }
        }

        #endregion

        #region Private Helpers

        //== 블록이 많으면 요약만 보여 주고, 원하면 펼칩니다.
        private void DrawRawTimelines(SpriteTimelineAsset asset)
        {
            int blockCount = 0;
            foreach (SpriteTimeline timeline in asset.Timelines)
            {
                if (timeline?.layers == null)
                {
                    continue;
                }

                foreach (SpriteTimelineLayer layer in timeline.layers)
                {
                    blockCount += layer?.blocks?.Count ?? 0;
                }
            }

            if (blockCount > MaxRawBlocks && !_showLargeData)
            {
                EditorGUILayout.HelpBox($"타임라인 {asset.Timelines.Count} 개, 블록 {blockCount} 개. 목록이 커서 요약만 보여 줍니다. 편집은 타임라인 창에서 하세요.", MessageType.None);
                if (GUILayout.Button("그래도 펼치기", EditorStyles.miniButton))
                {
                    _showLargeData = true;
                }

                return;
            }

            EditorGUILayout.PropertyField(_timelines, true);
        }

        //== 굽기와 저장처럼 프로젝트 변경이 몰려도 한 번만 다시 계산합니다.
        private void ScheduleRefresh()
        {
            EditorApplication.delayCall -= RefreshStatus;
            EditorApplication.delayCall += RefreshStatus;
        }

        private void RefreshStatus()
        {
            if (this == null || target == null)
            {
                return;
            }

            _isStale = SpriteTimelineBaker.IsStale((SpriteTimelineAsset)target);
            _emptyTimelineCount = SpriteTimelineBaker.CountEmptyTimelines((SpriteTimelineAsset)target);
            _skinsGui.Refresh((SpriteTimelineAsset)target);
            Repaint();
        }

        #endregion
    }
}
