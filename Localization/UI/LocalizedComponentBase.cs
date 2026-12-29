using System;
using UnityEngine;

using Cocoa.Lib.Util;

#if !COCOALIB_LOCALIZATION_PRELOAD
#if COCOALIB_UNITASK
using LocalizationTask = Cysharp.Threading.Tasks.UniTask;
#else
using LocalizationTask = System.Threading.Tasks.Task;
#endif
#endif

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 현지화 문자열로 글자를 채우는 UI 컴포넌트(AutoLocalizedText, AutoLocalizedDropdown)의 공통 뼈대입니다. 언어 알림 등록, 다시 적용할지 판단, 늦은 결과 버리기, 한 번만 남기는 오류 기록을 맡습니다.
    /// </summary>
    /// <remarks>
    /// 적용 시점은 켜질 때(마지막으로 적용한 언어와 항목이 지금과 다를 때)와 언어가 적용될 때입니다. Localizer 가 준비되기 전에는 아무것도 하지 않습니다.
    /// 미리 캐싱 모드에서는 ApplySync 로 그 자리에서 채우고, 필요할 때 조회 모드에서는 요청 번호를 붙여 ApplyAsync 를 기다리지 않고 돌립니다.
    /// 파생 클래스는 결과가 오면 TryFinishRequest 로 더 새 요청이 생겼거나 꺼졌거나 파괴됐는지 확인한 뒤 적용합니다.
    /// 추상 멤버가 private protected 라 라이브러리 밖에서는 상속할 수 없습니다.
    /// </remarks>
    public abstract class LocalizedComponentBase : MonoBehaviour, ILocalizedTarget
    {
        #region Fields

        //== Localizer 대상 목록 안의 자리. Localizer 만 바꿉니다.
        private int _targetIndex = -1;

        //== 마지막으로 적용한 언어 코드(Localizer.AvailableCodes 의 같은 문자열 인스턴스)와 그 뒤로 항목·인자가 바뀌었는지.
        private string _appliedCode;
        private bool _isDirty = true;

        //== 필요할 때 조회 모드의 늦은 결과를 버리기 위한 요청 번호와, 결과를 기다리는 중인지.
        private int _requestId;
        private bool _isPending;

        private bool _hasLoggedError;

        #endregion

        #region Abstract Members

        //== 로그 머리. 예: "[AutoLocalizedText]"
        private protected abstract string LogTag { get; }

        //== 채울 대상 컴포넌트(TMP_Text, TMP_Dropdown)를 찾았는지.
        private protected abstract bool HasTarget { get; }

        //== 채울 항목이 있는지. 없으면 글자를 건드리지 않고 적용한 것으로 칩니다.
        private protected abstract bool HasContent { get; }

        //== 언어 알림을 받아 다시 적용하기 바로 전에 부릅니다(드롭다운은 펼쳐진 목록을 닫음).
        private protected virtual void OnBeforeLanguageApplied()
        {
        }

#if COCOALIB_LOCALIZATION_PRELOAD
        //== 그 자리에서 조회해 채웁니다. 예외는 안에서 잡아 LogErrorOnce 로 남깁니다. 끝나면 기반 클래스가 적용한 것으로 칩니다.
        private protected abstract void ApplySync();
#else
        //== 조회를 시작하고 결과를 기다려 채웁니다. 모든 예외를 안에서 잡습니다. 결과를 적용하기 전에 TryFinishRequest 로 확인하고, 적용했으면 MarkApplied(code) 를 부릅니다.
        //== 첫 await 전까지는 동기로 돌므로 항목·인자는 시작할 때의 값을 읽습니다.
        private protected abstract LocalizationTask ApplyAsync(int requestId, string code);
#endif

        #endregion

        #region ILocalizedTarget

        int ILocalizedTarget.TargetIndex
        {
            get { return _targetIndex; }
            set { _targetIndex = value; }
        }

        void ILocalizedTarget.OnLanguageApplied(bool initialized)
        {
            _isDirty = true;

            //== 알림을 도는 사이 꺼져 목록에서 빠졌으면 조회하지 않고, 다시 켜질 때 적용합니다.
            if (_targetIndex < 0)
            {
                return;
            }

            OnBeforeLanguageApplied();
            Apply();
        }

        #endregion

        #region Unity Messages

        private void OnEnable()
        {
            Localizer.RegisterTarget(this);
            if (_isDirty || !ReferenceEquals(_appliedCode, Localizer.CurrentCode))
            {
                Apply();
            }
        }

        private void OnDisable()
        {
            Localizer.UnregisterTarget(this);

            //== 기다리던 결과는 버리고, 다시 켜질 때 새로 조회하게 합니다.
            _requestId++;
            if (_isPending)
            {
                _isPending = false;
                _isDirty = true;
            }
        }

#if UNITY_EDITOR
        //== 플레이 중 인스펙터에서 항목을 바꾸면 다음 적용 때 반영되게 표시만 합니다.
        private void OnValidate()
        {
            _isDirty = true;
        }
#endif

        #endregion

        #region Protected Helpers

        //== 다시 적용하도록 표시하고, 켜져 있으면 바로 적용합니다(꺼져 있으면 켜질 때).
        private protected void MarkDirtyAndApply()
        {
            _isDirty = true;
            if (isActiveAndEnabled)
            {
                Apply();
            }
        }

        //== 결과가 지금 요청의 것이면 기다림을 끝내고 true 입니다. 더 새 요청이 생겼거나 꺼졌거나 파괴됐으면 false(결과를 버림)입니다.
        private protected bool TryFinishRequest(int requestId)
        {
            if (this == null || requestId != _requestId)
            {
                return false;
            }

            _isPending = false;
            return true;
        }

        private protected void MarkApplied(string code)
        {
            _appliedCode = code;
            _isDirty = false;
        }

        private protected void LogErrorOnce(Exception e)
        {
            if (_hasLoggedError)
            {
                return;
            }

            _hasLoggedError = true;

            //== 파괴된 뒤에 도착한 예외일 수 있어 name 을 바로 읽지 않습니다(파괴된 오브젝트의 name 은 예외를 던집니다).
            string objectName = this != null ? name : "(destroyed)";
            Log.Error($"{LogTag} '{objectName}' 문자열 조회 중 예외 발생: {e}");
        }

        #endregion

        #region Private Helpers

        private void Apply()
        {
            //== 준비 전에는 아무것도 하지 않습니다. 초기화가 끝나 첫 언어가 적용되면 Localizer 가 다시 부릅니다.
            if (!Localizer.IsReady || !HasTarget)
            {
                return;
            }

            if (!HasContent)
            {
                //== 채울 항목이 없으면 글자를 건드리지 않습니다. 기다리던 이전 결과도 버립니다.
                _requestId++;
                _isPending = false;
                MarkApplied(Localizer.CurrentCode);
                return;
            }

#if COCOALIB_LOCALIZATION_PRELOAD
            ApplySync();

            //== 찾지 못해도 적용한 것으로 칩니다. 같은 언어에서 다시 켜질 때마다 같은 누락을 다시 찾지 않기 위해서입니다(Refresh 로 강제할 수 있음).
            MarkApplied(Localizer.CurrentCode);
#else
            int requestId = ++_requestId;
            _isPending = true;
            AsyncCompat.Forget(ApplyAsync(requestId, Localizer.CurrentCode));
#endif
        }

        #endregion
    }
}
