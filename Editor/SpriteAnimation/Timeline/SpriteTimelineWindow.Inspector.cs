using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 오른쪽 패널. 고른 블록의 재료, 시간, 반복, 위치, 기준점 맞춤을 편집합니다. 여러 개를 고르면 모두에 함께 적용할 칸만 보여 줍니다.
    //== 숫자 칸은 입력을 마칠 때(Enter, 포커스 이동) 반영해 글자마다 다시 계산하지 않고, 드롭다운 항목은 시트가 바뀔 때만 다시 만듭니다.
    public sealed partial class SpriteTimelineWindow
    {
        #region Constants

        //== 블록 위치(offset)의 범위(픽셀). 잘못 넣은 큰 값으로 겹친 그림이 커지는 것을 막습니다.
        private const int MaxOffset = 4096;

        private static readonly GUIContent KindLabel = new GUIContent("종류");
        private static readonly GUIContent ClipSourceLabel = new GUIContent("애니메이션");
        private static readonly GUIContent FrameSourceLabel = new GUIContent("프레임");
        private static readonly GUIContent StartLabel = new GUIContent("시작 (ms)");
        private static readonly GUIContent DurationLabel = new GUIContent("길이 (ms)");
        private static readonly GUIContent ClipOffsetLabel = new GUIContent("애니 시작 (ms)", "애니메이션을 처음이 아닌 이 시각부터 재생합니다.");
        private static readonly GUIContent LoopModeLabel = new GUIContent("길 때", "블록이 애니메이션보다 길 때 어떻게 할지.");
        private static readonly GUIContent OffsetLabel = new GUIContent("위치 (px)", "그릴 위치를 옮길 거리. 오른쪽, 위쪽이 양수.");
        private static readonly GUIContent SocketLabel = new GUIContent("기준점 맞춤", "이 이름의 기준점이 아래 레이어의 같은 기준점에 겹치도록 옮깁니다.");
        private static readonly GUIContent NoSocketContent = new GUIContent("(맞추지 않음)");
        private static readonly GUIContent ShiftLabel = new GUIContent("시작 이동 (ms)", "고른 블록의 시작을 모두 이만큼 옮깁니다(음수는 앞으로). 0 ms 앞이나 최대 시각 뒤로는 가지 않습니다.");
        private static readonly GUIContent MultiSocketLabel = new GUIContent("기준점 맞춤", "고른 블록 모두에 이 기준점 이름을 넣습니다. 비우면 맞추지 않습니다.");
        private static readonly GUIContent ClearSocketContent = new GUIContent("맞춤 끄기", "고른 블록 모두의 기준점 맞춤을 비웁니다.");

        #endregion

        #region Fields

        private Vector2 _inspectorScroll;

        #endregion

        #region Private Helpers - Inspector

        private void DrawInspector(Rect area)
        {
            GUILayout.BeginArea(new Rect(area.x + 6f, area.y + 4f, area.width - 10f, area.height - 8f));
            _inspectorScroll = EditorGUILayout.BeginScrollView(_inspectorScroll);

            SpriteTimelineBlock block = SelectedBlock;
            SpriteTimelineLayer layer = SelectedLayer;
            if (BlockSelectionCount > 1)
            {
                DrawMultiBlockInspector();
            }
            else if (block != null)
            {
                DrawBlockInspector(layer, block);
            }
            else if (layer != null)
            {
                GUILayout.Label($"레이어 · {SpriteTimelineResolver.GetLayerName(layer, _selectedLayer)}", EditorStyles.boldLabel);
                EditorGUILayout.HelpBox("왼쪽 아래 재료 목록에서 애니메이션이나 프레임을 이 레이어 줄로 끌어다 놓거나(두 번 클릭하면 재생 위치에), 트랙을 우클릭해 블록을 추가하세요. 블록을 누르면 여기서 편집합니다.\n레이어 0 이 맨 아래이고, 위 레이어일수록 위에 그려집니다.", MessageType.Info);
            }
            else
            {
                EditorGUILayout.HelpBox(SelectedTimeline != null ? "아래 타임라인에서 블록을 고르세요." : "왼쪽에서 타임라인을 고르거나 추가하세요.", MessageType.Info);
            }

            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawBlockInspector(SpriteTimelineLayer layer, SpriteTimelineBlock block)
        {
            GUILayout.Label($"블록 · {SpriteTimelineResolver.GetLayerName(layer, _selectedLayer)}", EditorStyles.boldLabel);
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 96f;

            //== 종류를 바꾸면 그 종류의 첫 재료로 바꿉니다. 아래 칸 구성이 바뀌므로 이번 그리기를 끝냅니다.
            EditorGUI.BeginChangeCheck();
            SpriteTimelineBlockKind kind = (SpriteTimelineBlockKind)EditorGUILayout.EnumPopup(KindLabel, block.kind);
            if (EditorGUI.EndChangeCheck() && kind != block.kind)
            {
                RecordUndo("블록 종류 바꾸기");
                block.kind = kind;
                string[] names = kind == SpriteTimelineBlockKind.Clip ? _clipNames : _frameNames;
                if (Array.IndexOf(names, block.source) < 0)
                {
                    block.source = names.Length > 0 ? names[0] : string.Empty;
                }

                MarkEdited();
                EditorGUIUtility.labelWidth = labelWidth;
                GUIUtility.ExitGUI();
            }

            DrawSourcePopup(block);

            EditorGUI.BeginChangeCheck();
            int start = EditorGUILayout.DelayedIntField(StartLabel, block.startMs);
            int duration = EditorGUILayout.DelayedIntField(DurationLabel, block.durationMs);
            if (EditorGUI.EndChangeCheck())
            {
                RecordUndo("블록 시간 바꾸기");
                block.startMs = Mathf.Clamp(start, 0, MaxMs);
                block.durationMs = Mathf.Clamp(duration, 1, MaxMs);
                MarkEdited();
            }

            if (block.kind == SpriteTimelineBlockKind.Clip)
            {
                DrawClipOptions(block);
            }

            DrawOffsetFields(block);
            DrawSocketPopup(block);
            DrawSocketHint(SelectedTimeline, _selectedLayer, block);

            EditorGUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("복제", "바로 뒤에 같은 블록을 놓습니다(Ctrl/Cmd+D)."), EditorStyles.miniButtonLeft))
                {
                    DuplicateBlock(_selectedLayer, _selectedBlock);
                    GUIUtility.ExitGUI();
                }

                if (GUILayout.Button(new GUIContent("재생 위치로", "블록 시작을 재생 위치로 옮깁니다."), EditorStyles.miniButtonMid))
                {
                    RecordUndo("블록 옮기기");
                    block.startMs = Mathf.Clamp(_playheadMs, 0, MaxMs);
                    MarkEdited();
                }

                if (GUILayout.Button(new GUIContent("삭제", "블록을 지웁니다(Delete)."), EditorStyles.miniButtonRight))
                {
                    DeleteBlock(_selectedLayer, _selectedBlock);
                    GUIUtility.ExitGUI();
                }
            }

            EditorGUIUtility.labelWidth = labelWidth;
        }

        //== 여러 블록: 시작 이동, 위치, 기준점 맞춤, 반복(애니메이션 블록만)을 모두에 적용합니다. 값이 다르면 "—" 로 보여 줍니다. 각 변경은 Undo 한 번입니다.
        private void DrawMultiBlockInspector()
        {
            GUILayout.Label($"블록 {BlockSelectionCount}개 선택", EditorStyles.boldLabel);

            //== 함께 옮기는 중에는 번호가 잠시 어긋나므로 칸을 그리지 않습니다.
            if (_dragMode == DragMode.GroupMove)
            {
                EditorGUILayout.HelpBox("옮기는 중…", MessageType.None);
                return;
            }

            CollectSelectedBlocks(SelectedTimeline);
            if (_tempBlocks.Count == 0)
            {
                return;
            }

            SpriteTimelineBlock first = _tempBlocks[0];
            bool mixedX = false;
            bool mixedY = false;
            bool mixedSocket = false;
            SpriteTimelineBlock firstClip = null;
            bool mixedLoop = false;
            int minStart = int.MaxValue;
            int maxStart = 0;
            foreach (SpriteTimelineBlock block in _tempBlocks)
            {
                mixedX |= block.offset.x != first.offset.x;
                mixedY |= block.offset.y != first.offset.y;
                mixedSocket |= (block.alignSocket ?? string.Empty) != (first.alignSocket ?? string.Empty);
                minStart = Mathf.Min(minStart, block.startMs);
                maxStart = Mathf.Max(maxStart, block.startMs);
                if (block.kind == SpriteTimelineBlockKind.Clip)
                {
                    if (firstClip == null)
                    {
                        firstClip = block;
                    }
                    else
                    {
                        mixedLoop |= block.loopMode != firstClip.loopMode;
                    }
                }
            }

            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 96f;
            EditorGUILayout.LabelField("시작", $"{minStart} ~ {maxStart} ms", EditorStyles.miniLabel);

            EditorGUI.BeginChangeCheck();
            int shift = EditorGUILayout.DelayedIntField(ShiftLabel, 0);
            if (EditorGUI.EndChangeCheck())
            {
                shift = Mathf.Clamp(shift, -minStart, MaxMs - maxStart);
                if (shift != 0)
                {
                    RecordUndo("블록 여러 개 시작 옮기기");
                    foreach (SpriteTimelineBlock block in _tempBlocks)
                    {
                        block.startMs += shift;
                    }

                    MarkEdited();
                }
            }

            //== 위치: X, Y 중 바꾼 칸만 모두에 넣습니다.
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(OffsetLabel);
                EditorGUIUtility.labelWidth = 14f;
                EditorGUI.showMixedValue = mixedX;
                EditorGUI.BeginChangeCheck();
                int x = EditorGUILayout.DelayedIntField("X", first.offset.x);
                bool changedX = EditorGUI.EndChangeCheck();
                EditorGUI.showMixedValue = mixedY;
                EditorGUI.BeginChangeCheck();
                int y = EditorGUILayout.DelayedIntField("Y", first.offset.y);
                bool changedY = EditorGUI.EndChangeCheck();
                EditorGUI.showMixedValue = false;
                EditorGUIUtility.labelWidth = 96f;
                if (changedX || changedY)
                {
                    RecordUndo("블록 여러 개 위치 바꾸기");
                    foreach (SpriteTimelineBlock block in _tempBlocks)
                    {
                        block.offset = new Vector2Int(changedX ? Mathf.Clamp(x, -MaxOffset, MaxOffset) : block.offset.x, changedY ? Mathf.Clamp(y, -MaxOffset, MaxOffset) : block.offset.y);
                    }

                    MarkEdited();
                }
            }

            //== 기준점 이름은 재료마다 다르므로 여러 개일 때는 이름을 직접 넣습니다.
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.showMixedValue = mixedSocket;
                EditorGUI.BeginChangeCheck();
                string socket = EditorGUILayout.DelayedTextField(MultiSocketLabel, mixedSocket ? string.Empty : first.alignSocket ?? string.Empty);
                EditorGUI.showMixedValue = false;
                if (EditorGUI.EndChangeCheck())
                {
                    RecordUndo("블록 여러 개 기준점 맞춤 바꾸기");
                    foreach (SpriteTimelineBlock block in _tempBlocks)
                    {
                        block.alignSocket = socket.Trim();
                    }

                    MarkEdited();
                }

                //== 맞춤 끄기: 고른 블록 모두의 기준점 맞춤을 비웁니다(Undo 한 번). 이미 모두 비었으면 끕니다.
                bool hasAnySocket = mixedSocket || !string.IsNullOrEmpty(first.alignSocket);
                using (new EditorGUI.DisabledScope(!hasAnySocket))
                {
                    if (GUILayout.Button(ClearSocketContent, EditorStyles.miniButton, GUILayout.Width(56f)))
                    {
                        ClearFocus();
                        RecordUndo("블록 여러 개 기준점 맞춤 끄기");
                        foreach (SpriteTimelineBlock block in _tempBlocks)
                        {
                            block.alignSocket = string.Empty;
                        }

                        MarkEdited();
                    }
                }
            }

            if (firstClip != null)
            {
                EditorGUI.showMixedValue = mixedLoop;
                EditorGUI.BeginChangeCheck();
                SpriteTimelineLoopMode loopMode = (SpriteTimelineLoopMode)EditorGUILayout.EnumPopup(LoopModeLabel, firstClip.loopMode);
                EditorGUI.showMixedValue = false;
                if (EditorGUI.EndChangeCheck())
                {
                    RecordUndo("블록 여러 개 반복 바꾸기");
                    foreach (SpriteTimelineBlock block in _tempBlocks)
                    {
                        if (block.kind == SpriteTimelineBlockKind.Clip)
                        {
                            block.loopMode = loopMode;
                        }
                    }

                    MarkEdited();
                }
            }

            EditorGUIUtility.labelWidth = labelWidth;
            EditorGUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("복제", "고른 블록을 모두 고른 범위 바로 뒤에 복제합니다(Ctrl/Cmd+D)."), EditorStyles.miniButtonLeft))
                {
                    DuplicateSelectedBlocks();
                    GUIUtility.ExitGUI();
                }

                if (GUILayout.Button(new GUIContent("삭제", "고른 블록을 모두 지웁니다(Delete)."), EditorStyles.miniButtonRight))
                {
                    DeleteSelectedBlocks();
                    GUIUtility.ExitGUI();
                }
            }

            EditorGUILayout.HelpBox("가운데를 끌면 함께 옮깁니다. Shift·Ctrl/Cmd 클릭으로 더하거나 빼고, Esc 로 선택을 비웁니다. 우클릭: 왼쪽 정렬 · 붙여 놓기.", MessageType.None);
        }

        private void DrawOffsetFields(SpriteTimelineBlock block)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(OffsetLabel);
                float labelWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = 14f;
                EditorGUI.BeginChangeCheck();
                int x = EditorGUILayout.DelayedIntField("X", block.offset.x);
                int y = EditorGUILayout.DelayedIntField("Y", block.offset.y);
                EditorGUIUtility.labelWidth = labelWidth;
                if (EditorGUI.EndChangeCheck())
                {
                    RecordUndo("블록 위치 바꾸기");
                    block.offset = new Vector2Int(Mathf.Clamp(x, -MaxOffset, MaxOffset), Mathf.Clamp(y, -MaxOffset, MaxOffset));
                    MarkEdited();
                }
            }
        }

        private void DrawSourcePopup(SpriteTimelineBlock block)
        {
            bool isClip = block.kind == SpriteTimelineBlockKind.Clip;
            string[] names = isClip ? _clipNames : _frameNames;
            GUIContent[] contents = isClip ? _clipContents : _frameContents;
            GUIContent label = isClip ? ClipSourceLabel : FrameSourceLabel;
            int index = Array.IndexOf(names, block.source);
            int offset = 0;

            //== 목록에 없는 재료(시트에서 사라졌거나 이 에셋이 만든 것)는 맨 앞에 따로 보여 줘 값을 잃지 않게 합니다. 항목은 재료마다 한 번만 만듭니다.
            if (index < 0)
            {
                contents = GetMissingSourceOptions(isClip, block.source, contents);
                index = 0;
                offset = 1;
            }

            EditorGUI.BeginChangeCheck();
            int picked = EditorGUILayout.Popup(label, index, contents);
            if (EditorGUI.EndChangeCheck() && picked != index && picked - offset >= 0 && picked - offset < names.Length)
            {
                RecordUndo("블록 재료 바꾸기");
                block.source = names[picked - offset];
                MarkEdited();

                //== 재료가 바뀌면 애니메이션 정보 줄과 기준점 항목이 바뀌므로 이번 그리기를 끝냅니다.
                GUIUtility.ExitGUI();
            }
        }

        private GUIContent[] GetMissingSourceOptions(bool isClip, string source, GUIContent[] contents)
        {
            string key = (isClip ? "c:" : "f:") + (source ?? string.Empty);
            if (_missingSourceOptions.TryGetValue(key, out GUIContent[] options))
            {
                return options;
            }

            options = new GUIContent[contents.Length + 1];
            options[0] = new GUIContent($"{(string.IsNullOrEmpty(source) ? "(비어 있음)" : source.Replace('/', '∕'))} (없음)");
            Array.Copy(contents, 0, options, 1, contents.Length);
            _missingSourceOptions.Add(key, options);
            return options;
        }

        private void DrawClipOptions(SpriteTimelineBlock block)
        {
            EditorGUI.BeginChangeCheck();
            int clipOffset = EditorGUILayout.DelayedIntField(ClipOffsetLabel, block.clipOffsetMs);
            SpriteTimelineLoopMode loopMode = (SpriteTimelineLoopMode)EditorGUILayout.EnumPopup(LoopModeLabel, block.loopMode);
            if (EditorGUI.EndChangeCheck())
            {
                RecordUndo("블록 반복 바꾸기");
                block.clipOffsetMs = Mathf.Clamp(clipOffset, 0, MaxMs);
                block.loopMode = loopMode;
                MarkEdited();
            }

            SpriteTimelineResolver.ClipSchedule schedule = GetSchedule(block.source);
            if (schedule == null)
            {
                return;
            }

            bool looping = SpriteTimelineResolver.IsLooping(block, schedule);
            EditorGUILayout.LabelField($"애니메이션 {schedule.LengthMs} ms, {schedule.StepCount} 칸 · {(looping ? "끝나면 반복" : "끝나면 마지막 칸 유지")}", EditorStyles.miniLabel);
            if (GUILayout.Button(new GUIContent("애니메이션 길이에 맞추기", "블록 길이를 애니 시작부터 애니메이션 끝까지로 맞춥니다."), EditorStyles.miniButton))
            {
                RecordUndo("블록 길이 바꾸기");
                block.durationMs = Mathf.Max(1, schedule.LengthMs - Mathf.Max(0, block.clipOffsetMs) % schedule.LengthMs);
                MarkEdited();
            }
        }

        //== 기준점 맞춤: 이 블록의 재료 프레임들에 있는 기준점 이름을 고릅니다.
        private void DrawSocketPopup(SpriteTimelineBlock block)
        {
            string key = (block.kind == SpriteTimelineBlockKind.Clip ? "c:" : "f:") + (block.source ?? string.Empty);
            string[] names = GetSocketNames(key, block);
            string current = block.alignSocket ?? string.Empty;
            int index = current.Length == 0 ? 0 : Array.IndexOf(names, current);
            GUIContent[] options = GetSocketOptions(key, names, index < 0 ? current : null);
            if (index < 0)
            {
                //== 재료에 없는 이름이면 맨 뒤에 붙여 보여 줍니다(굽기는 경고와 함께 맞추지 않음).
                index = names.Length;
            }

            EditorGUI.BeginChangeCheck();
            int picked = EditorGUILayout.Popup(SocketLabel, index, options);
            if (EditorGUI.EndChangeCheck() && picked != index && picked < names.Length)
            {
                RecordUndo("기준점 맞춤 바꾸기");
                block.alignSocket = picked == 0 ? string.Empty : names[picked];
                MarkEdited();
            }
        }

        //== 맨 앞은 "맞추지 않음", 나머지는 재료 프레임들의 기준점 이름. 재료마다 한 번 만들어 둡니다.
        private string[] GetSocketNames(string key, SpriteTimelineBlock block)
        {
            if (_socketNames.TryGetValue(key, out string[] cached))
            {
                return cached;
            }

            List<string> names = new List<string> { string.Empty };
            SpriteSheetAsset sheet = _asset.Sheet;
            if (sheet != null)
            {
                if (block.kind == SpriteTimelineBlockKind.Clip)
                {
                    SpriteTimelineResolver.ClipSchedule schedule = GetSchedule(block.source);
                    if (schedule != null)
                    {
                        foreach (SpriteFrame frame in schedule.Frames)
                        {
                            AddSocketNames(frame, names);
                        }
                    }
                }
                else
                {
                    AddSocketNames(sheet.GetFrame(sheet.FindFrameIndex(block.source)), names);
                }
            }

            cached = names.ToArray();
            _socketNames.Add(key, cached);
            return cached;
        }

        private GUIContent[] GetSocketOptions(string key, string[] names, string missing)
        {
            string cacheKey = missing != null ? key + "|" + missing : key;
            if (_socketOptions.TryGetValue(cacheKey, out GUIContent[] options))
            {
                return options;
            }

            options = new GUIContent[names.Length + (missing != null ? 1 : 0)];
            options[0] = NoSocketContent;
            for (int i = 1; i < names.Length; i++)
            {
                options[i] = new GUIContent(names[i]);
            }

            if (missing != null)
            {
                options[names.Length] = new GUIContent(missing + " (없음)");
            }

            _socketOptions.Add(cacheKey, options);
            return options;
        }

        private static void AddSocketNames(SpriteFrame frame, List<string> names)
        {
            if (frame?.sockets == null)
            {
                return;
            }

            foreach (SpriteSocket socket in frame.sockets)
            {
                if (socket != null && !string.IsNullOrEmpty(socket.name) && !names.Contains(socket.name))
                {
                    names.Add(socket.name);
                }
            }
        }

        #endregion
    }
}
