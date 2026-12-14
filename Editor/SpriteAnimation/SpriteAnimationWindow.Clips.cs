using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 오른쪽 패널. 애니메이션 목록, 고른 애니메이션의 설정과 칸 목록(끌어서 순서 바꾸기, 프레임 놓기)을 다룹니다.
    public sealed partial class SpriteAnimationWindow
    {
        #region Nested Types

        private sealed class ClipRowContent
        {
            public string Name;
            public int Count;
            public bool Loop;
            public bool IsInvalid;
            public GUIContent Content;
        }

        #endregion

        #region Fields

        private Vector2 _clipListScroll;
        private Vector2 _clipFrameScroll;
        private ReorderableList _clipFrameList;
        private int _clipFrameListClip = -1;

        //== 애니메이션 목록 줄을 눌러 끌기 시작했는지(Scene·Hierarchy 로 끌어 배치).
        private int _pressedClip = -1;
        private Vector2 _pressedClipPosition;

        //== 오른쪽 패널(BeginArea) 의 창 좌표 원점.
        private Vector2 _clipPanelOrigin;

        //== 애니메이션 목록 줄의 글자. 이름, 칸 수, 반복, 이름 오류가 바뀐 줄만 다시 만듭니다.
        private readonly List<ClipRowContent> _clipRowContents = new List<ClipRowContent>();

        #endregion

        #region Private Helpers - Clip Panel

        private void DrawClipPanel(Rect area)
        {
            _clipPanelOrigin = new Vector2(area.x + 6f, area.y + 2f);
            GUILayout.BeginArea(new Rect(area.x + 6f, area.y + 2f, area.width - 10f, area.height - 4f));

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("애니메이션", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("+", "빈 애니메이션 추가"), EditorStyles.miniButtonLeft, GUILayout.Width(24f)))
                {
                    AddClip("new", new List<string>());
                }

                using (new EditorGUI.DisabledScope(SelectedClip == null))
                {
                    if (GUILayout.Button(new GUIContent("복제", "고른 애니메이션 복제"), EditorStyles.miniButtonMid, GUILayout.Width(40f)))
                    {
                        DuplicateSelectedClip();
                    }

                    if (GUILayout.Button(new GUIContent("-", "고른 애니메이션 삭제"), EditorStyles.miniButtonRight, GUILayout.Width(24f)))
                    {
                        DeleteSelectedClip();
                    }
                }
            }

            DrawClipList();
            EditorGUILayout.Space(4f);

            SerializedProperty clipProperty = SelectedClipProperty;
            if (clipProperty != null)
            {
                if (!IsSelectedClipValid)
                {
                    EditorGUILayout.HelpBox("이름이 비었거나 다른 애니메이션과 겹쳐 미리보기와 재생이 되지 않습니다. 이름을 고치세요.", MessageType.Warning);
                }

                SpriteTimelineAsset owner = SelectedClip != null ? FindTimelineOwner(SelectedClip.name, true) : null;
                if (owner != null)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.HelpBox($"타임라인 '{owner.name}' 이 구워 만든 애니메이션입니다. 여기서 고친 내용은 타임라인을 다시 구우면 덮어써집니다.", MessageType.Info);
                        if (GUILayout.Button(new GUIContent("열기", "타임라인 창에서 엽니다."), GUILayout.Width(40f), GUILayout.Height(38f)))
                        {
                            SpriteTimelineWindow.Open(owner);
                            GUIUtility.ExitGUI();
                        }
                    }
                }

                DrawClipSettings(clipProperty);
                DrawPlacementButtons();
                EditorGUILayout.Space(4f);
                DrawClipFrames(clipProperty);
            }
            else
            {
                EditorGUILayout.HelpBox("가운데에서 프레임을 골라 \"새 애니메이션\" 을 누르세요.", MessageType.Info);
                DrawPlacementButtons();
            }

            GUILayout.EndArea();
        }

        private void DrawClipList()
        {
            _clipListScroll = EditorGUILayout.BeginScrollView(_clipListScroll, GUILayout.Height(120f));
            for (int i = 0; i < _sheet.Clips.Count; i++)
            {
                SpriteClip clip = _sheet.Clips[i];

                //== 같은 이름이 앞에 있거나 이름이 비면 빨간색으로 보여 줍니다.
                bool isInvalid = clip == null || string.IsNullOrEmpty(clip.name) || _sheet.FindClip(clip.name) != clip;
                GUIContent content = GetClipRowContent(i, clip, isInvalid);
                Rect row = GUILayoutUtility.GetRect(content, EditorStyles.label, GUILayout.ExpandWidth(true));
                if (i == _selectedClip)
                {
                    EditorGUI.DrawRect(row, new Color(0.24f, 0.48f, 0.9f, 0.3f));
                }

                Color previous = GUI.color;
                if (isInvalid)
                {
                    GUI.color = new Color(1f, 0.55f, 0.55f);
                }

                GUI.Label(row, content, i == _selectedClip ? EditorStyles.boldLabel : EditorStyles.label);
                GUI.color = previous;
                HandleClipRowInput(row, i, clip);
            }

            EditorGUILayout.EndScrollView();
        }

        //== 줄 글자. 이름(같은 문자열 참조), 칸 수, 반복, 이름 오류가 그대로면 지난 것을 씁니다.
        private GUIContent GetClipRowContent(int index, SpriteClip clip, bool isInvalid)
        {
            while (_clipRowContents.Count <= index)
            {
                _clipRowContents.Add(new ClipRowContent());
            }

            ClipRowContent cached = _clipRowContents[index];
            string name = clip?.name;
            int count = clip?.frames?.Count ?? 0;
            bool loop = clip != null && clip.loop;
            if (cached.Content == null || !string.Equals(cached.Name, name, StringComparison.Ordinal) || cached.Count != count || cached.Loop != loop || cached.IsInvalid != isInvalid)
            {
                string label = $"{(string.IsNullOrEmpty(name) ? "(이름 없음)" : name)}   {count} 칸{(loop ? " · 반복" : string.Empty)}";
                cached.Name = name;
                cached.Count = count;
                cached.Loop = loop;
                cached.IsInvalid = isInvalid;
                cached.Content = new GUIContent(label, isInvalid ? "이름이 비었거나 다른 애니메이션과 겹칩니다. 이 이름으로는 재생되지 않습니다." : "Scene·Hierarchy 로 끌면 이 애니메이션을 재생하는 캐릭터를 만듭니다.");
            }

            return cached.Content;
        }

        //== 누르면 고르고, 누른 채 끌면 시트와 이 애니메이션을 Scene·Hierarchy 로 끌어 배치하게 합니다.
        private void HandleClipRowInput(Rect row, int index, SpriteClip clip)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type == EventType.MouseDown && current.button == 0 && row.Contains(current.mousePosition))
            {
                ClearFocus();

                //== 애니메이션을 고르면 프레임 보기에서 애니메이션 보기로 돌아갑니다.
                ExitFrameView();
                _selectedClip = index;
                _selectedClipFrame = -1;
                _clipFrameList = null;
                _previewLoop = clip == null || clip.loop;
                RestartPreview();
                _pressedClip = index;
                _pressedClipPosition = current.mousePosition;
                current.Use();

                //== 고른 애니메이션이 바뀌어 오른쪽 패널의 칸 구성이 바뀌므로 이번 그리기를 끝냅니다(끌기 시작 상태는 남김).
                GUIUtility.ExitGUI();
            }
            else if (current.type == EventType.MouseDrag && _pressedClip == index && (current.mousePosition - _pressedClipPosition).sqrMagnitude > 25f)
            {
                _pressedClip = -1;
                if (clip != null && !string.IsNullOrEmpty(clip.name))
                {
                    SpriteSceneCreator.StartDrag(_sheet, clip.name);
                }

                current.Use();
            }
            else if (current.type == EventType.MouseUp)
            {
                _pressedClip = -1;
            }
        }

        //== 씬·UI 배치와 타임라인 버튼. 고른 애니메이션을 처음 재생할 애니메이션으로 씁니다.
        private void DrawPlacementButtons()
        {
            string clipName = IsSelectedClipValid ? SelectedClip.name : null;
            Transform selected = Selection.activeTransform;
            bool isUnderCanvas = SpriteSceneCreator.IsUnderCanvas(selected);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("씬에 배치", "이 시트와 애니메이션을 재생하는 SpriteSheetAnimator 오브젝트를 Scene 뷰 가운데에 만듭니다. 다른 오브젝트 아래에 두려면 애니메이션을 Hierarchy 로 끌어다 놓으세요."), EditorStyles.miniButtonLeft))
                {
                    if (SpriteSceneCreator.CreateInScene(_sheet, clipName, null) != null)
                    {
                        ShowNotification(new GUIContent("씬에 만들었습니다 — Play 모드에서 재생됩니다"));
                    }

                    GUIUtility.ExitGUI();
                }

                using (new EditorGUI.DisabledScope(!isUnderCanvas || !SpriteSceneCreator.IsGraphicAvailable))
                {
                    string tooltip = !SpriteSceneCreator.IsGraphicAvailable
                        ? "uGUI(com.unity.ugui) 가 있어야 합니다."
                        : (isUnderCanvas ? "고른 UI 오브젝트 아래에 SpriteSheetGraphic 을 만듭니다." : "Hierarchy 에서 Canvas 아래 오브젝트를 고르면 켜집니다.");
                    if (GUILayout.Button(new GUIContent("UI 에 배치", tooltip), EditorStyles.miniButtonMid))
                    {
                        if (SpriteSceneCreator.CreateInCanvas(_sheet, clipName, selected) != null)
                        {
                            ShowNotification(new GUIContent("UI 에 만들었습니다 — Play 모드에서 재생됩니다"));
                        }

                        GUIUtility.ExitGUI();
                    }
                }

                bool hasTimeline = _timelineOwners.Count > 0;
                if (GUILayout.Button(new GUIContent(hasTimeline ? "타임라인 열기" : "이 시트로 타임라인 만들기", hasTimeline ? "이 시트의 타임라인 에셋을 엽니다." : "고른 애니메이션을 바닥 레이어에 깐 타임라인을 만들어 엽니다(이름: 애니메이션_mix)."), EditorStyles.miniButtonRight))
                {
                    SpriteTimelineWindow.OpenForSheet(_sheet, clipName);
                    GUIUtility.ExitGUI();
                }
            }
        }

        private void DrawClipSettings(SerializedProperty clipProperty)
        {
            SerializedProperty nameProperty = clipProperty.FindPropertyRelative("name");
            EditorGUI.BeginChangeCheck();
            string newName = EditorGUILayout.DelayedTextField("이름", nameProperty.stringValue);
            if (EditorGUI.EndChangeCheck())
            {
                newName = newName.Trim();
                List<string> others = SpriteEditorGui.GetClipNames(_sheet);
                others.Remove(nameProperty.stringValue);
                if (newName.Length == 0)
                {
                    ShowNotification(new GUIContent("이름을 비울 수 없습니다."));
                }
                else if (others.Contains(newName))
                {
                    ShowNotification(new GUIContent($"'{newName}' 은 이미 있습니다."));
                }
                else
                {
                    nameProperty.stringValue = newName;
                }
            }

            EditorGUILayout.PropertyField(clipProperty.FindPropertyRelative("fps"), new GUIContent("FPS", $"0 이하면 시트 기본값 {_sheet.DefaultFps} 을 씁니다."));
            using (new EditorGUILayout.HorizontalScope())
            {
                SerializedProperty loop = clipProperty.FindPropertyRelative("loop");
                SerializedProperty pingPong = clipProperty.FindPropertyRelative("pingPong");
                EditorGUILayout.PropertyField(loop, new GUIContent("반복", "미리보기와 자동 재생에서 반복합니다."), GUILayout.Width(110f));
                EditorGUILayout.PropertyField(pingPong, new GUIContent("왕복", "끝까지 간 뒤 거꾸로 돌아옵니다."), GUILayout.Width(110f));
                GUILayout.FlexibleSpace();
                if (IsSelectedClipValid)
                {
                    GUILayout.Label($"{_sheet.GetClipDuration(SelectedClip.name):0.###} 초", EditorStyles.miniLabel);
                }
            }
        }

        private void DrawClipFrames(SerializedProperty clipProperty)
        {
            SerializedProperty frames = clipProperty.FindPropertyRelative("frames");
            if (_clipFrameList == null || _clipFrameListClip != _selectedClip || _clipFrameList.serializedProperty.serializedObject != _serialized)
            {
                BuildClipFrameList(frames);
            }
            else
            {
                _clipFrameList.serializedProperty = frames;
            }

            _clipFrameList.index = _selectedClipFrame;
            _clipFrameScroll = EditorGUILayout.BeginScrollView(_clipFrameScroll);
            _clipFrameList.DoLayoutList();
            EditorGUILayout.EndScrollView();

            //== 프레임 격자에서 끌어온 프레임을 놓으면 끝에 추가합니다.
            Rect dropArea = GUILayoutUtility.GetLastRect();
            HandleFrameDrop(dropArea);

            //== 방향키 초점 판단에 쓰도록 칸 목록 위치를 창 좌표로 남깁니다(Layout 이벤트의 위치는 쓰지 않음).
            if (UnityEngine.Event.current.type == EventType.Repaint)
            {
                //== 보이는 높이가 바뀌면 화면 밖 줄 판단이 이번 그리기와 달라지므로 한 번 더 그립니다.
                bool isHeightChanged = !Mathf.Approximately(_lastStepListArea.height, dropArea.height);
                _lastStepListArea = new Rect(dropArea.position + _clipPanelOrigin, dropArea.size);
                if (isHeightChanged)
                {
                    Repaint();
                }
            }
        }

        private void BuildClipFrameList(SerializedProperty frames)
        {
            _clipFrameListClip = _selectedClip;
            _clipFrameList = new ReorderableList(_serialized, frames, true, true, true, true)
            {
                elementHeight = 40f,
                drawHeaderCallback = rect => GUI.Label(rect, "칸 (끌어서 순서 변경, 프레임을 여기로 끌어다 놓기)", EditorStyles.miniLabel),
                drawElementCallback = DrawClipFrameElement,
                onChangedCallback = list => _isListChanged = true,
                onSelectCallback = list =>
                {
                    ClearFocus();
                    ExitFrameView();
                    _selectedClipFrame = list.index;
                    SeekPreviewToClipFrame(list.index);
                },
                onReorderCallbackWithDetails = (list, oldIndex, newIndex) => _selectedClipFrame = newIndex,
                onAddCallback = list =>
                {
                    //== 격자에서 고른 프레임이 있으면 그것을, 없으면 마지막 칸의 프레임을 하나 더 붙입니다.
                    List<string> names = GetSelectedFrameNames();
                    if (names.Count == 0)
                    {
                        if (_sheet.Frames.Count == 0)
                        {
                            ShowNotification(new GUIContent("시트에 프레임이 없습니다. 먼저 구우세요."));
                            return;
                        }

                        SpriteClip clip = SelectedClip;
                        string last = clip != null && clip.frames.Count > 0 ? clip.frames[clip.frames.Count - 1].frame : (_sheet.Frames.Count > 0 ? _sheet.Frames[0].name : string.Empty);
                        names.Add(last);
                    }

                    AppendFramesToClip(names);
                },
                onRemoveCallback = list =>
                {
                    ReorderableList.defaultBehaviours.DoRemoveButton(list);
                    _selectedClipFrame = Mathf.Min(list.index, list.serializedProperty.arraySize - 1);
                },
            };
        }

        //== 칸 목록 스크롤 밖의 줄은 그림·이름 글자·이벤트 줄을 만들지 않습니다. 버튼과 길이 칸은 남겨, 스크롤해도 입력 중인 칸의 컨트롤 ID 가 다른 줄로 옮겨 가지 않게 합니다.
        private void DrawClipFrameElement(Rect rect, int index, bool isActive, bool isFocused)
        {
            SerializedProperty element = _clipFrameList.serializedProperty.GetArrayElementAtIndex(index);
            SerializedProperty frameName = element.FindPropertyRelative("frame");
            SerializedProperty duration = element.FindPropertyRelative("duration");
            float viewHeight = _lastStepListArea.height;
            bool isVisible = viewHeight <= 0f || (rect.yMax >= _clipFrameScroll.y && rect.y <= _clipFrameScroll.y + viewHeight);

            Rect thumb = new Rect(rect.x, rect.y + 3f, 34f, 34f);
            float line = EditorGUIUtility.singleLineHeight;
            Rect nameRect = new Rect(thumb.xMax + 6f, rect.y + 2f, rect.width - thumb.width - 100f, line);
            int sheetFrame = 0;
            GUIContent nameContent = GUIContent.none;
            if (isVisible)
            {
                SpriteEditorGui.DrawChecker(thumb);
                sheetFrame = _sheet.FindFrameIndex(frameName.stringValue);
                SpriteEditorGui.DrawSpriteFit(thumb, _sheet.GetFrame(sheetFrame)?.sprite);
                nameContent = new GUIContent($"{index}. {frameName.stringValue}", sheetFrame < 0 ? "시트에 없는 프레임입니다. 이 칸은 비어 보입니다." : "눌러서 프레임 바꾸기");
            }

            Color previous = GUI.color;
            if (sheetFrame < 0)
            {
                GUI.color = new Color(1f, 0.55f, 0.55f);
            }

            if (GUI.Button(nameRect, nameContent, EditorStyles.popup))
            {
                ShowFramePicker(frameName);
            }

            GUI.color = previous;

            Rect durationRect = new Rect(nameRect.xMax + 4f, rect.y + 2f, 88f, line);
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 34f;
            EditorGUI.BeginChangeCheck();
            float value = EditorGUI.FloatField(durationRect, new GUIContent("길이", "이 칸의 길이(프레임 단위). 2 면 두 프레임 동안 멈춥니다. 0 이하는 1 로 봅니다."), duration.floatValue);
            if (EditorGUI.EndChangeCheck())
            {
                duration.floatValue = value > 0f && !float.IsInfinity(value) ? value : 1f;
            }
            EditorGUIUtility.labelWidth = labelWidth;

            SerializedProperty events = isVisible ? element.FindPropertyRelative("events") : null;
            if (events != null && events.arraySize > 0)
            {
                List<string> names = new List<string>();
                for (int i = 0; i < events.arraySize; i++)
                {
                    names.Add(events.GetArrayElementAtIndex(i).FindPropertyRelative("name").stringValue);
                }

                GUI.Label(new Rect(nameRect.x, rect.y + line + 4f, rect.width - thumb.width - 6f, line), "⚑ " + string.Join(", ", names), EditorStyles.miniLabel);
            }
        }

        private void ShowFramePicker(SerializedProperty frameName)
        {
            string path = frameName.propertyPath;
            GenericMenu menu = new GenericMenu();
            foreach (SpriteFrame frame in _sheet.Frames)
            {
                if (frame == null || string.IsNullOrEmpty(frame.name))
                {
                    continue;
                }

                string value = frame.name;
                menu.AddItem(new GUIContent(value.Replace('/', '∕')), value == frameName.stringValue, () =>
                {
                    _serialized.Update();
                    _serialized.FindProperty(path).stringValue = value;
                    if (_serialized.ApplyModifiedProperties())
                    {
                        OnSheetEdited();
                    }
                });
            }

            menu.ShowAsContext();
        }

        private void HandleFrameDrop(Rect dropArea)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (!dropArea.Contains(current.mousePosition) || !(DragAndDrop.GetGenericData(DragKey) is List<string> names))
            {
                return;
            }

            if (current.type == EventType.DragUpdated)
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                current.Use();
            }
            else if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                AppendFramesToClip(names);
                current.Use();
            }
        }

        #endregion

        #region Private Helpers - Clip Edits

        private void CreateClipFromSelection()
        {
            List<string> names = GetSelectedFrameNames();
            string name = SpriteEditorGui.MakeUnique(SpriteEditorGui.SuggestClipName(names), SpriteEditorGui.GetClipNames(_sheet));
            AddClip(name, names);
        }

        private void AddClip(string name, List<string> frameNames)
        {
            ClearFocus();
            name = SpriteEditorGui.MakeUnique(name, SpriteEditorGui.GetClipNames(_sheet));
            SerializedProperty clips = _serialized.FindProperty("_clips");
            int index = clips.arraySize;
            clips.InsertArrayElementAtIndex(index);

            //== 새 요소는 마지막 요소를 복사해 만들어지므로 값을 모두 직접 정합니다.
            SerializedProperty clip = clips.GetArrayElementAtIndex(index);
            clip.FindPropertyRelative("name").stringValue = name;
            clip.FindPropertyRelative("fps").floatValue = 0f;
            clip.FindPropertyRelative("loop").boolValue = true;
            clip.FindPropertyRelative("pingPong").boolValue = false;
            SerializedProperty frames = clip.FindPropertyRelative("frames");
            frames.ClearArray();
            for (int i = 0; i < frameNames.Count; i++)
            {
                frames.InsertArrayElementAtIndex(i);
                InitClipFrame(frames.GetArrayElementAtIndex(i), frameNames[i]);
            }

            _serialized.ApplyModifiedProperties();
            _selectedClip = index;
            _selectedClipFrame = -1;
            _clipFrameList = null;
            _previewLoop = true;
            _sheet.MarkDirty();
            RestartPreview();
        }

        private void AppendFramesToClip(List<string> frameNames)
        {
            SerializedProperty clip = SelectedClipProperty;
            if (clip == null || frameNames.Count == 0)
            {
                return;
            }

            SerializedProperty frames = clip.FindPropertyRelative("frames");
            foreach (string frameName in frameNames)
            {
                int index = frames.arraySize;
                frames.InsertArrayElementAtIndex(index);
                InitClipFrame(frames.GetArrayElementAtIndex(index), frameName);
            }

            _serialized.ApplyModifiedProperties();
            _selectedClipFrame = frames.arraySize - 1;
            OnSheetEdited();
        }

        private static void InitClipFrame(SerializedProperty element, string frameName)
        {
            element.FindPropertyRelative("frame").stringValue = frameName;
            element.FindPropertyRelative("duration").floatValue = 1f;
            element.FindPropertyRelative("events").ClearArray();
        }

        private void DuplicateSelectedClip()
        {
            ClearFocus();
            SerializedProperty clips = _serialized.FindProperty("_clips");
            string name = SpriteEditorGui.MakeUnique(SelectedClip.name + "_copy", SpriteEditorGui.GetClipNames(_sheet));
            clips.InsertArrayElementAtIndex(_selectedClip);

            //== 복제본은 바로 뒤에 들어가며 내용이 같으므로 이름만 바꿉니다.
            int index = _selectedClip + 1;
            clips.GetArrayElementAtIndex(index).FindPropertyRelative("name").stringValue = name;
            _serialized.ApplyModifiedProperties();
            _selectedClip = index;
            _clipFrameList = null;
            _sheet.MarkDirty();
            RestartPreview();
        }

        private void DeleteSelectedClip()
        {
            ClearFocus();
            if (!EditorUtility.DisplayDialog("애니메이션 삭제", $"'{SelectedClip.name}' 을 지울까요? Undo 로 되돌릴 수 있습니다.", "삭제", "취소"))
            {
                GUIUtility.ExitGUI();
                return;
            }

            SerializedProperty clips = _serialized.FindProperty("_clips");
            clips.DeleteArrayElementAtIndex(_selectedClip);
            _serialized.ApplyModifiedProperties();
            _selectedClip = Mathf.Min(_selectedClip, clips.arraySize - 1);
            _selectedClipFrame = -1;
            _clipFrameList = null;
            _sheet.MarkDirty();
            RestartPreview();
            GUIUtility.ExitGUI();
        }

        #endregion
    }
}
