using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>타임라인 블록이 무엇을 보여 주는지.</summary>
    public enum SpriteTimelineBlockKind
    {
        /// <summary>시트의 애니메이션을 시간에 맞춰 재생합니다.</summary>
        [InspectorName("애니메이션")]
        Clip,

        /// <summary>시트의 프레임 하나를 블록 길이 동안 보여 줍니다.</summary>
        [InspectorName("프레임")]
        Frame
    }

    /// <summary>애니메이션 블록이 애니메이션보다 길 때 어떻게 할지.</summary>
    public enum SpriteTimelineLoopMode
    {
        /// <summary>애니메이션의 반복 설정을 따릅니다. 반복이면 처음부터 다시, 아니면 마지막 프레임에 멈춥니다.</summary>
        [InspectorName("애니메이션 설정 따르기")]
        FollowClip,

        /// <summary>끝나면 처음부터 다시 재생합니다.</summary>
        [InspectorName("반복")]
        Loop,

        /// <summary>끝나면 마지막 프레임에 멈춰 있습니다.</summary>
        [InspectorName("마지막 프레임 유지")]
        Hold
    }

    /// <summary>
    /// 시트의 애니메이션과 프레임을 레이어로 겹쳐 새 애니메이션 하나를 만드는 타임라인입니다. 이름이 구운 결과 애니메이션의 이름이 됩니다.
    /// </summary>
    /// <remarks>
    /// 시간은 모두 밀리초(정수)입니다. 굽기는 에디터의 타임라인 창이 하며, 결과는 시트의 평범한 프레임과 애니메이션이라 재생 코드는 타임라인을 알지 못합니다.
    /// 인스펙터의 + 로 추가한 요소는 초기값이 실행되지 않으므로 0, false, null 이어도 동작하도록 정했습니다.
    /// </remarks>
    [Serializable]
    public sealed class SpriteTimeline
    {
        [Tooltip("타임라인 이름. 구운 결과 애니메이션의 이름이 됩니다.")]
        public string name;

        [Tooltip("구운 애니메이션을 반복할지.")]
        public bool loop = true;

        [Tooltip("타임라인 길이(ms). 0 이하면 마지막 블록이 끝나는 시각입니다.")]
        public int lengthMs;

        [Tooltip("레이어 목록. 0 번이 맨 아래입니다.")]
        public List<SpriteTimelineLayer> layers = new List<SpriteTimelineLayer>();
    }

    /// <summary>타임라인의 레이어 하나입니다. 블록이 시간 순서와 상관없이 들어 있고, 같은 시각에 겹치면 목록에서 뒤에 있는 블록이 보입니다.</summary>
    [Serializable]
    public sealed class SpriteTimelineLayer
    {
        [Tooltip("레이어 이름. 표시용입니다.")]
        public string name;

        [Tooltip("켜면 미리보기와 굽기에서 이 레이어를 뺍니다.")]
        public bool muted;

        [Tooltip("이 레이어의 블록.")]
        public List<SpriteTimelineBlock> blocks = new List<SpriteTimelineBlock>();
    }

    /// <summary>레이어 위의 블록 하나입니다. 시작 시각부터 길이 동안 애니메이션이나 프레임을 보여 줍니다.</summary>
    [Serializable]
    public sealed class SpriteTimelineBlock
    {
        [Tooltip("애니메이션을 재생할지, 프레임 하나를 보여 줄지.")]
        public SpriteTimelineBlockKind kind;

        [Tooltip("시트의 애니메이션 이름(Kind 가 애니메이션) 또는 프레임 이름(Kind 가 프레임).")]
        public string source;

        [Tooltip("시작 시각(ms).")]
        public int startMs;

        [Tooltip("길이(ms). 0 이하면 이 블록은 쓰이지 않습니다.")]
        public int durationMs = 100;

        [Tooltip("애니메이션을 처음이 아닌 이 시각(ms)부터 재생합니다. 애니메이션 블록에만 쓰입니다.")]
        public int clipOffsetMs;

        [Tooltip("블록이 애니메이션보다 길 때 어떻게 할지. 애니메이션 블록에만 쓰입니다.")]
        public SpriteTimelineLoopMode loopMode;

        [Tooltip("그릴 위치를 옮길 거리(픽셀). 오른쪽, 위쪽이 양수.")]
        public Vector2Int offset;

        [Tooltip("이 이름의 기준점이 아래 레이어의 같은 기준점과 겹치도록 옮깁니다. 비우면 맞추지 않습니다.")]
        public string alignSocket;

        /// <summary>끝 시각(ms). 길이가 0 이하면 시작 시각과 같습니다.</summary>
        public int EndMs
        {
            get { return startMs + Mathf.Max(0, durationMs); }
        }
    }
}
