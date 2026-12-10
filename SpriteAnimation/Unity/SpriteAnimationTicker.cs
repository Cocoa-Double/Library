using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 모든 스프라이트 애니메이터를 한 곳에서 진행시키는 숨은 컴포넌트입니다. 애니메이터마다 Update 를 두지 않아 개체가 많아도 가볍습니다.
    /// </summary>
    /// <remarks>
    /// 처음 등록될 때 씬 전환에도 남는 숨은 오브젝트를 만듭니다. LateUpdate 에서 돌아, 게임 코드가 Update 에서 부른 Play 가 같은 프레임 화면에 반영됩니다.
    /// 진행 중에 등록된 애니메이터는 다음 프레임부터 진행하고, 진행 중에 해제된 애니메이터는 그 자리에서 빠집니다.
    /// 직접 쓸 일은 없습니다. 메인 스레드에서만 다룹니다.
    /// </remarks>
    [AddComponentMenu("")]
    [DefaultExecutionOrder(1000)]
    public sealed class SpriteAnimationTicker : MonoBehaviour
    {
        #region Static Fields

        private static readonly List<ISpriteAnimationTickable> _items = new List<ISpriteAnimationTickable>();
        private static SpriteAnimationTicker _instance;
        private static bool _isTicking;
        private static bool _hasHoles;

        #endregion

        #region Properties

        /// <summary>등록된 애니메이터 수.</summary>
        public static int Count
        {
            get { return _items.Count; }
        }

        #endregion

        #region Public API

        /// <summary>애니메이터를 등록합니다. 플레이 중이 아니면 무시합니다. 이미 등록돼 있으면 아무것도 하지 않습니다.</summary>
        public static void Register(ISpriteAnimationTickable tickable)
        {
            if (tickable == null || !Application.isPlaying || tickable.TickerIndex >= 0)
            {
                return;
            }

            EnsureInstance();
            tickable.TickerIndex = _items.Count;
            _items.Add(tickable);
        }

        /// <summary>애니메이터를 해제합니다. 등록돼 있지 않으면 아무것도 하지 않습니다.</summary>
        public static void Unregister(ISpriteAnimationTickable tickable)
        {
            if (tickable == null)
            {
                return;
            }

            int index = tickable.TickerIndex;
            tickable.TickerIndex = -1;
            if (index < 0 || index >= _items.Count || !ReferenceEquals(_items[index], tickable))
            {
                return;
            }

            //== 진행 중에는 자리만 비워 두고 끝난 뒤 한 번에 정리합니다. 아니면 마지막 항목을 빈자리로 옮깁니다.
            if (_isTicking)
            {
                _items[index] = null;
                _hasHoles = true;
                return;
            }

            int last = _items.Count - 1;
            if (index != last)
            {
                ISpriteAnimationTickable moved = _items[last];
                _items[index] = moved;
                moved.TickerIndex = index;
            }

            _items.RemoveAt(last);
        }

        #endregion

        #region Unity Messages

        private void LateUpdate()
        {
            //== 사용자 코드가 컴포넌트를 하나 더 붙여도 두 번 진행하지 않습니다.
            if (_instance != this)
            {
                return;
            }

            float deltaTime = Time.deltaTime;
            float unscaledDeltaTime = Time.unscaledDeltaTime;

            _isTicking = true;
            try
            {
                //== 진행 중에 새로 등록된 항목은 이번 프레임에 진행하지 않습니다.
                int count = _items.Count;
                for (int i = 0; i < count; i++)
                {
                    ISpriteAnimationTickable item = _items[i];
                    if (item == null)
                    {
                        continue;
                    }

                    try
                    {
                        item.Tick(deltaTime, unscaledDeltaTime);
                    }
                    catch (Exception exception)
                    {
                        //== 스택과 문제의 오브젝트를 함께 남깁니다. 크래시 리포트 도구도 이 예외를 받습니다.
                        Debug.LogException(exception, item as UnityEngine.Object);
                    }
                }
            }
            finally
            {
                _isTicking = false;
            }

            if (_hasHoles)
            {
                Compact();
            }
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
            }
        }

        #endregion

        #region Private Helpers

        private static void EnsureInstance()
        {
            if (_instance != null)
            {
                return;
            }

            GameObject host = new GameObject("[CocoaLib] SpriteAnimationTicker");
            host.hideFlags = HideFlags.HideInHierarchy | HideFlags.HideInInspector | HideFlags.NotEditable;
            DontDestroyOnLoad(host);
            _instance = host.AddComponent<SpriteAnimationTicker>();
        }

        //== 빈자리를 지우고 남은 항목의 자리 번호를 다시 매깁니다.
        private static void Compact()
        {
            _hasHoles = false;
            int write = 0;
            for (int read = 0; read < _items.Count; read++)
            {
                ISpriteAnimationTickable item = _items[read];
                if (item == null)
                {
                    continue;
                }

                _items[write] = item;
                item.TickerIndex = write;
                write++;
            }

            _items.RemoveRange(write, _items.Count - write);
        }

        #endregion

        #region Initialization

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 등록이 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i] != null)
                {
                    _items[i].TickerIndex = -1;
                }
            }

            _items.Clear();
            _instance = null;
            _isTicking = false;
            _hasHoles = false;
        }

        #endregion
    }
}
