using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 이름 붙은 애니메이션 하나입니다. 시트의 프레임을 이름으로 골라 순서대로 나열합니다.
    /// </summary>
    /// <remarks>
    /// 프레임마다 길이(Duration, 프레임 단위)를 줄 수 있어 특정 프레임만 오래 멈추게 할 수 있습니다. 실제 시간은 Duration / Fps 초입니다.
    /// 이벤트는 프레임에 붙어 있어 프레임 순서를 바꾸면 함께 옮겨 갑니다.
    /// </remarks>
    [Serializable]
    public sealed class SpriteClip
    {
        [Tooltip("애니메이션 이름. Play(\"attack\") 처럼 이 이름으로 재생합니다.")]
        public string name;

        [Tooltip("초당 프레임 수. 0 이하면 시트의 기본 FPS 를 씁니다.")]
        public float fps;

        [Tooltip("인스펙터의 자동 재생과 미리보기에서 반복할지. 코드에서는 Play 의 loop 인자가 우선합니다. + 로 새로 추가하면 꺼진 상태일 수 있습니다.")]
        public bool loop = true;

        [Tooltip("켜면 끝까지 간 뒤 거꾸로 돌아옵니다(0,1,2,3,2,1). 한 바퀴가 왕복 전체입니다.")]
        public bool pingPong;

        [Tooltip("재생할 프레임 순서.")]
        public List<SpriteClipFrame> frames = new List<SpriteClipFrame>();
    }

    /// <summary>애니메이션 안의 프레임 한 칸과 그 칸에 붙은 이벤트입니다.</summary>
    [Serializable]
    public sealed class SpriteClipFrame
    {
        [Tooltip("시트의 프레임 이름.")]
        public string frame;

        [Tooltip("이 칸의 길이(프레임 단위). 2 면 두 프레임 동안 멈춥니다. 0 이하면 1 로 보고, 1/100 보다 짧게는 줄지 않습니다.")]
        public float duration = 1f;

        [Tooltip("이 칸이 보이기 시작할 때 발생할 이벤트.")]
        public List<SpriteEventKey> events = new List<SpriteEventKey>();
    }

    /// <summary>프레임에 붙은 이벤트 정의입니다.</summary>
    [Serializable]
    public sealed class SpriteEventKey
    {
        [Tooltip("이벤트 이름. 예: hit, footstep")]
        public string name;

        public int intValue;

        public float floatValue;

        public string stringValue;
    }
}
