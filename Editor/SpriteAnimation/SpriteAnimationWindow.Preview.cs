using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 아래 영역. 왼쪽은 미리보기(피벗 고정, 기준점 표시와 찍기), 가운데는 재생 위치 막대와 칸 이벤트, 오른쪽은 보이는 프레임의 기준점 목록입니다.
    //== 재생 위치 막대는 Sprite Timeline 창(레이어 합성)과 헷갈리지 않도록 "타임라인" 이라 부르지 않습니다.
    public sealed partial class SpriteAnimationWindow
    {
        #region Constants

        private const float PreviewWidth = 240f;
        private const int MaxRecentEvents = 6;

        #endregion

        #region Fields

        private SpriteAnimationState _previewState;
        private bool _isPlaying;
        private bool _previewLoop = true;
        private float _previewSpeed = 1f;
        private double _lastUpdateTime;
        private readonly List<string> _recentEvents = new List<string>();
        private int _selectedSocket = -1;
        private bool _isPlacingSocket;
        private Vector2 _eventScroll;
        private Vector2 _socketScroll;
        private float _previewEndTime;
        private int _lastRepaintVersion = -1;
        private double _lastRepaintTime;
        private int _lastSocketFrame = -1;

        //== 미리보기 배율 계산에 쓰는 애니메이션 전체의 피벗 기준 범위(왼쪽, 오른쪽, 위, 아래). 애니메이션이 바뀌거나 편집이 있을 때만 다시 계산합니다.
        private CompiledClip _layoutClip;
        private Vector4 _layoutExtent;
        private bool _hasLayoutExtent;
        private bool _isLayoutDirty = true;

        #endregion

        #region Private Helpers - Bottom

        private void DrawBottom(Rect area)
        {
            Rect previewRect = new Rect(area.x + 6f, area.y + 6f, PreviewWidth, area.height - 12f);
            Rect socketRect = new Rect(area.xMax - 230f, area.y + 6f, 224f, area.height - 12f);
            Rect timelineRect = new Rect(previewRect.xMax + 8f, area.y + 6f, socketRect.x - previewRect.xMax - 16f, area.height - 12f);

            DrawPreview(previewRect);
            DrawTimelineAndEvents(timelineRect);
            DrawSockets(socketRect);
        }

        #endregion

        #region Private Helpers - Preview

        private void DrawPreview(Rect area)
        {
            Rect controls = new Rect(area.x, area.y, area.width, EditorGUIUtility.singleLineHeight);
            float x = controls.x;
            using (new EditorGUI.DisabledScope(SelectedClip == null))
            {
                if (GUI.Button(new Rect(x, controls.y, 44f, controls.height), _isPlaying ? "정지" : "재생", EditorStyles.miniButton))
                {
                    TogglePlay();
                }
            }

            x += 48f;
            EditorGUI.BeginChangeCheck();
            _previewLoop = GUI.Toggle(new Rect(x, controls.y, 52f, controls.height), _previewLoop, "반복", EditorStyles.miniButton);
            if (EditorGUI.EndChangeCheck())
            {
                RestartPreview(keepTime: true);
            }

            x += 56f;
            GUI.Label(new Rect(x, controls.y, 30f, controls.height), "속도", EditorStyles.miniLabel);
            _previewSpeed = GUI.HorizontalSlider(new Rect(x + 30f, controls.y + 4f, controls.xMax - x - 64f, controls.height), _previewSpeed, 0.1f, 3f);
            GUI.Label(new Rect(controls.xMax - 32f, controls.y, 32f, controls.height), $"x{_previewSpeed:0.#}", EditorStyles.miniLabel);

            Rect view = new Rect(area.x, controls.yMax + 4f, area.width, area.height - controls.height - 4f - 40f);
            SpriteEditorGui.DrawChecker(view);
            DrawPreviewFrame(view);

            Rect eventsRect = new Rect(area.x, view.yMax + 2f, area.width, 38f);
            if (IsFrameViewActive)
            {
                DrawFrameViewInfo(eventsRect);
            }
            else
            {
                GUI.Label(eventsRect, _recentEvents.Count > 0 ? "이벤트: " + string.Join(", ", _recentEvents) : "재생 중 발생한 이벤트가 여기에 보입니다.", EditorStyles.wordWrappedMiniLabel);
            }
        }

        //== 지금 애니메이션의 모든 프레임이 들어가는 범위로 배율을 정하고, 피벗을 한 점에 고정해 그립니다. 잘라 낸 시트에서도 흔들림 없이 보입니다.
        private void DrawPreviewFrame(Rect view)
        {
            //== 프레임 보기면 고른 프레임을 시트 전체 기준 배율로, 아니면 애니메이션의 지금 프레임을 그 애니메이션 기준 배율로 그립니다.
            bool isFrameView = IsFrameViewActive;
            SpriteFrame frame = isFrameView ? _sheet.GetFrame(PreviewFrameIndex) : _previewState?.GetFrame(0);
            Sprite sprite = isFrameView ? frame?.sprite : _previewState?.GetSprite(0);
            Vector2 origin;
            float scale;
            if (!(isFrameView ? TryGetFrameViewLayout(view, out origin, out scale) : TryGetPreviewLayout(view, out origin, out scale)))
            {
                return;
            }

            if (sprite != null)
            {
                Rect rect = sprite.rect;
                Vector2 pivot = sprite.pivot;
                Rect drawRect = new Rect(origin.x - pivot.x * scale, origin.y - (rect.height - pivot.y) * scale, rect.width * scale, rect.height * scale);
                SpriteEditorGui.DrawSpriteRect(drawRect, sprite);
            }

            //== 피벗 십자.
            Color pivotColor = new Color(1f, 1f, 1f, 0.6f);
            EditorGUI.DrawRect(new Rect(origin.x - 6f, origin.y, 13f, 1f), pivotColor);
            EditorGUI.DrawRect(new Rect(origin.x, origin.y - 6f, 1f, 13f), pivotColor);

            if (frame?.sockets != null)
            {
                for (int i = 0; i < frame.sockets.Count; i++)
                {
                    SpriteSocket socket = frame.sockets[i];
                    if (socket == null)
                    {
                        continue;
                    }

                    Vector2 point = origin + new Vector2(socket.position.x, -socket.position.y) * scale;
                    Color color = i == _selectedSocket ? new Color(1f, 0.8f, 0.2f) : new Color(0.3f, 0.9f, 1f);
                    EditorGUI.DrawRect(new Rect(point.x - 3f, point.y - 3f, 7f, 7f), color);
                    GUI.Label(new Rect(point.x + 5f, point.y - 8f, 100f, 16f), socket.name, EditorStyles.miniLabel);
                }
            }

            HandleSocketPlacement(view, origin, scale);
        }

        private bool TryGetPreviewLayout(Rect view, out Vector2 origin, out float scale)
        {
            origin = view.center;
            scale = 1f;
            CompiledClip clip = IsSelectedClipValid ? _sheet.GetCompiled(SelectedClip.name) : null;

            //== 피벗 기준 좌우상하로 가장 멀리 뻗는 거리(픽셀)를 구합니다. 같은 애니메이션이고 편집이 없었으면 지난 값을 씁니다.
            if (_isLayoutDirty || !ReferenceEquals(clip, _layoutClip))
            {
                _isLayoutDirty = false;
                _layoutClip = clip;
                _hasLayoutExtent = ComputeClipExtent(clip, out _layoutExtent);
            }

            float left = _layoutExtent.x;
            float right = _layoutExtent.y;
            float top = _layoutExtent.z;
            float bottom = _layoutExtent.w;
            bool any = _hasLayoutExtent;

            if (!any)
            {
                Sprite single = _previewState?.GetSprite(0);
                if (single == null)
                {
                    return false;
                }

                left = single.pivot.x;
                right = single.rect.width - single.pivot.x;
                bottom = single.pivot.y;
                top = single.rect.height - single.pivot.y;
            }

            const float margin = 12f;
            scale = Mathf.Min((view.width - margin * 2f) / (left + right), (view.height - margin * 2f) / (top + bottom));

            //== 남는 방향은 가운데로 맞춥니다.
            float extraX = view.width - margin * 2f - (left + right) * scale;
            float extraY = view.height - margin * 2f - (top + bottom) * scale;
            origin = new Vector2(view.x + margin + extraX * 0.5f + left * scale, view.y + margin + extraY * 0.5f + top * scale);
            return true;
        }

        //== 애니메이션의 모든 칸 스프라이트가 피벗에서 좌우상하로 가장 멀리 뻗는 거리. 스프라이트가 하나도 없으면 false.
        private bool ComputeClipExtent(CompiledClip clip, out Vector4 extent)
        {
            float left = 1f;
            float right = 1f;
            float top = 1f;
            float bottom = 1f;
            bool any = false;
            int count = clip != null ? clip.StepCount : 0;
            for (int step = 0; step < count; step++)
            {
                Sprite sprite = _sheet.GetFrame(clip.GetSheetFrame(step))?.sprite;
                if (sprite == null)
                {
                    continue;
                }

                any = true;
                left = Mathf.Max(left, sprite.pivot.x);
                right = Mathf.Max(right, sprite.rect.width - sprite.pivot.x);
                bottom = Mathf.Max(bottom, sprite.pivot.y);
                top = Mathf.Max(top, sprite.rect.height - sprite.pivot.y);
            }

            extent = new Vector4(left, right, top, bottom);
            return any;
        }

        //== 기준점 찍기를 켠 상태에서 미리보기를 클릭하면 고른 기준점을 그 위치(피벗에서 떨어진 픽셀)로 옮깁니다.
        private void HandleSocketPlacement(Rect view, Vector2 origin, float scale)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            //== 선택 범위 재생 중에는 보이는 프레임이 계속 바뀌므로 찍지 않습니다.
            if (!_isPlacingSocket || _isPlaying || (_isRangePlaying && IsFrameViewActive) || current.type != EventType.MouseDown || current.button != 0 || !view.Contains(current.mousePosition))
            {
                return;
            }

            SerializedProperty socket = GetSocketProperty(_selectedSocket);
            if (socket == null)
            {
                return;
            }

            Vector2 offset = (current.mousePosition - origin) / scale;
            socket.FindPropertyRelative("position").vector2Value = new Vector2(Mathf.Round(offset.x), Mathf.Round(-offset.y));
            current.Use();
        }

        #endregion

        #region Private Helpers - Timeline

        private void DrawTimelineAndEvents(Rect area)
        {
            SpriteClip clip = SelectedClip;
            CompiledClip compiled = IsSelectedClipValid ? _sheet.GetCompiled(clip.name) : null;
            Rect bar = new Rect(area.x, area.y, area.width, 34f);
            EditorGUI.DrawRect(bar, EditorGUIUtility.isProSkin ? new Color(0.15f, 0.15f, 0.15f) : new Color(0.7f, 0.7f, 0.7f));

            if (compiled == null || compiled.Duration <= 0d)
            {
                string hint = clip != null && !IsSelectedClipValid ? "애니메이션 이름이 비었거나 겹칩니다." : "애니메이션을 고르고 칸을 추가하세요.";
                GUI.Label(new Rect(bar.x + 6f, bar.y + 8f, bar.width, 18f), hint, EditorStyles.miniLabel);
                return;
            }

            double duration = compiled.Duration;
            for (int step = 0; step < compiled.StepCount; step++)
            {
                double start = compiled.GetStart(step);
                double end = step + 1 < compiled.StepCount ? compiled.GetStart(step + 1) : duration;
                Rect cell = new Rect(bar.x + (float)(start / duration) * bar.width, bar.y, Mathf.Max(1f, (float)((end - start) / duration) * bar.width), bar.height);
                int clipFrame = compiled.GetClipFrame(step);
                bool isSelected = clipFrame == _selectedClipFrame;
                bool isBackward = step >= clip.frames.Count;
                Color fill = isSelected ? new Color(0.24f, 0.48f, 0.9f, 0.8f) : (isBackward ? new Color(0.4f, 0.4f, 0.4f, 0.5f) : new Color(0.45f, 0.45f, 0.45f, 0.8f));
                EditorGUI.DrawRect(new Rect(cell.x + 1f, cell.y + 1f, cell.width - 2f, cell.height - 2f), fill);
                GUI.Label(cell, clipFrame.ToString(), SpriteEditorGui.CenteredMiniLabel);

                if (compiled.GetEvents(step) != null)
                {
                    EditorGUI.DrawRect(new Rect(cell.x + 1f, cell.yMax - 6f, 5f, 5f), new Color(1f, 0.75f, 0.2f));
                }
            }

            //== 재생 위치.
            //== 반복이 아닌 재생이 끝나면 마지막 프레임에 멈춰 있으므로 재생 위치도 끝에 둡니다.
            float time = PreviewTime;
            bool isFinished = _previewState != null && !_previewState.IsPlaying(0);
            float phase = isFinished ? (float)duration : (_previewLoop ? (float)(time - System.Math.Floor(time / duration) * duration) : Mathf.Min(time, (float)duration));
            float headX = bar.x + Mathf.Min(phase / (float)duration, 1f) * bar.width - (isFinished ? 2f : 0f);
            EditorGUI.DrawRect(new Rect(headX, bar.y - 2f, 2f, bar.height + 4f), Color.red);

            HandleTimelineInput(bar, compiled);

            Rect eventArea = new Rect(area.x, bar.yMax + 6f, area.width, area.height - bar.height - 6f);
            DrawClipFrameEvents(eventArea);
        }

        //== 재생 위치 막대를 클릭하거나 끌면 그 지점으로 옮기고 그 칸을 고릅니다.
        private void HandleTimelineInput(Rect bar, CompiledClip compiled)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if ((current.type != EventType.MouseDown && current.type != EventType.MouseDrag) || current.button != 0 || !bar.Contains(current.mousePosition))
            {
                return;
            }

            ClearFocus();
            _isPlaying = false;

            //== 끝을 클릭해도 반복 재생에서 0 지점으로 넘어가지 않게 끝 직전으로 맞춥니다.
            double time = System.Math.Min(Mathf.Clamp01((current.mousePosition.x - bar.x) / bar.width) * compiled.Duration, compiled.Duration - 1e-6);
            int step = compiled.FindStep(time);
            _selectedClipFrame = compiled.GetClipFrame(step);
            EnsurePreviewPlaying();
            _previewState.SetTime(0, (float)time);
            current.Use();
            Repaint();
        }

        private void DrawClipFrameEvents(Rect area)
        {
            GUILayout.BeginArea(area);
            SerializedProperty clip = SelectedClipProperty;
            SerializedProperty frames = clip?.FindPropertyRelative("frames");
            if (frames == null || _selectedClipFrame < 0 || _selectedClipFrame >= frames.arraySize)
            {
                GUILayout.Label("재생 위치 막대나 칸 목록에서 칸을 고르면 그 칸의 이벤트를 편집합니다.", EditorStyles.wordWrappedMiniLabel);
                GUILayout.EndArea();
                return;
            }

            SerializedProperty events = frames.GetArrayElementAtIndex(_selectedClipFrame).FindPropertyRelative("events");
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"칸 {_selectedClipFrame} 이벤트 ({events.arraySize})", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("+ 이벤트", "이 칸이 보이기 시작할 때 발생할 이벤트를 추가합니다."), EditorStyles.miniButton))
                {
                    ShowEventNameMenu(events);
                }
            }

            _eventScroll = EditorGUILayout.BeginScrollView(_eventScroll);
            for (int i = 0; i < events.arraySize; i++)
            {
                SerializedProperty key = events.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.HorizontalScope())
                {
                    float labelWidth = EditorGUIUtility.labelWidth;
                    EditorGUILayout.PropertyField(key.FindPropertyRelative("name"), GUIContent.none, GUILayout.MinWidth(60f));
                    EditorGUIUtility.labelWidth = 14f;
                    EditorGUILayout.PropertyField(key.FindPropertyRelative("intValue"), new GUIContent("i", "정수 값"), GUILayout.Width(54f));
                    EditorGUILayout.PropertyField(key.FindPropertyRelative("floatValue"), new GUIContent("f", "실수 값"), GUILayout.Width(60f));
                    EditorGUILayout.PropertyField(key.FindPropertyRelative("stringValue"), new GUIContent("s", "문자열 값"), GUILayout.MinWidth(50f));
                    EditorGUIUtility.labelWidth = labelWidth;
                    if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(20f)))
                    {
                        events.DeleteArrayElementAtIndex(i);
                        break;
                    }
                }
            }

            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        //== 시트에서 이미 쓰는 이벤트 이름을 골라 오타를 줄입니다. 새 이름은 "새 이벤트" 로 추가한 뒤 고칩니다.
        private void ShowEventNameMenu(SerializedProperty events)
        {
            string path = events.propertyPath;
            GenericMenu menu = new GenericMenu();
            menu.AddItem(new GUIContent("새 이벤트"), false, () => AddEvent(path, "event"));
            List<string> names = SpriteEditorGui.GetEventNames(_sheet);
            if (names.Count > 0)
            {
                menu.AddSeparator(string.Empty);
            }

            foreach (string name in names)
            {
                string value = name;
                menu.AddItem(new GUIContent(value), false, () => AddEvent(path, value));
            }

            menu.ShowAsContext();
        }

        private void AddEvent(string eventsPath, string name)
        {
            _serialized.Update();
            SerializedProperty events = _serialized.FindProperty(eventsPath);
            int index = events.arraySize;
            events.InsertArrayElementAtIndex(index);
            SerializedProperty key = events.GetArrayElementAtIndex(index);
            key.FindPropertyRelative("name").stringValue = name;
            key.FindPropertyRelative("intValue").intValue = 0;
            key.FindPropertyRelative("floatValue").floatValue = 0f;
            key.FindPropertyRelative("stringValue").stringValue = string.Empty;
            if (_serialized.ApplyModifiedProperties())
            {
                OnSheetEdited();
            }
        }

        #endregion

        #region Private Helpers - Sockets

        private void DrawSockets(Rect area)
        {
            GUILayout.BeginArea(area);
            int frameIndex = PreviewFrameIndex;
            SerializedProperty sockets = GetSocketsProperty(frameIndex);
            if (sockets == null)
            {
                GUILayout.Label("미리보기에 보이는 프레임의 기준점을 여기서 편집합니다.", EditorStyles.wordWrappedMiniLabel);
                GUILayout.EndArea();
                return;
            }

            if (frameIndex != _lastSocketFrame)
            {
                _lastSocketFrame = frameIndex;
                _selectedSocket = -1;
            }

            if (_isPlaying || (_isRangePlaying && IsFrameViewActive))
            {
                GUILayout.Label("재생 중에는 기준점을 편집할 수 없습니다. 정지하고 재생 위치 막대에서 칸을 고르세요.", EditorStyles.wordWrappedMiniLabel);
                GUILayout.EndArea();
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"기준점 · {_sheet.Frames[frameIndex].name}", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("+", EditorStyles.miniButton, GUILayout.Width(22f)))
                {
                    int index = sockets.arraySize;
                    sockets.InsertArrayElementAtIndex(index);
                    SerializedProperty socket = sockets.GetArrayElementAtIndex(index);
                    socket.FindPropertyRelative("name").stringValue = index == 0 ? "socket" : $"socket_{index}";
                    socket.FindPropertyRelative("position").vector2Value = Vector2.zero;
                    _selectedSocket = index;
                    _isPlacingSocket = true;
                }
            }

            SpriteTimelineAsset owner = FindTimelineOwner(_sheet.Frames[frameIndex].name, false);
            if (owner != null)
            {
                GUILayout.Label($"타임라인 '{owner.name}' 이 만든 프레임입니다. 고친 기준점은 다시 구우면 덮어써집니다.", EditorStyles.wordWrappedMiniLabel);
            }

            _isPlacingSocket = GUILayout.Toggle(_isPlacingSocket, new GUIContent("미리보기 클릭으로 위치 찍기", "고른 기준점을 미리보기에서 클릭한 위치로 옮깁니다."), EditorStyles.miniButton);

            _socketScroll = EditorGUILayout.BeginScrollView(_socketScroll);
            for (int i = 0; i < sockets.arraySize; i++)
            {
                SerializedProperty socket = sockets.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Toggle(i == _selectedSocket, GUIContent.none, EditorStyles.radioButton, GUILayout.Width(16f)))
                    {
                        _selectedSocket = i;
                    }

                    EditorGUILayout.PropertyField(socket.FindPropertyRelative("name"), GUIContent.none, GUILayout.MinWidth(50f));
                    EditorGUILayout.PropertyField(socket.FindPropertyRelative("position"), GUIContent.none, GUILayout.Width(100f));
                    if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(20f)))
                    {
                        sockets.DeleteArrayElementAtIndex(i);
                        _selectedSocket = -1;
                        break;
                    }
                }
            }

            EditorGUILayout.EndScrollView();

            //== 고른 기준점을 다른 칸에도 같은 이름·위치로 넣습니다. 기본은 그 기준점이 없는 칸만 채우고, "덮어쓰기" 는 있는 칸의 위치도 바꿉니다(개수를 묻고).
            //== SerializedObject 로 바꾸므로 한 번의 Undo 로 되돌립니다.
            using (new EditorGUI.DisabledScope(_selectedSocket < 0 || _selectedSocket >= sockets.arraySize))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent("이 기준점을 모든 칸에 복사", "시트의 모든 프레임 중 이 이름의 기준점이 없는 프레임에만 넣습니다."), EditorStyles.miniButtonLeft))
                    {
                        CopySocketToFrames(frameIndex, _selectedSocket, null, false);
                    }

                    if (GUILayout.Button(new GUIContent("덮어쓰기...", "이미 이 이름의 기준점이 있는 프레임도 이 위치로 바꿉니다. 바꿀 개수를 먼저 묻습니다."), EditorStyles.miniButtonRight, GUILayout.Width(70f)))
                    {
                        CopySocketToFrames(frameIndex, _selectedSocket, null, true);
                        GUIUtility.ExitGUI();
                    }
                }

                using (new EditorGUI.DisabledScope(SelectedClip == null))
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent("선택한 애니메이션의 모든 칸에 복사", "고른 애니메이션이 쓰는 프레임 중 이 이름의 기준점이 없는 프레임에만 넣습니다."), EditorStyles.miniButtonLeft))
                    {
                        CopySocketToFrames(frameIndex, _selectedSocket, SelectedClip, false);
                    }

                    if (GUILayout.Button(new GUIContent("덮어쓰기...", "고른 애니메이션의 프레임 중 이미 이 이름의 기준점이 있는 것도 이 위치로 바꿉니다. 바꿀 개수를 먼저 묻습니다."), EditorStyles.miniButtonRight, GUILayout.Width(70f)))
                    {
                        CopySocketToFrames(frameIndex, _selectedSocket, SelectedClip, true);
                        GUIUtility.ExitGUI();
                    }
                }
            }

            EditorGUILayout.LabelField("위치는 피벗에서 떨어진 픽셀이며, 다시 구워도 같은 이름의 프레임에 남습니다.", EditorStyles.wordWrappedMiniLabel);
            GUILayout.EndArea();
        }

        //== 기준점 하나를 다른 프레임들(clip 이 있으면 그 애니메이션이 쓰는 프레임, 없으면 모든 프레임)에 복사합니다.
        //== overwrite 가 아니면 그 이름의 기준점이 없는 프레임에만 넣고, overwrite 면 있는 프레임 수를 물은 뒤 위치를 바꿉니다.
        private void CopySocketToFrames(int sourceFrame, int socketIndex, SpriteClip clip, bool overwrite)
        {
            SerializedProperty source = GetSocketsProperty(sourceFrame)?.GetArrayElementAtIndex(socketIndex);
            if (source == null)
            {
                return;
            }

            string socketName = source.FindPropertyRelative("name").stringValue;
            Vector2 position = source.FindPropertyRelative("position").vector2Value;
            HashSet<int> targets = new HashSet<int>();
            if (clip?.frames != null)
            {
                foreach (SpriteClipFrame clipFrame in clip.frames)
                {
                    int index = clipFrame != null ? _sheet.FindFrameIndex(clipFrame.frame) : -1;
                    if (index >= 0)
                    {
                        targets.Add(index);
                    }
                }
            }
            else
            {
                for (int i = 0; i < _sheet.Frames.Count; i++)
                {
                    targets.Add(i);
                }
            }

            targets.Remove(sourceFrame);

            //== 이미 그 이름의 기준점이 있는 프레임과 없는 프레임을 나눕니다.
            List<SerializedProperty> existing = new List<SerializedProperty>();
            List<SerializedProperty> missing = new List<SerializedProperty>();
            foreach (int frameIndex in targets)
            {
                SerializedProperty sockets = GetSocketsProperty(frameIndex);
                if (sockets == null)
                {
                    continue;
                }

                SerializedProperty found = null;
                for (int i = 0; i < sockets.arraySize; i++)
                {
                    SerializedProperty candidate = sockets.GetArrayElementAtIndex(i);
                    if (candidate.FindPropertyRelative("name").stringValue == socketName)
                    {
                        found = candidate;
                        break;
                    }
                }

                if (found != null)
                {
                    existing.Add(found);
                }
                else
                {
                    missing.Add(sockets);
                }
            }

            if (overwrite && existing.Count > 0
                && !EditorUtility.DisplayDialog("기준점 덮어쓰기", $"기준점 '{socketName}' 이 이미 있는 프레임 {existing.Count} 개의 위치를 지금 위치로 바꿉니다. Undo 로 되돌릴 수 있습니다.", "덮어쓰기", "취소"))
            {
                return;
            }

            foreach (SerializedProperty sockets in missing)
            {
                sockets.InsertArrayElementAtIndex(sockets.arraySize);
                SerializedProperty target = sockets.GetArrayElementAtIndex(sockets.arraySize - 1);
                target.FindPropertyRelative("name").stringValue = socketName;
                target.FindPropertyRelative("position").vector2Value = position;
            }

            if (overwrite)
            {
                foreach (SerializedProperty target in existing)
                {
                    target.FindPropertyRelative("position").vector2Value = position;
                }
            }

            //== 확인 창 뒤에는 이번 그리기를 끝내므로 여기서 바로 반영합니다(한 번의 Undo).
            if (_serialized.ApplyModifiedProperties())
            {
                OnSheetEdited();
            }

            string skipped = !overwrite && existing.Count > 0 ? $", 이미 있는 {existing.Count} 개는 그대로 둠" : string.Empty;
            ShowNotification(new GUIContent($"기준점 '{socketName}': 프레임 {missing.Count + (overwrite ? existing.Count : 0)} 개에 넣었습니다{skipped}"));
        }

        private SerializedProperty GetSocketsProperty(int frameIndex)
        {
            if (_serialized == null || frameIndex < 0)
            {
                return null;
            }

            SerializedProperty frames = _serialized.FindProperty("_frames");
            return frameIndex < frames.arraySize ? frames.GetArrayElementAtIndex(frameIndex).FindPropertyRelative("sockets") : null;
        }

        private SerializedProperty GetSocketProperty(int socketIndex)
        {
            SerializedProperty sockets = GetSocketsProperty(PreviewFrameIndex);
            return sockets != null && socketIndex >= 0 && socketIndex < sockets.arraySize ? sockets.GetArrayElementAtIndex(socketIndex) : null;
        }

        #endregion

        #region Private Helpers - Playback

        private void TogglePlay()
        {
            //== 재생을 누르면 프레임 보기에서 애니메이션 보기로 돌아갑니다.
            ExitFrameView();
            _isPlaying = !_isPlaying;
            if (_isPlaying)
            {
                ClearFocus();

                //== 끝난 애니메이션(반복 아님)이거나 끝 지점에 멈춰 있으면 처음부터 다시 재생합니다.
                if (_previewState == null || !_previewState.IsPlaying(0) || (!_previewLoop && _previewState.GetTime(0) >= _previewEndTime - 1e-4f))
                {
                    RestartPreview();
                }

                //== 재생할 칸이 없으면 재생 상태로 남지 않습니다.
                _isPlaying = _previewState != null;
                _lastUpdateTime = EditorApplication.timeSinceStartup;
            }
        }

        //== 미리보기의 지금 시각. 반복이 아닌 재생이 끝났으면 끝 시각입니다.
        private float PreviewTime
        {
            get
            {
                if (_previewState == null)
                {
                    return 0f;
                }

                return _previewState.IsPlaying(0) ? _previewState.GetTime(0) : _previewEndTime;
            }
        }

        private void EnsurePreviewPlaying()
        {
            if (_previewState == null || !_previewState.IsPlaying(0))
            {
                bool wasPlaying = _isPlaying;
                RestartPreview();
                _isPlaying = wasPlaying;
            }
        }

        //== 지금 고른 애니메이션으로 미리보기를 다시 시작합니다. keepTime 이면 보던 지점을 이어 갑니다.
        private void RestartPreview(bool keepTime = false)
        {
            //== 시트를 바꾸거나 고치면 프레임 보기와 애니메이션 미리보기의 배율 범위도 다시 계산합니다.
            _isFrameBoundsDirty = true;
            _isLayoutDirty = true;
            _isUsedFramesDirty = true;
            float time = keepTime ? PreviewTime : 0f;
            _previewState?.ClearAll();
            _recentEvents.Clear();
            if (_sheet == null || !IsSelectedClipValid || _sheet.GetCompiled(SelectedClip.name) == null)
            {
                _previewState = null;
                Repaint();
                return;
            }

            if (_previewState == null || _previewState.Sheet != _sheet)
            {
                _previewState = new SpriteAnimationState(_sheet);
            }

            _previewEndTime = _sheet.GetClipDuration(SelectedClip.name);
            _previewState.Play(SelectedClip.name, _previewLoop).OnAnyEvent(OnPreviewEvent);
            if (keepTime)
            {
                _previewState.SetTime(0, time);
            }

            _lastUpdateTime = EditorApplication.timeSinceStartup;
            Repaint();
        }

        private void SeekPreviewToClipFrame(int clipFrame)
        {
            CompiledClip compiled = IsSelectedClipValid ? _sheet.GetCompiled(SelectedClip.name) : null;
            if (compiled == null)
            {
                return;
            }

            for (int step = 0; step < compiled.StepCount; step++)
            {
                if (compiled.GetClipFrame(step) == clipFrame)
                {
                    _isPlaying = false;
                    EnsurePreviewPlaying();
                    _previewState.SetTime(0, (float)compiled.GetStart(step));
                    Repaint();
                    return;
                }
            }
        }

        private void StopPreview()
        {
            _isPlaying = false;
            _previewState?.ClearAll();
            _previewState = null;
        }

        private void UpdatePreview()
        {
            UpdateRangePlayback();
            if (!_isPlaying || _previewState == null)
            {
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            float delta = (float)(now - _lastUpdateTime) * _previewSpeed;
            _lastUpdateTime = now;
            _previewState.Update(delta);
            if (!_previewState.IsPlaying(0))
            {
                _isPlaying = false;
            }

            //== 보이는 프레임이 바뀌었거나 재생 위치를 30fps 정도로 움직일 때만 다시 그립니다.
            if (_previewState.Version != _lastRepaintVersion || now - _lastRepaintTime > 1d / 30d || !_isPlaying)
            {
                _lastRepaintVersion = _previewState.Version;
                _lastRepaintTime = now;
                Repaint();
            }
        }

        private void OnPreviewEvent(SpriteEvent spriteEvent)
        {
            _recentEvents.Add(spriteEvent.Name);
            if (_recentEvents.Count > MaxRecentEvents)
            {
                _recentEvents.RemoveAt(0);
            }
        }

        #endregion
    }
}
