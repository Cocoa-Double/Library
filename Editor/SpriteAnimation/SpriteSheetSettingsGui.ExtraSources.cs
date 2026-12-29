using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 시트 설정의 추가 원본 목록 그리기, 더하기, 빼기.
    internal sealed partial class SpriteSheetSettingsGui
    {
        #region Private Helpers - Extra Sources

        //== 추가 원본 목록, 원본 추가 버튼, 끌어다 놓는 칸. 목록 구성이 바뀌거나 구웠으면 true(부른 쪽이 그리기를 끝냄).
        //== 첫 원본이 없으면 추가 원본을 굽지 않으므로 더하기는 막고, 남은 원본을 보고 뺄 수만 있게 경고와 함께 그립니다.
        private bool DrawExtraSources(SerializedObject serializedObject, SerializedProperty settings, SpriteSheetSourceKind kind)
        {
            SerializedProperty sources = settings.FindPropertyRelative("extraSources");
            if (kind == SpriteSheetSourceKind.None && sources.arraySize == 0)
            {
                return false;
            }

            EditorGUILayout.Space(4f);
            UpdateSourceHeaders();
            _showExtraSources = EditorGUILayout.Foldout(_showExtraSources, _sourceHeaders.Count > 0 ? _sourceHeaders[0] : "추가 원본", true, EditorStyles.foldoutHeader);
            if (!_showExtraSources)
            {
                return false;
            }

            if (kind == SpriteSheetSourceKind.None)
            {
                EditorGUILayout.HelpBox("첫 원본이 없어 추가 원본을 굽지 않습니다. 먼저 위에서 첫 원본(폴더·JSON·GIF·이미지)을 정하거나, 필요 없는 추가 원본을 빼세요.", MessageType.Warning);
            }

            for (int i = 0; i < sources.arraySize; i++)
            {
                if (DrawExtraSource(serializedObject, settings, sources, i))
                {
                    GUIUtility.ExitGUI();
                }
            }

            if (kind == SpriteSheetSourceKind.None)
            {
                return false;
            }

            bool baked = false;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(AddJsonSourceContent, EditorStyles.miniButtonLeft))
                {
                    string absolute = EditorUtility.OpenFilePanel("JSON 원본", Application.dataPath, "json");
                    baked = AddPickedSource(serializedObject, absolute);
                    GUIUtility.ExitGUI();
                }

                if (GUILayout.Button(AddFolderSourceContent, EditorStyles.miniButtonRight))
                {
                    string absolute = EditorUtility.OpenFolderPanel("폴더 원본", Application.dataPath, string.Empty);
                    baked = AddPickedSource(serializedObject, absolute);
                    GUIUtility.ExitGUI();
                }
            }

            baked |= DrawSourceDropZone(serializedObject);
            if (_sourceError != null)
            {
                EditorGUILayout.HelpBox(_sourceError, MessageType.Error);
            }

            EditorGUILayout.Space(4f);
            return baked;
        }

        //== 추가 원본 하나. 종류에 맞는 칸(폴더, JSON, 나눈 텍스처, 파일 수, GIF·격자)을 보여 줍니다. 순서·빼기를 누르면 true.
        private bool DrawExtraSource(SerializedObject serializedObject, SerializedProperty settings, SerializedProperty sources, int index)
        {
            SerializedProperty source = sources.GetArrayElementAtIndex(index);
            SpriteSheetSource entry = index < _sheet.BakeSettings.extraSources.Count ? _sheet.BakeSettings.extraSources[index] : null;
            SpriteSheetSourceKind kind = SpriteSheetBaker.GetSourceKind(entry);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(index + 1 < _sourceHeaders.Count ? _sourceHeaders[index + 1] : $"원본 {index + 2}", EditorStyles.miniBoldLabel);
                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(index == 0))
                    {
                        if (GUILayout.Button(UpContent, EditorStyles.miniButtonLeft, GUILayout.Width(22f)))
                        {
                            sources.MoveArrayElement(index, index - 1);
                            MoveFrameCount(settings, sources, index, index - 1);
                            ApplySourceChange(serializedObject);
                            return true;
                        }
                    }

                    using (new EditorGUI.DisabledScope(index >= sources.arraySize - 1))
                    {
                        if (GUILayout.Button(DownContent, EditorStyles.miniButtonMid, GUILayout.Width(22f)))
                        {
                            sources.MoveArrayElement(index, index + 1);
                            MoveFrameCount(settings, sources, index, index + 1);
                            ApplySourceChange(serializedObject);
                            return true;
                        }
                    }

                    if (GUILayout.Button(RemoveSourceContent, EditorStyles.miniButtonRight, GUILayout.Width(22f)))
                    {
                        RemoveSource(serializedObject, index, entry);
                        return true;
                    }
                }

                switch (kind)
                {
                    case SpriteSheetSourceKind.Folder:
                        DrawSourcePath(serializedObject, source.FindPropertyRelative("sourceFolder"), SourceFolderLabel, typeof(DefaultAsset));
                        EditorGUI.BeginChangeCheck();
                        EditorGUILayout.PropertyField(source.FindPropertyRelative("includeSubfolders"), SubfoldersLabel);
                        if (EditorGUI.EndChangeCheck())
                        {
                            ApplySourceChange(serializedObject);
                        }

                        break;

                    case SpriteSheetSourceKind.Json:
                    {
                        DrawSourcePath(serializedObject, source.FindPropertyRelative("importSource"), SourceJsonLabel, typeof(TextAsset));
                        int related = entry?.relatedJsons?.Count ?? 0;
                        if (related > 0)
                        {
                            EditorGUILayout.LabelField($"TexturePacker Multipack: 함께 내보낸 JSON {related} 개도 가져옵니다.", EditorStyles.miniLabel);
                        }

                        break;
                    }

                    case SpriteSheetSourceKind.Sliced:
                        DrawSourcePath(serializedObject, source.FindPropertyRelative("slicedTexture"), SourceSlicedLabel, typeof(Texture2D));
                        break;

                    case SpriteSheetSourceKind.Files:
                        EditorGUILayout.LabelField($"프레임 이미지 {entry.sourceFiles.Count} 장. 바꾸려면 이 원본을 빼고 다시 끌어다 놓으세요.", EditorStyles.wordWrappedMiniLabel);
                        break;

                    case SpriteSheetSourceKind.None:
                        EditorGUILayout.HelpBox("비어 있는 원본입니다. 굽기에서 건너뜁니다. 빼거나 다시 더하세요.", MessageType.Info);
                        break;
                }

                //== 폴더·파일·GIF·격자 원본은 GIF·격자를 더 가질 수 있습니다(첫 원본과 같은 칸).
                if (kind == SpriteSheetSourceKind.Folder || kind == SpriteSheetSourceKind.Files || kind == SpriteSheetSourceKind.Images)
                {
                    SerializedProperty images = source.FindPropertyRelative("images");
                    for (int i = 0; i < images.arraySize; i++)
                    {
                        SerializedProperty image = images.GetArrayElementAtIndex(i);
                        EditorGUILayout.LabelField(Path.GetFileName(image.FindPropertyRelative("path").stringValue), EditorStyles.miniBoldLabel);
                        EditorGUI.BeginChangeCheck();
                        SerializedProperty clipName = image.FindPropertyRelative("clipName");
                        string newName = EditorGUILayout.DelayedTextField(ClipNameLabel, clipName.stringValue);
                        if (newName != clipName.stringValue)
                        {
                            clipName.stringValue = newName.Trim();
                        }

                        EditorGUILayout.PropertyField(image.FindPropertyRelative("loop"), LoopLabel);
                        if (!SpriteSheetBaker.IsGifPath(image.FindPropertyRelative("path").stringValue))
                        {
                            EditorGUILayout.DelayedFloatField(image.FindPropertyRelative("fps"), FpsLabel);
                            EditorGUI.indentLevel++;
                            DrawGridFields(image.FindPropertyRelative("grid"));
                            EditorGUI.indentLevel--;
                        }

                        if (EditorGUI.EndChangeCheck())
                        {
                            serializedObject.ApplyModifiedProperties();
                            ScheduleRefreshSignature();
                        }
                    }
                }
            }

            return false;
        }

        //== 원본 칸의 경로 하나(폴더, JSON, 나눈 텍스처)를 에셋 칸으로 보여 주고 바꿉니다. 바꾸면 원본 목록을 다시 계산합니다.
        private void DrawSourcePath(SerializedObject serializedObject, SerializedProperty pathProperty, GUIContent label, Type type)
        {
            UnityEngine.Object current = string.IsNullOrEmpty(pathProperty.stringValue) ? null : AssetDatabase.LoadAssetAtPath(pathProperty.stringValue, type);
            EditorGUI.BeginChangeCheck();
            UnityEngine.Object picked = EditorGUILayout.ObjectField(label, current, type, false);
            if (EditorGUI.EndChangeCheck() && picked != null)
            {
                string path = AssetDatabase.GetAssetPath(picked);
                bool valid = type == typeof(DefaultAsset) ? AssetDatabase.IsValidFolder(path)
                    : type == typeof(TextAsset) ? path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    : SpriteSheetBaker.IsSlicedTexture(path);
                if (valid)
                {
                    pathProperty.stringValue = path;
                    ApplySourceChange(serializedObject);
                }
                else
                {
                    _sourceError = type == typeof(DefaultAsset) ? "폴더를 넣어 주세요." : type == typeof(TextAsset) ? ".json 파일을 넣어 주세요." : "Sprite Mode 가 Multiple 이고 나눈 스프라이트가 있는 텍스처를 넣어 주세요.";

                    //== 오류 칸이 생겨 아래 컨트롤 수가 달라지므로 이번 그리기를 끝냅니다.
                    GUIUtility.ExitGUI();
                }
            }

            if (current == null && !string.IsNullOrEmpty(pathProperty.stringValue))
            {
                EditorGUILayout.HelpBox($"'{pathProperty.stringValue}' 을 찾을 수 없습니다. 옮기거나 이름을 바꿨다면 다시 넣어 주세요.", MessageType.Error);
            }
        }

        //== 추가 원본 순서를 바꿀 때 원본별 프레임 수 기록도 같이 옮겨, 다음 굽기 전까지 머리 글자의 프레임 수가 맞게 합니다(0 번은 첫 원본이라 +1).
        private static void MoveFrameCount(SerializedProperty settings, SerializedProperty sources, int from, int to)
        {
            SerializedProperty counts = settings.FindPropertyRelative("sourceFrameCounts");
            if (counts != null && counts.arraySize == sources.arraySize + 1)
            {
                counts.MoveArrayElement(from + 1, to + 1);
            }
        }

        //== 원본을 빼기 전에, 그 원본이 만든 애니메이션을 함께 지울지 묻습니다.
        private void RemoveSource(SerializedObject serializedObject, int index, SpriteSheetSource entry)
        {
            serializedObject.ApplyModifiedProperties();
            int recorded = SpriteSheetBaker.CollectRecordedClips(entry).Count;
            bool removeClips = false;
            if (recorded > 0)
            {
                int choice = EditorUtility.DisplayDialogComplex("원본 빼기", $"{SpriteSheetBaker.DescribeSource(entry)} 을 빼고 다시 구울 때 그 프레임도 뺍니다. 이 원본이 만든 애니메이션 {recorded} 개도 지울까요?\n\n남겨 두면 칸이 빈 애니메이션으로 남습니다(타임라인 소유와 다른 원본도 만드는 이름은 언제나 남깁니다).", "애니메이션도 지우기", "취소", "원본만 빼기");
                if (choice == 1)
                {
                    GUIUtility.ExitGUI();
                }

                removeClips = choice == 0;
            }

            SpriteSheetBaker.RemoveExtraSource(_sheet, index, removeClips);
            serializedObject.Update();
            Refresh();
        }

        //== 파일·폴더 고르기 창에서 고른 경로(프로젝트 안)를 원본으로 더하고 굽습니다. 취소면 false.
        private bool AddPickedSource(SerializedObject serializedObject, string absolute)
        {
            if (string.IsNullOrEmpty(absolute))
            {
                return false;
            }

            if (!SpriteSheetCreator.TryToAssetPath(absolute, out string assetPath))
            {
                _sourceError = "프로젝트(Assets) 안의 파일이나 폴더를 골라 주세요. 밖의 파일은 먼저 프로젝트로 복사하세요.";
                return false;
            }

            serializedObject.ApplyModifiedProperties();
            bool baked = AddSourceAndBake(new List<string> { assetPath }, out _);
            serializedObject.Update();
            return baked;
        }

        //== 폴더·JSON·나눈 텍스처·이미지·GIF 를 끌어다 놓는 칸(프로젝트 안 경로만). 놓아서 구웠으면 true.
        private bool DrawSourceDropZone(SerializedObject serializedObject)
        {
            Rect zone = GUILayoutUtility.GetRect(SourceDropContent, SpriteEditorGui.HintLabel, GUILayout.Height(34f), GUILayout.ExpandWidth(true));
            GUI.Box(zone, GUIContent.none, EditorStyles.helpBox);
            GUI.Label(zone, SourceDropContent, SpriteEditorGui.HintLabel);

            UnityEngine.Event current = UnityEngine.Event.current;
            if ((current.type != EventType.DragUpdated && current.type != EventType.DragPerform) || !zone.Contains(current.mousePosition))
            {
                return false;
            }

            string[] paths = DragAndDrop.paths;
            if (paths == null || paths.Length == 0)
            {
                return false;
            }

            List<string> assetPaths = new List<string>();
            bool usable = true;
            foreach (string path in paths)
            {
                usable &= SpriteSheetCreator.TryToAssetPath(path, out string assetPath);
                assetPaths.Add(assetPath);
            }

            DragAndDrop.visualMode = usable ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            bool baked = false;
            if (usable && current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                serializedObject.ApplyModifiedProperties();
                baked = AddSourceAndBake(assetPaths, out _);
                serializedObject.Update();
            }

            current.Use();
            return baked;
        }

        //== 목록 머리("추가 원본 (N)")와 원본마다의 머리("원본 2 · 종류 · 프레임 N 개"). 원본 수·종류·마지막 프레임 수가 바뀔 때만 다시 만듭니다.
        private void UpdateSourceHeaders()
        {
            SpriteSheetBakeSettings settings = _sheet.BakeSettings;
            List<SpriteSheetSource> extras = settings.extraSources ?? new List<SpriteSheetSource>();
            System.Text.StringBuilder key = new System.Text.StringBuilder();
            key.Append(extras.Count);
            foreach (SpriteSheetSource extra in extras)
            {
                key.Append('|').Append(SpriteSheetBaker.DescribeSource(extra));
            }

            foreach (int count in settings.sourceFrameCounts ?? new List<int>())
            {
                key.Append('#').Append(count);
            }

            if (key.ToString() == _sourceHeadersKey)
            {
                return;
            }

            _sourceHeadersKey = key.ToString();
            _sourceHeaders.Clear();
            List<int> counts = settings.sourceFrameCounts ?? new List<int>();
            bool hasCounts = counts.Count == extras.Count + 1 && SpriteSheetBaker.HasExtraSources(settings);
            _sourceHeaders.Add(hasCounts
                ? $"추가 원본 ({extras.Count}) · 첫 원본 프레임 {counts[0]} 개"
                : $"추가 원본 ({extras.Count})");
            for (int i = 0; i < extras.Count; i++)
            {
                string frames = hasCounts ? $" · 프레임 {counts[i + 1]} 개" : string.Empty;
                _sourceHeaders.Add($"원본 {i + 2} · {SpriteSheetBaker.DescribeSource(extras[i])}{frames}");
            }
        }

        #endregion
    }
}
