using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Reddot
{
    public static partial class ReddotManager
    {
        #region Nested Types

        private sealed class Node
        {
            public readonly string Key;
            public readonly List<Node> Parents = new List<Node>();
            public readonly List<Node> Children = new List<Node>();
            public int SelfCount;
            public int Count;

            //== 부모를 따라 닿는 모든 조상. 같은 조상이 두 번 들어가지 않습니다. 만들 때의 관계 버전이 지금과 다르면 다시 만듭니다.
            public List<Node> Ancestors;
            public int AncestorsVersion;

            //== 묶음 처리 중 알림을 미뤄 둔 레드닷인지와, 처음 미룰 때의 합계. 묶음이 끝날 때 합계가 그대로면 알리지 않습니다.
            public bool IsDirty;
            public int DirtyStartCount;

            //== 묶음 도중 구독자가 붙은 레드닷. 그 구독자는 묶음 중간 값을 받았을 수 있으므로, 처음과 끝 합계가 같아도 묶음이 끝날 때 알립니다.
            public bool ForceNotify;

            //== Recalculate 와 ClearNodes 가 바뀌기 전 합계를 잠시 적어 두는 칸. 레드닷 수만큼의 딕셔너리를 만들지 않기 위해서입니다.
            public int PrevCount;

            //== 순회 표시와 변경 표시. 작업마다 새 번호를 써서, 같은 작업에서 두 번 방문하거나 두 번 기록하지 않습니다. HashSet 할당을 피합니다.
            //== 조상 계산이 변경 기록 도중에 끼어들 수 있어 두 칸을 나눠 둡니다.
            public int VisitStamp;
            public int TouchStamp;

            public Node(string key)
            {
                Key = key;
            }
        }

        //== 구독을 풀면 바로 꺼집니다. 알림 도중 풀린 구독자가 같은 알림의 남은 차례에서 불리지 않게 합니다.
        private sealed class Subscription : IDisposable
        {
            private string _key;
            private readonly Action<int> _handler;
            private readonly int _generation;

            public Subscription(string key, Action<int> handler, int generation)
            {
                _key = key;
                _handler = handler;
                _generation = generation;
            }

            public bool IsActive
            {
                get { return _key != null; }
            }

            public void Dispose()
            {
                if (_key == null)
                {
                    return;
                }

                string key = _key;
                _key = null;

                //== 도메인 리로드를 끈 에디터에서 이전 플레이의 구독 해제가 새 상태를 건드리지 않게 합니다.
                if (_generation == _stateGeneration)
                {
                    Unsubscribe(key, this);
                }
            }

            public void Invoke(int count)
            {
                if (_key != null)
                {
                    _handler(count);
                }
            }
        }

        //== 키 하나의 구독자 목록. 알림 도중에는 풀린 자리를 null 로 비워 두기만 하고, 알림이 모두 끝난 뒤 한꺼번에 당깁니다.
        //== 그래야 알림이 인덱스로 순회하는 동안 순서가 밀려 남은 구독자를 건너뛰지 않습니다.
        private sealed class SubscriberList
        {
            public readonly List<Subscription> Items = new List<Subscription>();

            //== 아직 풀리지 않은 구독자 수. Items 에는 알림 도중 풀린 null 자리가 섞여 있을 수 있습니다.
            public int ActiveCount;

            //== 당길 목록에 이미 올라 있는지 여부.
            public bool NeedsCompact;
        }

        /// <summary>
        /// BeginBatch 가 돌려주는 묶음 범위. using 으로 감싸면 끝날 때 미뤄 둔 알림을 한 번에 보냅니다.
        /// 여러 번 Dispose 해도 한 번만 처리되고, default 값은 아무 일도 하지 않습니다.
        /// </summary>
        public readonly struct BatchScope : IDisposable
        {
            private readonly int _token;

            internal BatchScope(int token)
            {
                _token = token;
            }

            /// <summary>묶음을 끝냅니다. 가장 바깥 묶음이 끝나면 바뀐 레드닷마다 알림을 한 번씩 보냅니다.</summary>
            public void Dispose()
            {
                EndBatch(_token);
            }
        }

        #endregion
    }
}
