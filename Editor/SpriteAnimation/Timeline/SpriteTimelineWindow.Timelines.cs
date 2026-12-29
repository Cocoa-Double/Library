using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 타임라인 더하기, 복제, 지우기, 이름 바꾸기.
    public sealed partial class SpriteTimelineWindow
    {
        #region Private Helpers - Timeline Edits

        private void AddTimeline()
        {
            ClearFocus();
            RecordUndo("타임라인 추가");
            SpriteTimeline timeline = new SpriteTimeline { name = MakeUniqueTimelineName("timeline"), loop = true, lengthMs = 0 };
            SpriteTimelineLayer layer = new SpriteTimelineLayer { name = "base", muted = false };
            timeline.layers.Add(layer);

            //== 시트의 첫 애니메이션을 바닥 레이어에 깔아 둡니다.
            if (_clipNames.Length > 0)
            {
                SpriteTimelineResolver.ClipSchedule schedule = GetSchedule(_clipNames[0]);
                layer.blocks.Add(CreateBlock(SpriteTimelineBlockKind.Clip, _clipNames[0], 0, schedule != null ? schedule.LengthMs : 100));
            }

            _asset.Timelines.Add(timeline);
            MarkEdited();
            SelectTimeline(_asset.Timelines.Count - 1);
            GUIUtility.ExitGUI();
        }

        private void DuplicateTimeline()
        {
            ClearFocus();
            SpriteTimeline source = SelectedTimeline;
            if (source == null)
            {
                return;
            }

            RecordUndo("타임라인 복제");
            SpriteTimeline copy = JsonUtility.FromJson<SpriteTimeline>(JsonUtility.ToJson(source));
            copy.name = MakeUniqueTimelineName((source.name ?? "timeline") + "_copy");
            _asset.Timelines.Insert(_selectedTimeline + 1, copy);
            MarkEdited();
            SelectTimeline(_selectedTimeline + 1);
            GUIUtility.ExitGUI();
        }

        private void RemoveTimeline()
        {
            ClearFocus();
            SpriteTimeline timeline = SelectedTimeline;
            if (timeline == null)
            {
                return;
            }

            if (!EditorUtility.DisplayDialog("타임라인 삭제", $"'{timeline.name}' 을 지울까요? 다시 구우면 이 타임라인이 만든 애니메이션도 시트에서 빠집니다. Undo 로 되돌릴 수 있습니다.", "삭제", "취소"))
            {
                GUIUtility.ExitGUI();
                return;
            }

            RecordUndo("타임라인 삭제");
            _asset.Timelines.RemoveAt(_selectedTimeline);
            MarkEdited();
            SelectTimeline(Mathf.Min(_selectedTimeline, _asset.Timelines.Count - 1));
            GUIUtility.ExitGUI();
        }

        private void RenameTimeline(SpriteTimeline timeline, string newName)
        {
            if (newName == timeline.name)
            {
                return;
            }

            if (newName.Length == 0)
            {
                ShowNotification(new GUIContent("이름을 비울 수 없습니다."));
                return;
            }

            if (GetReservedNames(timeline).Contains(newName))
            {
                ShowNotification(new GUIContent($"'{newName}' 은 이미 있는 타임라인이나 애니메이션 이름입니다."));
                return;
            }

            RecordUndo("타임라인 이름 바꾸기");
            timeline.name = newName;
            MarkEdited();
        }

        //== 타임라인 이름으로 쓸 수 없는 이름: 다른 타임라인 이름과, 이 에셋이 만들지 않은 시트의 애니메이션 이름.
        private HashSet<string> GetReservedNames(SpriteTimeline except)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteTimeline timeline in _asset.Timelines)
            {
                if (timeline != null && timeline != except && !string.IsNullOrEmpty(timeline.name))
                {
                    names.Add(timeline.name);
                }
            }

            if (_asset.Sheet != null)
            {
                foreach (SpriteClip clip in _asset.Sheet.Clips)
                {
                    if (clip != null && !string.IsNullOrEmpty(clip.name) && !_asset.OwnsClip(clip.name))
                    {
                        names.Add(clip.name);
                    }
                }
            }

            return names;
        }

        private string MakeUniqueTimelineName(string name)
        {
            return SpriteEditorGui.MakeUnique(name, GetReservedNames(null));
        }

        private static SpriteTimelineBlock CreateBlock(SpriteTimelineBlockKind kind, string source, int startMs, int durationMs)
        {
            return new SpriteTimelineBlock
            {
                kind = kind,
                source = source,
                startMs = Mathf.Clamp(startMs, 0, MaxMs),
                durationMs = Mathf.Clamp(durationMs, 1, MaxMs),
                clipOffsetMs = 0,
                loopMode = SpriteTimelineLoopMode.FollowClip,
                offset = Vector2Int.zero,
                alignSocket = string.Empty,
            };
        }

        #endregion
    }
}
