using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 창이 들고 있는 시트·이름·미리보기 캐시.
    public sealed partial class SpriteTimelineWindow
    {
        #region Private Helpers - Data

        private void RecordUndo(string label)
        {
            Undo.RecordObject(_asset, label);
        }

        //== 편집을 반영합니다. 저장 표시를 하고, 구간 나누기를 다음 Layout 에서 다시 합니다.
        private void MarkEdited()
        {
            _editVersion++;
            EditorUtility.SetDirty(_asset);
            _isResolveDirty = true;
            _isStaleDirty = true;
            Repaint();
        }

        private void OnUndoRedo()
        {
            //== Undo 로 소유 목록이 직렬화 값에서 바로 바뀌므로 이름 캐시를 비웁니다.
            if (_asset != null)
            {
                _asset.InvalidateCaches();
            }

            //== Undo 로 블록 목록이 바뀌면 저장한 번호가 다른 블록을 가리킬 수 있으므로 블록 선택을 비웁니다(레이어 선택은 남김).
            _blockSelection.Clear();
            _selectedBlock = -1;
            _blockSelectionSet = null;

            _editVersion++;
            _isSheetCacheDirty = true;
            _isResolveDirty = true;
            _isStaleDirty = true;
            Repaint();
        }

        private void OnProjectChanged()
        {
            _editVersion++;
            _isProjectSheetsDirty = true;
            _isSheetCacheDirty = true;
            _isResolveDirty = true;
            _isStaleDirty = true;
            OnSheetSourceProjectChanged();
            Repaint();
        }

        //== Layout 이벤트에서만 부릅니다. 시트 캐시, 구간 나누기, 다시 굽기 필요 여부를 필요한 것만 다시 만듭니다.
        private void RefreshCaches()
        {
            if (_asset == null && _isProjectSheetsDirty)
            {
                RebuildProjectSheets();
            }

            SpriteSheetAsset sheet = _asset != null ? _asset.Sheet : null;
            if (sheet != _cachedSheet)
            {
                _isSheetCacheDirty = true;
            }

            if (_isSheetCacheDirty)
            {
                RebuildSheetCache(sheet);
                _isResolveDirty = true;
            }

            if (_isResolveDirty)
            {
                Resolve();
            }

            //== 다시 굽기 필요 여부는 끌기 중에는 미루고 한 번만 계산합니다.
            if (_isStaleDirty && _dragMode == DragMode.None)
            {
                _isStaleDirty = false;
                _isStale = _asset != null && SpriteTimelineBaker.IsStale(_asset);
                _emptyTimelineCount = SpriteTimelineBaker.CountEmptyTimelines(_asset);
            }

            //== 시트 원본 상태(다시 굽기 버튼의 ● 와 글자)도 끌기 중에는 미루고, 표시가 켜졌을 때만 다시 계산합니다.
            if (_isSheetStateDirty && _dragMode == DragMode.None && _asset != null)
            {
                UpdateSheetSourceState();
            }
        }

        //== 시트가 바뀌었을 때만: 이름 목록과 드롭다운 항목, 애니메이션 시간표와 기준점 항목을 비우고 다시 만듭니다.
        private void RebuildSheetCache(SpriteSheetAsset sheet)
        {
            _isSheetCacheDirty = false;
            _cachedSheet = sheet;
            _schedules.Clear();
            _socketOptions.Clear();
            _socketNames.Clear();
            _missingSourceOptions.Clear();

            List<string> clipNames = new List<string>();
            List<string> frameNames = new List<string>();
            if (sheet != null)
            {
                //== 다른 창이나 Undo 로 시트가 바뀌었을 수 있으므로 시트의 이름 캐시와 재생용 시간표를 비웁니다.
                sheet.MarkDirty();
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (SpriteClip clip in sheet.Clips)
                {
                    if (clip != null && !string.IsNullOrEmpty(clip.name) && !_asset.OwnsClip(clip.name) && seen.Add(clip.name))
                    {
                        clipNames.Add(clip.name);
                    }
                }

                foreach (SpriteFrame frame in sheet.Frames)
                {
                    if (frame != null && !string.IsNullOrEmpty(frame.name) && !_asset.OwnsFrame(frame.name))
                    {
                        frameNames.Add(frame.name);
                    }
                }
            }

            _clipNames = clipNames.ToArray();
            _clipLabels = ToMenuLabels(_clipNames);
            _clipContents = ToContents(_clipLabels);
            _frameNames = frameNames.ToArray();
            _frameLabels = ToMenuLabels(_frameNames);
            _frameContents = ToContents(_frameLabels);
            _editVersion++;
            RebuildPalette();
        }

        private void Resolve()
        {
            _isResolveDirty = false;
            ClampSelection();
            SpriteTimeline timeline = SelectedTimeline;
            _resolved = timeline != null && _asset != null && _asset.Sheet != null ? SpriteTimelineResolver.Resolve(_asset, timeline) : null;
            if (_resolved == null)
            {
                _warningText = null;
            }
            else if (_resolved.Error != null)
            {
                _warningText = _resolved.Error;
            }
            else
            {
                _warningText = _resolved.Warnings.Count > 0 ? string.Join("\n", _resolved.Warnings) : null;
            }

            if (_resolved != null && _resolved.Error == null && _playheadMs >= _resolved.LengthMs)
            {
                _playheadMs = Mathf.Max(0, _resolved.LengthMs - 1);
            }
        }

        //== 메뉴와 드롭다운은 / 를 하위 메뉴로 보므로 비슷한 글자로 바꿔 보여 줍니다.
        private static string[] ToMenuLabels(string[] names)
        {
            string[] labels = new string[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                labels[i] = names[i].Replace('/', '∕');
            }

            return labels;
        }

        private static GUIContent[] ToContents(string[] labels)
        {
            GUIContent[] contents = new GUIContent[labels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                contents[i] = new GUIContent(labels[i]);
            }

            return contents;
        }

        private SpriteTimelineResolver.ClipSchedule GetSchedule(string clipName)
        {
            if (string.IsNullOrEmpty(clipName) || _asset == null || _asset.Sheet == null || _asset.OwnsClip(clipName))
            {
                return null;
            }

            if (!_schedules.TryGetValue(clipName, out SpriteTimelineResolver.ClipSchedule schedule))
            {
                schedule = SpriteTimelineResolver.BuildSchedule(_asset.Sheet, clipName);
                _schedules.Add(clipName, schedule);
            }

            return schedule;
        }

        private static void DrawSeparator(Rect rect)
        {
            EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin ? new Color(0.1f, 0.1f, 0.1f) : new Color(0.6f, 0.6f, 0.6f));
        }

        #endregion
    }
}
