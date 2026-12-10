using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 시트 안의 이미지 한 장입니다. 이름은 원본 파일 이름이며, 시트를 다시 구워도 같은 이름이면 같은 프레임으로 봅니다.
    /// </summary>
    [Serializable]
    public sealed class SpriteFrame
    {
        [Tooltip("프레임 이름. 원본 파일 이름(확장자 제외)입니다. 애니메이션은 이 이름으로 프레임을 찾습니다.")]
        public string name;

        [Tooltip("시트에서 잘라 낸 스프라이트.")]
        public Sprite sprite;

        [Tooltip("이 프레임의 기준점들. 예: 이펙트 발사 위치, 무기 끝.")]
        public List<SpriteSocket> sockets = new List<SpriteSocket>();

        /// <summary>이름이 같은 기준점. 없으면 null.</summary>
        public SpriteSocket FindSocket(string socketName)
        {
            if (sockets == null || string.IsNullOrEmpty(socketName))
            {
                return null;
            }

            for (int i = 0; i < sockets.Count; i++)
            {
                SpriteSocket socket = sockets[i];
                if (socket != null && string.Equals(socket.name, socketName, StringComparison.Ordinal))
                {
                    return socket;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// 프레임 안의 이름 붙은 기준점입니다. 위치는 스프라이트 피벗에서 떨어진 거리(픽셀)이며, 오른쪽과 위쪽이 양수입니다.
    /// </summary>
    [Serializable]
    public sealed class SpriteSocket
    {
        [Tooltip("기준점 이름. 예: muzzle, weapon_tip")]
        public string name;

        [Tooltip("피벗에서 떨어진 거리(픽셀). 오른쪽, 위쪽이 양수.")]
        public Vector2 position;
    }
}
