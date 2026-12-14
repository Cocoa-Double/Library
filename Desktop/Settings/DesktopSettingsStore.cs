using System;

using Cocoa.Lib.Save;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// DesktopWindowSettings 를 CocoaLib Save 로 저장하고 읽습니다.
    /// </summary>
    /// <remarks>
    /// 게임 세이브와 섞이지 않도록 전용 SaveManager 와 접두사("Cocoa.Lib.Desktop.")를 쓰는 PlayerPrefs 저장소를 둡니다.
    /// 창 위치처럼 자주 바뀌는 값은 MarkDirty 로 모아 기록하고, 앱이 내려가거나 끝날 때 SaveManager 가 보류분을 즉시 기록합니다.
    /// 다른 저장 매체를 쓰려면 생성자에 SaveManager 를 넘기세요. 넘긴 SaveManager 는 Dispose 해도 정리하지 않습니다(직접 만든 것만 정리).
    /// </remarks>
    public sealed class DesktopSettingsStore : IDisposable
    {
        /// <summary>기본 PlayerPrefs 키 접두사.</summary>
        public const string DefaultKeyPrefix = "Cocoa.Lib.Desktop.";

        /// <summary>기본 저장 키.</summary>
        public const string DefaultKey = "WindowSettings";

        private readonly SaveManager _saveManager;
        private readonly bool _ownsSaveManager;
        private readonly string _key;

        /// <param name="saveManager">null 이면 전용 PlayerPrefs 저장소를 만듭니다.</param>
        /// <param name="key">저장 키. 비우면 DefaultKey 입니다.</param>
        public DesktopSettingsStore(SaveManager saveManager = null, string key = null)
        {
            _ownsSaveManager = saveManager == null;
            _saveManager = saveManager ?? new SaveManager(new PlayerPrefsSaveStorage(DefaultKeyPrefix));
            _key = string.IsNullOrEmpty(key) ? DefaultKey : key;
        }

        /// <summary>쓰고 있는 SaveManager.</summary>
        public SaveManager SaveManager
        {
            get { return _saveManager; }
        }

        /// <summary>
        /// 저장된 설정을 읽어 target 에 덮어씁니다. 저장본이 없거나 읽지 못하면 target 을 그대로 두고 false 를 돌려줍니다.
        /// </summary>
        public bool TryLoadInto(DesktopWindowSettings target)
        {
            if (target == null)
            {
                return false;
            }

            LoadResult<DesktopWindowSettings> result = _saveManager.Load<DesktopWindowSettings>(_key);
            if (!result.IsSuccess || result.Value == null)
            {
                return false;
            }

            target.CopyFrom(result.Value);
            target.Sanitize();
            return true;
        }

        /// <summary>저장본이 있는지(읽을 수 있는지와는 별개). 진짜 첫 실행을 가리는 데 씁니다.</summary>
        public bool Exists
        {
            get { return _saveManager.Exists(_key); }
        }

        /// <summary>곧 기록하도록 표시합니다. 끌기처럼 잦은 변경에 씁니다.</summary>
        public void MarkDirty(DesktopWindowSettings settings)
        {
            if (settings != null)
            {
                _saveManager.MarkDirty(_key, settings);
            }
        }

        /// <summary>즉시 기록합니다.</summary>
        public bool Save(DesktopWindowSettings settings)
        {
            return settings != null && _saveManager.Save(_key, settings).IsSuccess;
        }

        /// <summary>저장본을 지웁니다. 다음 실행은 인스펙터 기본값으로 시작합니다.</summary>
        public void Delete()
        {
            _saveManager.Delete(_key);
        }

        /// <summary>직접 만든 SaveManager 를 정리합니다(보류분은 먼저 기록). 생성자에 넘긴 SaveManager 는 건드리지 않습니다.</summary>
        public void Dispose()
        {
            if (_ownsSaveManager)
            {
                _saveManager.Dispose();
            }
        }
    }
}
