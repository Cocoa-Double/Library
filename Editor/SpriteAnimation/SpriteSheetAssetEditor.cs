using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 스프라이트 시트 인스펙터입니다. 위쪽에서 원본과 굽기 설정을 정하고 굽고, 아래쪽에서 프레임과 애니메이션을 봅니다.
    /// </summary>
    /// <remarks>
    /// 원본 이미지나 설정이 마지막 굽기 뒤에 바뀌면 "다시 굽기 필요" 를 표시합니다. 원본과 설정 칸은 Sprite Animation 창의 "시트 설정" 과 같은 코드(SpriteSheetSettingsGui)로 그립니다.
    /// </remarks>
    [CustomEditor(typeof(SpriteSheetAsset))]
    public sealed class SpriteSheetAssetEditor : UnityEditor.Editor
    {
        #region Fields

        private SerializedProperty _defaultFps;
        private SerializedProperty _frames;
        private SerializedProperty _clips;
        private SerializedProperty _pages;
        private SpriteSheetSettingsGui _settingsGui;
        private bool _showFrames;
        private List<SpriteTimelineAsset> _timelineAssets = new List<SpriteTimelineAsset>();
        private List<SpriteSheetVariantAsset> _variants = new List<SpriteSheetVariantAsset>();
        private SpriteSheetVariantAsset _producer;

        #endregion

        #region Unity Messages

        private void OnEnable()
        {
            _defaultFps = serializedObject.FindProperty("_defaultFps");
            _frames = serializedObject.FindProperty("_frames");
            _clips = serializedObject.FindProperty("_clips");
            _pages = serializedObject.FindProperty("_pages");
            _settingsGui = new SpriteSheetSettingsGui(Repaint);
            RefreshStatus();
            EditorApplication.projectChanged += ScheduleRefresh;
        }

        private void OnDisable()
        {
            EditorApplication.projectChanged -= ScheduleRefresh;
            EditorApplication.delayCall -= RefreshStatus;
            _settingsGui?.CancelScheduledRefresh();
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            SpriteSheetAsset sheet = (SpriteSheetAsset)target;

            if (GUILayout.Button("편집 창 열기", GUILayout.Height(28f)))
            {
                SpriteAnimationWindow.Open(sheet);
                GUIUtility.ExitGUI();
            }

            EditorGUILayout.HelpBox($"애니메이션 {sheet.Clips.Count} 개, 프레임 {sheet.Frames.Count} 개. 애니메이션과 이벤트, 기준점, 굽기 설정은 편집 창에서도 다룹니다(메뉴 Cocoa > Lib > Sprite Animation, 또는 시트 더블클릭).", MessageType.None);
            DrawTimelineOwners(sheet);
            DrawVariants(sheet);
            EditorGUILayout.Space();

            EditorGUILayout.LabelField("시트 굽기", EditorStyles.boldLabel);
            if (_settingsGui.Draw(serializedObject))
            {
                RefreshStatus();

                //== 오래 걸린 작업과 진행 표시줄 뒤에는 레이아웃이 어긋나므로 이번 그리기를 끝냅니다.
                GUIUtility.ExitGUI();
            }

            EditorGUILayout.Space();
            EditorGUILayout.PropertyField(_defaultFps);

            //== 원본 데이터는 접어 두고, 필요할 때만 직접 고칩니다.
            _showFrames = EditorGUILayout.Foldout(_showFrames, "원본 데이터 (애니메이션, 프레임, 텍스처)", true);
            if (_showFrames)
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(_clips, true);
                EditorGUILayout.PropertyField(_frames, true);
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.PropertyField(_pages, true);
                }

                EditorGUI.indentLevel--;
            }

            serializedObject.ApplyModifiedProperties();
        }

        #endregion

        #region Private Helpers

        //== 타임라인 에셋이 이 시트에 넣은 애니메이션과 프레임을 알립니다. 그 결과는 타임라인을 다시 구우면 덮어써집니다.
        private void DrawTimelineOwners(SpriteSheetAsset sheet)
        {
            foreach (SpriteTimelineAsset asset in _timelineAssets)
            {
                if (asset == null)
                {
                    continue;
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.HelpBox($"타임라인 '{asset.name}' 이 만든 애니메이션 {asset.OwnedClips.Count} 개, 프레임 {asset.OwnedFrames.Count} 개가 들어 있습니다. 시트를 다시 굽거나 가져오면 함께 다시 굽습니다.", MessageType.None);
                    if (GUILayout.Button(new GUIContent("열기", "타임라인 창에서 엽니다."), GUILayout.Width(44f), GUILayout.Height(38f)))
                    {
                        EditorGUIUtility.PingObject(asset);
                        SpriteTimelineWindow.Open(asset);
                        GUIUtility.ExitGUI();
                    }
                }
            }

            if (_timelineAssets.Count == 0 && GUILayout.Button(new GUIContent("타임라인 만들기", "이 시트의 애니메이션을 레이어로 겹쳐 새 애니메이션을 굽는 타임라인 에셋을 만듭니다."), EditorStyles.miniButton))
            {
                SpriteTimelineWindow.OpenForSheet(sheet);
                GUIUtility.ExitGUI();
            }
        }

        //== 이 시트를 만든 변형 에셋(결과 시트일 때)과, 이 시트를 원본으로 쓰는 변형 에셋을 알립니다.
        private void DrawVariants(SpriteSheetAsset sheet)
        {
            if (_producer != null)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.HelpBox($"변형 에셋 '{_producer.name}' 이 원본 '{(_producer.Source != null ? _producer.Source.name : "(없음)")}' 에서 만든 스킨 시트입니다. 아래 시트 굽기 대신 변형 에셋을 구우세요(여기서 굽기를 누르면 변형 에셋을 굽습니다).", MessageType.Info);
                    if (GUILayout.Button(new GUIContent("열기", "변형 에셋을 선택합니다."), GUILayout.Width(44f), GUILayout.Height(38f)))
                    {
                        Selection.activeObject = _producer;
                        GUIUtility.ExitGUI();
                    }
                }
            }

            foreach (SpriteSheetVariantAsset variant in _variants)
            {
                if (variant == null)
                {
                    continue;
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.HelpBox($"변형 에셋 '{variant.name}' 이 이 시트로 스킨 시트 '{(variant.Output != null ? variant.Output.name : "(결과 없음)")}' 를 만듭니다. 이 시트를 다시 굽거나 가져오면 함께 다시 굽습니다.", MessageType.None);
                    if (GUILayout.Button(new GUIContent("열기", "변형 에셋을 선택합니다."), GUILayout.Width(44f), GUILayout.Height(38f)))
                    {
                        Selection.activeObject = variant;
                        GUIUtility.ExitGUI();
                    }
                }
            }
        }

        //== 굽기와 저장처럼 프로젝트 변경이 몰려도 한 번만 다시 계산합니다.
        private void ScheduleRefresh()
        {
            EditorApplication.delayCall -= RefreshStatus;
            EditorApplication.delayCall += RefreshStatus;
        }

        //== 원본 목록과 타임라인 에셋을 다시 찾고 요약을 다시 계산합니다.
        private void RefreshStatus()
        {
            if (this == null || target == null)
            {
                return;
            }

            SpriteSheetAsset sheet = (SpriteSheetAsset)target;
            _timelineAssets = SpriteTimelineBaker.FindAssetsFor(sheet);
            _variants = SpriteSheetVariantBaker.FindVariantsOf(sheet);
            _producer = SpriteSheetVariantBaker.FindProducer(sheet);
            _settingsGui.Bind(sheet);
        }

        #endregion
    }
}
