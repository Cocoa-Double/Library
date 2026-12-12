using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Event
{
    /// <summary>
    /// GameObject 수명에 구독 토큰을 묶어두는 내부 컴포넌트.
    /// EventBus.SubscribeFor 가 대상 GameObject에 알아서 붙이므로 직접 추가할 일은 없다.
    /// </summary>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    internal sealed class EventSubscriptionBinder : MonoBehaviour
    {
        #region Fields

        //== 이미 해제된 토큰을 걸러낼 때 쓴다. 캡처가 없어 한 번만 만들어 둔다.
        private static readonly Predicate<EventBus.SubscriptionToken> IsDisposedToken = token => token.IsDisposed;

        //== 정리를 시도할 최소 개수.
        private const int MinPruneThreshold = 8;

        private readonly List<EventBus.SubscriptionToken> _tokens = new List<EventBus.SubscriptionToken>();

        //== 토큰 수가 이 값에 닿으면 이미 해제된 토큰을 걸러낸다.
        //== 정리 후 살아 있는 수의 2배로 다시 잡아, 정리 비용이 추가 1회당 상수로 나뉘게 한다.
        private int _pruneThreshold = MinPruneThreshold;

        #endregion

        #region Public API

        public void Bind(EventBus.SubscriptionToken token)
        {
            if (token == null)
            {
                return;
            }

            //== 같은 owner 에서 구독과 개별 Dispose 를 반복하면(OnEnable/OnDisable 등) 해제된 토큰이 쌓여 목록이 끝없이 자란다.
            if (_tokens.Count >= _pruneThreshold)
            {
                _tokens.RemoveAll(IsDisposedToken);
                _pruneThreshold = Math.Max(MinPruneThreshold, _tokens.Count * 2);
            }

            _tokens.Add(token);
        }

        #endregion

        #region Unity Messages

        private void OnDestroy()
        {
            for (int i = 0; i < _tokens.Count; i++)
            {
                _tokens[i].Dispose();
            }

            _tokens.Clear();
        }

        #endregion
    }
}
