using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 시트 설정의 GIF·격자 이미지 목록 그리기와 끌어 놓기.
    internal sealed partial class SpriteSheetSettingsGui
    {
        #region Private Helpers - Image Sources

        //== GIF·이미지 원본 목록과 추가 버튼, 끌어다 놓는 칸. 추가해서 구웠으면 true.
        private bool DrawImageSources(SerializedObject serializedObject, SerializedProperty settings)
        {
            SerializedProperty images = settings.FindPropertyRelative("images");
            EditorGUILayout.Space(4f);
            if (_imagesHeaderCount != images.arraySize)
            {
                _imagesHeaderCount = images.arraySize;
                _imagesHeader = $"GIF · 격자 시트 ({images.arraySize})";
            }

            EditorGUILayout.LabelField(_imagesHeader, EditorStyles.boldLabel);
            while (_showGrid.Count < images.arraySize)
            {
                _showGrid.Add(false);
            }

            for (int i = 0; i < images.arraySize; i++)
            {
                if (DrawImageSource(serializedObject, images, i))
                {
                    //== 목록 구성이 바뀌었으므로 이번 그리기를 끝냅니다.
                    GUIUtility.ExitGUI();
                }
            }

            if (_validationError != null)
            {
                EditorGUILayout.HelpBox(_validationError, MessageType.Error);
            }

            bool baked = false;
            if (GUILayout.Button(AddImagesContent))
            {
                string absolute = EditorUtility.OpenFilePanelWithFilters("GIF·격자 시트 이미지", Application.dataPath, new[] { "GIF·이미지", "gif,png,jpg,jpeg,psd,tga", "모든 파일", "*" });
                if (!string.IsNullOrEmpty(absolute))
                {
                    serializedObject.ApplyModifiedProperties();
                    baked = AddAndBake(new List<string> { absolute }, out _);
                    serializedObject.Update();
                }

                GUIUtility.ExitGUI();
            }

            baked |= DrawDropZone(serializedObject);
            if (_addError != null)
            {
                EditorGUILayout.HelpBox(_addError, MessageType.Error);
            }

            EditorGUILayout.Space(4f);
            return baked;
        }

        //== 원본 하나. 순서·빼기 버튼을 누르면 true(목록 구성이 바뀜).
        private bool DrawImageSource(SerializedObject serializedObject, SerializedProperty images, int index)
        {
            SerializedProperty image = images.GetArrayElementAtIndex(index);
            SerializedProperty path = image.FindPropertyRelative("path");
            bool isGif = SpriteSheetBaker.IsGifPath(path.stringValue);
            ImageRow row = GetImageRow(index, path.stringValue, isGif);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(row.Header, EditorStyles.miniBoldLabel);
                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(index == 0))
                    {
                        if (GUILayout.Button(UpContent, EditorStyles.miniButtonLeft, GUILayout.Width(22f)))
                        {
                            images.MoveArrayElement(index, index - 1);
                            ApplySourceChange(serializedObject);
                            return true;
                        }
                    }

                    using (new EditorGUI.DisabledScope(index >= images.arraySize - 1))
                    {
                        if (GUILayout.Button(DownContent, EditorStyles.miniButtonMid, GUILayout.Width(22f)))
                        {
                            images.MoveArrayElement(index, index + 1);
                            ApplySourceChange(serializedObject);
                            return true;
                        }
                    }

                    if (GUILayout.Button(RemoveContent, EditorStyles.miniButtonRight, GUILayout.Width(22f)))
                    {
                        //== 이미 구운 원본이면 다음 굽기에서 그 애니메이션도 지워지므로 먼저 묻습니다.
                        string generatedName = image.FindPropertyRelative("generatedClipName").stringValue;
                        if (!string.IsNullOrEmpty(generatedName)
                            && !EditorUtility.DisplayDialog("GIF·이미지 빼기", $"'{Path.GetFileName(path.stringValue)}' 을 목록에서 뺍니다. 다시 구울 때 애니메이션 '{generatedName}' 도 함께 지워집니다.", "빼기", "취소"))
                        {
                            GUIUtility.ExitGUI();
                        }

                        images.DeleteArrayElementAtIndex(index);
                        ApplySourceChange(serializedObject);
                        return true;
                    }
                }

                EditorGUI.BeginChangeCheck();
                UnityEngine.Object current = row.Asset;
                UnityEngine.Object picked = EditorGUILayout.ObjectField(ImagePathLabel, current, typeof(Texture2D), false);
                if (EditorGUI.EndChangeCheck() && picked != null)
                {
                    path.stringValue = AssetDatabase.GetAssetPath(picked);
                    ApplySourceChange(serializedObject);
                    return true;
                }

                if (current == null)
                {
                    EditorGUILayout.HelpBox($"'{path.stringValue}' 을 찾을 수 없습니다. 옮기거나 이름을 바꿨다면 다시 넣어 주세요.", MessageType.Error);
                }

                EditorGUI.BeginChangeCheck();
                SerializedProperty clipName = image.FindPropertyRelative("clipName");
                EditorGUI.BeginChangeCheck();
                string newName = EditorGUILayout.DelayedTextField(ClipNameLabel, clipName.stringValue);
                if (EditorGUI.EndChangeCheck())
                {
                    clipName.stringValue = newName.Trim();
                }

                EditorGUILayout.PropertyField(image.FindPropertyRelative("loop"), LoopLabel);
                if (!isGif)
                {
                    EditorGUILayout.DelayedFloatField(image.FindPropertyRelative("fps"), FpsLabel);
                    _showGrid[index] = EditorGUILayout.Foldout(_showGrid[index], "격자 자르기", true);
                    if (_showGrid[index])
                    {
                        EditorGUI.indentLevel++;
                        DrawGridFields(image.FindPropertyRelative("grid"));
                        EditorGUI.indentLevel--;
                    }
                }

                if (EditorGUI.EndChangeCheck())
                {
                    serializedObject.ApplyModifiedProperties();
                    UpdateImageInfo(index);
                    ScheduleRefreshSignature();
                }

                if (index < _imageInfos.Count && _imageInfos[index] != null)
                {
                    EditorGUILayout.LabelField(_imageInfos[index], EditorStyles.wordWrappedMiniLabel);
                }

                //== 이미 구운 애니메이션의 이름을 바꾸면 다음 굽기에서 제자리에서 바꾸므로, 그 이름을 쓰는 곳을 미리 알립니다.
                string generated = image.FindPropertyRelative("generatedClipName").stringValue;
                string effective = clipName.stringValue.Length > 0 ? clipName.stringValue : Path.GetFileNameWithoutExtension(path.stringValue);
                if (!string.IsNullOrEmpty(generated) && generated != effective)
                {
                    EditorGUILayout.HelpBox($"다시 구우면 애니메이션 '{generated}' 의 이름이 '{effective}' 로 바뀝니다(이벤트, 기준점, 목록 위치는 그대로). 이 이름을 쓰는 씬 오브젝트의 자동 재생 애니메이션, 타임라인 블록, 코드도 고치세요.", MessageType.Warning);
                }
            }

            return false;
        }

        //== 줄의 머리 글자와 불러온 파일. 경로가 바뀌었을 때만 다시 만듭니다.
        private ImageRow GetImageRow(int index, string path, bool isGif)
        {
            while (_imageRows.Count <= index)
            {
                _imageRows.Add(new ImageRow());
            }

            ImageRow row = _imageRows[index];
            if (row.Header == null || !string.Equals(row.Path, path, StringComparison.Ordinal))
            {
                row.Path = path;
                row.Header = $"{(isGif ? "GIF" : "격자")} · {Path.GetFileName(path)}";
                row.Asset = AssetDatabase.LoadMainAssetAtPath(path);
            }

            return row;
        }

        private void ApplySourceChange(SerializedObject serializedObject)
        {
            serializedObject.ApplyModifiedProperties();
            Refresh();
        }

        //== GIF·이미지를 끌어다 놓는 칸. 프로젝트 안팎 파일 모두 받습니다. 놓아서 구웠으면 true.
        private bool DrawDropZone(SerializedObject serializedObject)
        {
            Rect zone = GUILayoutUtility.GetRect(DropZoneContent, SpriteEditorGui.HintLabel, GUILayout.Height(34f), GUILayout.ExpandWidth(true));
            GUI.Box(zone, GUIContent.none, EditorStyles.helpBox);
            GUI.Label(zone, DropZoneContent, SpriteEditorGui.HintLabel);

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

            bool usable = true;
            foreach (string path in paths)
            {
                usable &= SpriteSheetCreator.IsAddablePath(path) && (File.Exists(path) || File.Exists(FileUtil.GetPhysicalPath(path)));
            }

            DragAndDrop.visualMode = usable ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            bool baked = false;
            if (usable && current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                serializedObject.ApplyModifiedProperties();
                baked = AddAndBake(new List<string>(paths), out _);
                serializedObject.Update();
            }

            current.Use();
            return baked;
        }

        /// <summary>격자 설정 칸들을 그립니다.</summary>
        //== 숫자 칸은 입력을 마칠 때(Enter, 포커스 이동) 반영해 글자마다 다시 계산하지 않습니다.
        internal static void DrawGridFields(SerializedProperty grid)
        {
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("cellWidth"), GridCellWidthLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("cellHeight"), GridCellHeightLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("columns"), GridColumnsLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("rows"), GridRowsLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("offsetX"), GridOffsetXLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("offsetY"), GridOffsetYLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("spacingX"), GridSpacingXLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("spacingY"), GridSpacingYLabel);
            EditorGUILayout.PropertyField(grid.FindPropertyRelative("skipEmptyCells"), GridSkipEmptyLabel);
        }

        //== GIF 는 크기·프레임 수·길이, 격자는 칸 크기와 수를 미리 알려 줍니다.
        private void UpdateImageInfos()
        {
            _imageInfos.Clear();
            if (_sheet == null)
            {
                return;
            }

            foreach (SpriteSheetImageSource image in _sheet.BakeSettings.images)
            {
                _imageInfos.Add(DescribeImage(image));
            }
        }

        //== 한 원본의 설명 줄만 다시 만듭니다(그 원본의 칸을 고쳤을 때).
        private void UpdateImageInfo(int index)
        {
            List<SpriteSheetImageSource> images = _sheet != null ? _sheet.BakeSettings.images : null;
            if (images == null || index < 0 || index >= images.Count || _imageInfos.Count != images.Count)
            {
                UpdateImageInfos();
                return;
            }

            _imageInfos[index] = DescribeImage(images[index]);
        }

        /// <summary>GIF·격자 원본의 설명 줄. 만들기 패널도 씁니다.</summary>
        internal static string DescribeImage(SpriteSheetImageSource image)
        {
            if (image == null || string.IsNullOrEmpty(image.path))
            {
                return null;
            }

            if (image.IsGif)
            {
                SpriteGifInfo info = SpriteSheetCreator.GetGifInfo(image.path);
                if (info == null)
                {
                    return "GIF 를 읽을 수 없습니다.";
                }

                string clamped = info.ClampedFrames > 0 ? $" · 지연이 20 ms 보다 짧은 {info.ClampedFrames} 프레임은 브라우저처럼 100 ms 로 봅니다" : string.Empty;
                return $"{info.Width}x{info.Height}, {info.FrameCount} 프레임, 한 바퀴 {info.TotalMs} ms, 파일의 반복 표시: {(info.Loop ? "반복" : "한 번")}{clamped}";
            }

            if (!SpriteSheetCreator.TryGetImageSize(image.path, out int width, out int height))
            {
                return null;
            }

            return SpriteGridSlicer.TryGetLayout(width, height, image.grid ?? new SpriteSheetGridSettings(), out int cellWidth, out int cellHeight, out int columns, out int rows, out string error)
                ? $"이미지 {width}x{height} → 칸 {cellWidth}x{cellHeight}, {columns}열 x {rows}행 (왼쪽 위부터 순서대로)"
                : error;
        }

        #endregion
    }
}
