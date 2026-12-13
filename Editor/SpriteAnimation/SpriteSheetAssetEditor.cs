using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 스프라이트 시트 인스펙터입니다. 위쪽에서 원본 폴더와 굽기 설정을 정하고 굽고, 아래쪽에서 프레임과 애니메이션을 봅니다.
    /// </summary>
    /// <remarks>원본 이미지나 설정이 마지막 굽기 뒤에 바뀌면 "다시 굽기 필요" 를 표시합니다.</remarks>
    [CustomEditor(typeof(SpriteSheetAsset))]
    public sealed class SpriteSheetAssetEditor : UnityEditor.Editor
    {
        #region Constants

        //== JSON 에서 가져온 시트에는 쓰이지 않는 폴더 굽기 전용 설정.
        private static readonly string[] FolderOnlySettings = { "includeSubfolders", "maxSize", "padding", "extrude", "trim", "alphaThreshold", "removeDuplicates", "powerOfTwo" };

        #endregion

        #region Fields

        private SerializedProperty _bakeSettings;
        private SerializedProperty _defaultFps;
        private SerializedProperty _frames;
        private SerializedProperty _clips;
        private SerializedProperty _pages;
        private bool _isStale;
        private int _sourceCount;

        //== 마지막으로 찾은 원본 이미지 경로. 설정 칸을 고칠 때는 폴더를 다시 훑지 않고 이것으로 요약만 다시 계산합니다.
        private List<string> _sources = new List<string>();
        private SpriteSheetBaker.Report _lastReport;
        private bool _showFrames;
        private List<SpriteTimelineAsset> _timelineAssets = new List<SpriteTimelineAsset>();

        #endregion

        #region Unity Messages

        private void OnEnable()
        {
            _bakeSettings = serializedObject.FindProperty("_bakeSettings");
            _defaultFps = serializedObject.FindProperty("_defaultFps");
            _frames = serializedObject.FindProperty("_frames");
            _clips = serializedObject.FindProperty("_clips");
            _pages = serializedObject.FindProperty("_pages");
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
            serializedObject.Update();
            SpriteSheetAsset sheet = (SpriteSheetAsset)target;

            if (GUILayout.Button("편집 창 열기", GUILayout.Height(28f)))
            {
                SpriteAnimationWindow.Open(sheet);
                GUIUtility.ExitGUI();
            }

            EditorGUILayout.HelpBox($"애니메이션 {sheet.Clips.Count} 개, 프레임 {sheet.Frames.Count} 개. 애니메이션과 이벤트, 기준점은 편집 창에서 다룹니다(메뉴 Cocoa > Lib > Sprite Animation, 또는 시트 더블클릭).", MessageType.None);
            DrawTimelineOwners(sheet);
            EditorGUILayout.Space();

            DrawBakeSection(sheet);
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

        private void DrawBakeSection(SpriteSheetAsset sheet)
        {
            EditorGUILayout.LabelField("시트 굽기", EditorStyles.boldLabel);

            //== JSON 에서 가져온 시트는 폴더 대신 JSON 을 보여 줍니다. JSON 칸을 비우면 폴더 굽기로 돌아갑니다.
            SerializedProperty importProperty = _bakeSettings.FindPropertyRelative("importSource");
            bool isImported = !string.IsNullOrEmpty(importProperty.stringValue);
            TextAsset json = isImported ? AssetDatabase.LoadAssetAtPath<TextAsset>(importProperty.stringValue) : null;
            EditorGUI.BeginChangeCheck();
            TextAsset pickedJson = (TextAsset)EditorGUILayout.ObjectField(new GUIContent("Import Json", "Aseprite 나 TexturePacker 에서 내보낸 JSON. 넣으면 폴더 대신 이 JSON 에서 가져오고, 비우면 폴더에서 굽습니다."), json, typeof(TextAsset), false);
            if (EditorGUI.EndChangeCheck())
            {
                string jsonPath = pickedJson != null ? AssetDatabase.GetAssetPath(pickedJson) : string.Empty;
                if (pickedJson == null || jsonPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    importProperty.stringValue = jsonPath;
                    serializedObject.ApplyModifiedProperties();
                    isImported = jsonPath.Length > 0;
                    RefreshStatus();
                }
                else
                {
                    Debug.LogWarning("[SpriteSheet] .json 파일을 넣어 주세요.");
                }
            }

            if (isImported && json == null && pickedJson == null)
            {
                EditorGUILayout.HelpBox($"JSON '{importProperty.stringValue}' 을 찾을 수 없습니다. 옮기거나 이름을 바꿨다면 다시 넣어 주세요.", MessageType.Error);
            }

            SerializedProperty folderProperty = _bakeSettings.FindPropertyRelative("sourceFolder");
            DefaultAsset folder = string.IsNullOrEmpty(folderProperty.stringValue) ? null : AssetDatabase.LoadAssetAtPath<DefaultAsset>(folderProperty.stringValue);

            EditorGUI.BeginChangeCheck();
            DefaultAsset picked = isImported ? folder : (DefaultAsset)EditorGUILayout.ObjectField(new GUIContent("Source Folder", "프레임 이미지가 들어 있는 폴더. Project 창에서 폴더를 끌어다 놓으세요."), folder, typeof(DefaultAsset), false);
            if (EditorGUI.EndChangeCheck())
            {
                string path = picked != null ? AssetDatabase.GetAssetPath(picked) : string.Empty;
                if (picked == null || AssetDatabase.IsValidFolder(path))
                {
                    folderProperty.stringValue = path;
                    serializedObject.ApplyModifiedProperties();
                    RefreshStatus();
                }
                else
                {
                    Debug.LogWarning("[SpriteSheet] 폴더를 넣어 주세요.");
                }
            }

            //== 폴더 칸을 뺀 나머지 굽기 설정을 그립니다.
            SerializedProperty iterator = _bakeSettings.Copy();
            SerializedProperty end = iterator.GetEndProperty();
            bool enterChildren = true;
            EditorGUI.BeginChangeCheck();
            while (iterator.NextVisible(enterChildren) && !SerializedProperty.EqualContents(iterator, end))
            {
                enterChildren = false;
                //== 폴더와 JSON 칸은 위에서 그렸고, 가져온 시트에는 폴더 굽기 전용 설정을 보이지 않습니다.
                if (iterator.name == "sourceFolder" || iterator.name == "importSource")
                {
                    continue;
                }

                if (isImported && Array.IndexOf(FolderOnlySettings, iterator.name) >= 0)
                {
                    continue;
                }

                if (iterator.name == "customPivot" && _bakeSettings.FindPropertyRelative("pivotMode").enumValueIndex != (int)SpritePivotMode.Custom)
                {
                    continue;
                }

                EditorGUILayout.PropertyField(iterator, true);
            }

            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                RefreshSignature();
            }

            DrawStatus(sheet);

            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(folderProperty.stringValue) && !isImported))
            {
                string label = isImported ? "다시 가져오기" : "굽기";
                if (GUILayout.Button(_isStale ? $"{label} (필요)" : label, GUILayout.Height(26f)))
                {
                    serializedObject.ApplyModifiedProperties();
                    _lastReport = SpriteSheetBaker.Bake(sheet);
                    serializedObject.Update();
                    RefreshStatus();
                    LogReport(sheet, _lastReport);

                    //== 오래 걸린 작업과 진행 표시줄 뒤에는 레이아웃이 어긋나므로 이번 그리기를 끝냅니다.
                    GUIUtility.ExitGUI();
                }
            }

            DrawReport(_lastReport);
        }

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

        private void DrawStatus(SpriteSheetAsset sheet)
        {
            if (SpriteSheetBaker.IsImported(sheet))
            {
                EditorGUILayout.HelpBox(_isStale ? "JSON 이나 텍스처가 바뀌었습니다. 다시 가져오세요." : $"최신 상태입니다. 프레임 {sheet.Frames.Count} 개.", _isStale ? MessageType.Warning : MessageType.None);
                return;
            }

            if (string.IsNullOrEmpty(sheet.BakeSettings.sourceFolder))
            {
                EditorGUILayout.HelpBox("Source Folder 에 프레임 이미지 폴더를 넣고 굽기를 누르세요. Aseprite, TexturePacker 의 JSON 은 JSON 파일을 우클릭해 Create > Cocoa > Lib > Sprite Sheet from JSON 으로 가져옵니다.", MessageType.Info);
                return;
            }

            if (_isStale)
            {
                string message = string.IsNullOrEmpty(sheet.BakedSignature)
                    ? $"아직 굽지 않았습니다. 원본 이미지 {_sourceCount} 장."
                    : $"원본 이미지나 설정이 바뀌었습니다. 다시 구워야 합니다. 원본 이미지 {_sourceCount} 장.";
                EditorGUILayout.HelpBox(message, MessageType.Warning);
                return;
            }

            EditorGUILayout.HelpBox($"최신 상태입니다. 프레임 {sheet.Frames.Count} 개, 텍스처 {sheet.Pages.Count} 장.", MessageType.None);
        }

        private static void DrawReport(SpriteSheetBaker.Report report)
        {
            if (report == null)
            {
                return;
            }

            if (!report.Success)
            {
                EditorGUILayout.HelpBox("굽기 실패: " + report.Error, MessageType.Error);
                return;
            }

            List<string> lines = new List<string>
            {
                $"프레임 {report.FrameCount} 개 (텍스처에 들어간 이미지 {report.UniqueCount} 개), 텍스처 {report.PageCount} 장."
            };

            if (report.Added.Count > 0)
            {
                lines.Add("새 프레임: " + string.Join(", ", report.Added));
            }

            if (report.Removed.Count > 0)
            {
                lines.Add("사라진 프레임(이 이름을 쓰는 애니메이션 칸은 비어 보입니다): " + string.Join(", ", report.Removed));
            }

            lines.AddRange(report.Warnings);
            EditorGUILayout.HelpBox(string.Join("\n", lines), report.Removed.Count > 0 || report.Warnings.Count > 0 ? MessageType.Warning : MessageType.Info);
        }

        private static void LogReport(SpriteSheetAsset sheet, SpriteSheetBaker.Report report)
        {
            if (report.Success)
            {
                Debug.Log($"[SpriteSheet] '{sheet.name}' 을 {(SpriteSheetBaker.IsImported(sheet) ? "가져왔습니다" : "구웠습니다")}. 프레임 {report.FrameCount} 개, 텍스처 {report.PageCount} 장.", sheet);
            }
            else
            {
                Debug.LogError($"[SpriteSheet] '{sheet.name}' {(SpriteSheetBaker.IsImported(sheet) ? "가져오기" : "굽기")} 실패: {report.Error}", sheet);
            }
        }

        //== 굽기와 저장처럼 프로젝트 변경이 몰려도 한 번만 다시 계산합니다.
        private void ScheduleRefresh()
        {
            EditorApplication.delayCall -= RefreshStatus;
            EditorApplication.delayCall += RefreshStatus;
        }

        //== 원본 목록과 타임라인 에셋을 다시 찾고 요약을 다시 계산합니다. JSON 에서 가져온 시트는 폴더를 훑지 않습니다.
        private void RefreshStatus()
        {
            if (this == null || target == null)
            {
                return;
            }

            SpriteSheetAsset sheet = (SpriteSheetAsset)target;
            _timelineAssets = SpriteTimelineBaker.FindAssetsFor(sheet);
            _sources = SpriteSheetBaker.IsImported(sheet) ? new List<string>() : SpriteSheetBaker.FindSourceImages(sheet);
            _sourceCount = _sources.Count;
            RefreshSignature();
        }

        //== 이미 찾은 원본 목록으로 다시 굽기 필요 여부만 다시 계산합니다.
        private void RefreshSignature()
        {
            if (this == null || target == null)
            {
                return;
            }

            SpriteSheetAsset sheet = (SpriteSheetAsset)target;
            if (SpriteSheetBaker.IsImported(sheet))
            {
                _isStale = SpriteSheetBaker.IsStale(sheet);
            }
            else
            {
                _isStale = !string.IsNullOrEmpty(sheet.BakeSettings.sourceFolder)
                    && (string.IsNullOrEmpty(sheet.BakedSignature) || sheet.BakedSignature != SpriteSheetBaker.ComputeSignature(sheet, _sources));
            }

            Repaint();
        }

        #endregion
    }
}
