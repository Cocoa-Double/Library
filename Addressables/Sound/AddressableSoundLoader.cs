using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Assets;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Sound
{
    /// <summary>
    /// Addressables 에서 AudioClip 을 로드해 SoundManager 에 등록하는 브리지입니다.
    /// 자신이 로드한 키와 라벨, 그리고 그것으로 등록한 클립 ID 만 기억해 두었다가 정확히 그만큼만 해제합니다.
    /// </summary>
    /// <remarks>
    /// 이미 로드했거나 지금 로드 중인 키나 라벨을 다시 요청하면, 기다리지 않고 경고를 남긴 뒤 바로 실패(false 또는 0)를 돌려줍니다.
    /// 다시 로드하려면 먼저 ReleaseKey 나 ReleaseLabel 을 호출하세요.
    /// 해제하면 Addressables 참조와 SoundManager 등록을 함께 지우므로, 같은 ID 로 재생 중이던 소리도 멈춥니다.
    /// <para>
    /// 참조마다 받은 시점의 AssetLoader 세대를 기억했다가 해제할 때 함께 넘깁니다. 그 사이 로더의 ReleaseAll 이 불렸다면 참조 해제는 아무 일도 하지 않습니다.
    /// 이와 별개로 이 브리지의 ReleaseAll 도 자체 세대를 올려, 그 전에 시작된 로드가 끝나면 등록하지 않고 바로 해제합니다.
    /// </para>
    /// <para>
    /// 사용 흐름은 다음과 같습니다.
    /// 1. 인스턴스를 만든다. 2. LoadAndRegisterAsync 나 LoadByLabelAsync 로 로드하고 등록한다.
    /// 3. SoundManager.Play(id) 로 재생한다. 4. 씬을 떠날 때 ReleaseAll 을 호출한다.
    /// </para>
    /// <para>
    /// 로드 실패는 AssetLoader 가 에러 로그로 남기므로 이 클래스는 같은 실패를 다시 기록하지 않습니다. 모든 메서드는 메인 스레드에서 호출해야 합니다.
    /// </para>
    /// </remarks>
    public class AddressableSoundLoader
    {
        #region Nested Types

        private readonly struct KeyRecord
        {
            public readonly string ClipId;
            public readonly int Generation;

            public KeyRecord(string clipId, int generation)
            {
                ClipId = clipId;
                Generation = generation;
            }
        }

        private readonly struct LabelRecord
        {
            public readonly List<string> ClipIds;
            public readonly int Generation;

            public LabelRecord(List<string> clipIds, int generation)
            {
                ClipIds = clipIds;
                Generation = generation;
            }
        }

        #endregion

        #region Fields

        private readonly SoundManager _soundManager;
        private readonly AssetLoader _assetLoader;

        //== Addressables 키 -> 그 키로 등록한 클립 ID 와 참조를 받았을 때의 AssetLoader 세대.
        private readonly Dictionary<string, KeyRecord> _recordByKey = new Dictionary<string, KeyRecord>();

        //== 라벨 -> 그 라벨로 등록한 클립 ID 들과 세대. 해제할 때 SoundManager 등록까지 지우기 위해 기억합니다.
        private readonly Dictionary<string, LabelRecord> _recordByLabel = new Dictionary<string, LabelRecord>();

        //== 로드 중인 키와 라벨. 완료 전에 같은 요청이 또 오면 둘 다 중복 검사를 통과해 참조가 하나 새는 것을 막습니다.
        private readonly HashSet<string> _pendingKeys = new HashSet<string>();
        private readonly HashSet<string> _pendingLabels = new HashSet<string>();

        //== 이 브리지의 ReleaseAll 횟수. AssetLoader 의 세대와는 별개로, 브리지를 비운 뒤에 끝난 로드를 등록하지 않기 위한 값입니다.
        private int _releaseAllCount;

        #endregion

        #region Properties

        /// <summary>대상 SoundManager.</summary>
        public SoundManager SoundManager
        {
            get { return _soundManager; }
        }

        /// <summary>사용 중인 AssetLoader.</summary>
        public AssetLoader AssetLoader
        {
            get { return _assetLoader; }
        }

        /// <summary>이 로더가 로드한 개별 키 수.</summary>
        public int LoadedKeyCount
        {
            get { return _recordByKey.Count; }
        }

        /// <summary>이 로더가 로드한 라벨 수.</summary>
        public int LoadedLabelCount
        {
            get { return _recordByLabel.Count; }
        }

        #endregion

        #region Initialization

        /// <param name="soundManager">대상 SoundManager. null 이면 SoundManager.Default 입니다.</param>
        /// <param name="assetLoader">사용할 로더. null 이면 AssetLoader.Default 입니다.</param>
        /// <exception cref="InvalidOperationException">앱 종료 중이라 SoundManager.Default 를 얻을 수 없을 때.</exception>
        public AddressableSoundLoader(SoundManager soundManager = null, AssetLoader assetLoader = null)
        {
            //== ?? 는 Unity 의 null 비교를 타지 않아 파괴된 SoundManager 를 그대로 통과시키므로 != 로 확인합니다.
            _soundManager = soundManager != null ? soundManager : SoundManager.Default;
            if (_soundManager == null)
            {
                throw new InvalidOperationException("SoundManager 를 얻을 수 없습니다. 앱 종료 중에는 AddressableSoundLoader 를 만들 수 없습니다.");
            }

            _assetLoader = assetLoader ?? AssetLoader.Default;
        }

        #endregion

        #region Public API - Load

        /// <summary>
        /// AudioClip 을 로드해 SoundManager 에 clipId 로 등록합니다.
        /// </summary>
        /// <param name="addressableKey">Addressables 키.</param>
        /// <param name="clipId">SoundManager 에 등록할 ID.</param>
        /// <param name="channel">사운드 채널. Master 는 쓸 수 없습니다.</param>
        /// <param name="defaultVolume">기본 재생 볼륨 (0 ~ 1).</param>
        /// <param name="cancellationToken">취소 토큰.</param>
        /// <returns>
        /// 로드하고 등록했으면 true. 이미 로드했거나 로드 중인 키(기다리지 않음), 같은 ID 가 이미 등록됨, SoundManager 가 파괴됨, 로드 실패면 false 입니다.
        /// </returns>
        public async UniTask<bool> LoadAndRegisterAsync(
            string addressableKey,
            string clipId,
            SoundChannel channel,
            float defaultVolume = 1f,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(addressableKey))
            {
                throw new ArgumentException("Addressables 키가 비어 있습니다.", nameof(addressableKey));
            }

            if (string.IsNullOrEmpty(clipId))
            {
                throw new ArgumentException("clipId 가 비어 있습니다.", nameof(clipId));
            }

            //== RegisterClip 이 Master 에서 예외를 던지므로 로드 전에 막습니다. 로드한 뒤에 막으면 참조를 되돌리는 경로가 하나 더 생깁니다.
            if (channel == SoundChannel.Master)
            {
                throw new ArgumentException("Master 채널에는 클립을 등록할 수 없습니다.", nameof(channel));
            }

            if (!IsSoundManagerAlive())
            {
                return false;
            }

            if (_recordByKey.ContainsKey(addressableKey) || _pendingKeys.Contains(addressableKey))
            {
                Log.Warning($"[AddressableSoundLoader] '{addressableKey}' 는 이미 로드했거나 로드 중이라 건너뜁니다.", LogColor.Yellow);
                return false;
            }

            //== 어차피 등록이 거부될 ID 라면 로드부터 하지 않습니다.
            if (_soundManager.IsClipRegistered(clipId))
            {
                Log.Warning($"[AddressableSoundLoader] '{clipId}' 는 SoundManager 에 이미 등록되어 '{addressableKey}' 로드를 건너뜁니다.", LogColor.Yellow);
                return false;
            }

            int releaseAllCount = _releaseAllCount;
            AudioClip clip;

            _pendingKeys.Add(addressableKey);
            try
            {
                clip = await _assetLoader.LoadAsync<AudioClip>(addressableKey, cancellationToken);
            }
            finally
            {
                _pendingKeys.Remove(addressableKey);
            }

            //== 실패 원인은 AssetLoader 가 기록했습니다.
            if (clip == null)
            {
                return false;
            }

            //== 로드 도중 이 브리지의 ReleaseAll 이 불렸거나 SoundManager 가 파괴됐으면 등록하지 않고 참조를 돌려줍니다.
            //== 로드하는 사이 다른 곳에서 같은 ID 를 등록했다면 RegisterClip 이 false 를 돌려줍니다.
            if (releaseAllCount != _releaseAllCount
                || _soundManager == null
                || !_soundManager.RegisterClip(clipId, channel, clip, defaultVolume))
            {
                _assetLoader.Release<AudioClip>(addressableKey);
                return false;
            }

            //== 결과를 받은 지금의 세대가 이 참조의 세대입니다.
            _recordByKey.Add(addressableKey, new KeyRecord(clipId, _assetLoader.Generation));
            return true;
        }

        /// <summary>
        /// SoundDefinition 의 ID, 채널, 기본 볼륨으로 등록하고 클립만 Addressables 에서 로드합니다.
        /// 클립을 직접 참조하지 않고 Addressables 로 따로 받는 구성에서 씁니다.
        /// </summary>
        public UniTask<bool> LoadAndRegisterAsync(
            string addressableKey,
            SoundDefinition definition,
            CancellationToken cancellationToken = default)
        {
            if (definition == null)
            {
                throw new ArgumentNullException(nameof(definition));
            }

            return LoadAndRegisterAsync(addressableKey, definition.Id, definition.Channel, definition.DefaultVolume, cancellationToken);
        }

        /// <summary>
        /// 라벨에 속한 AudioClip 을 모두 로드해 등록합니다. 클립 ID 는 AudioClip 의 이름입니다.
        /// 이미 같은 ID 가 등록된 클립은 건너뜁니다. 등록된 클립이 하나도 없으면 라벨 참조를 바로 해제합니다.
        /// </summary>
        /// <returns>실제로 등록한 수. 이미 로드했거나 로드 중인 라벨(기다리지 않음), SoundManager 가 파괴됨, 로드 실패면 0 입니다.</returns>
        public async UniTask<int> LoadByLabelAsync(
            string label,
            SoundChannel channel,
            float defaultVolume = 1f,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(label))
            {
                throw new ArgumentException("라벨이 비어 있습니다.", nameof(label));
            }

            if (channel == SoundChannel.Master)
            {
                throw new ArgumentException("Master 채널에는 클립을 등록할 수 없습니다.", nameof(channel));
            }

            if (!IsSoundManagerAlive())
            {
                return 0;
            }

            //== 중복 검사는 로드 전에 합니다. 로드 후에 거부하면 방금 잡은 라벨 참조가 그대로 남습니다.
            if (_recordByLabel.ContainsKey(label) || _pendingLabels.Contains(label))
            {
                Log.Warning($"[AddressableSoundLoader] 라벨 '{label}' 은 이미 로드했거나 로드 중이라 건너뜁니다.", LogColor.Yellow);
                return 0;
            }

            int releaseAllCount = _releaseAllCount;
            IReadOnlyList<AudioClip> clips;

            _pendingLabels.Add(label);
            try
            {
                clips = await _assetLoader.LoadByLabelAsync<AudioClip>(label, cancellationToken);
            }
            finally
            {
                _pendingLabels.Remove(label);
            }

            //== 실패 원인은 AssetLoader 가 기록했습니다.
            if (clips == null)
            {
                return 0;
            }

            if (releaseAllCount != _releaseAllCount || _soundManager == null)
            {
                _assetLoader.ReleaseByLabel<AudioClip>(label);
                return 0;
            }

            List<string> clipIds = new List<string>(clips.Count);
            for (int i = 0; i < clips.Count; i++)
            {
                AudioClip clip = clips[i];
                if (clip == null)
                {
                    continue;
                }

                //== clip.name 은 부를 때마다 새 문자열을 만들므로 한 번만 읽습니다.
                string clipId = clip.name;
                if (_soundManager.RegisterClip(clipId, channel, clip, defaultVolume))
                {
                    clipIds.Add(clipId);
                }
            }

            if (clipIds.Count == 0)
            {
                Log.Warning($"[AddressableSoundLoader] 라벨 '{label}' 에서 등록한 클립이 없어 바로 해제합니다.", LogColor.Yellow);
                _assetLoader.ReleaseByLabel<AudioClip>(label);
                return 0;
            }

            _recordByLabel.Add(label, new LabelRecord(clipIds, _assetLoader.Generation));
            return clipIds.Count;
        }

        #endregion

        #region Public API - Release

        /// <summary>
        /// 이 로더가 로드한 키와 라벨을 모두 해제하고 SoundManager 등록도 지웁니다.
        /// 로드 중이던 요청은 끝나는 즉시 해제되고 등록되지 않습니다.
        /// </summary>
        public void ReleaseAll()
        {
            _releaseAllCount++;

            //== 지역 복사본을 만들고 원본을 먼저 비운 뒤 해제합니다. 해제 중 SoundStopped 구독자가 이 브리지로 다시 로드해도 순회가 깨지지 않습니다.
            KeyValuePair<string, KeyRecord>[] keys = new KeyValuePair<string, KeyRecord>[_recordByKey.Count];
            ((ICollection<KeyValuePair<string, KeyRecord>>)_recordByKey).CopyTo(keys, 0);
            _recordByKey.Clear();

            KeyValuePair<string, LabelRecord>[] labels = new KeyValuePair<string, LabelRecord>[_recordByLabel.Count];
            ((ICollection<KeyValuePair<string, LabelRecord>>)_recordByLabel).CopyTo(labels, 0);
            _recordByLabel.Clear();

            for (int i = 0; i < keys.Length; i++)
            {
                ReleaseKeyRecord(keys[i].Key, keys[i].Value);
            }

            for (int i = 0; i < labels.Length; i++)
            {
                ReleaseLabelRecord(labels[i].Key, labels[i].Value);
            }
        }

        /// <summary>키 하나를 해제하고 그 클립의 SoundManager 등록도 지웁니다.</summary>
        /// <returns>이 로더가 로드한 키였으면 true.</returns>
        public bool ReleaseKey(string addressableKey)
        {
            if (string.IsNullOrEmpty(addressableKey) || !_recordByKey.Remove(addressableKey, out KeyRecord record))
            {
                return false;
            }

            ReleaseKeyRecord(addressableKey, record);
            return true;
        }

        /// <summary>라벨 하나를 해제하고 그 라벨로 등록한 클립도 모두 지웁니다.</summary>
        /// <returns>이 로더가 로드한 라벨이었으면 true.</returns>
        public bool ReleaseLabel(string label)
        {
            if (string.IsNullOrEmpty(label) || !_recordByLabel.Remove(label, out LabelRecord record))
            {
                return false;
            }

            ReleaseLabelRecord(label, record);
            return true;
        }

        #endregion

        #region Public API - Query

        /// <summary>이 로더로 로드한 키인지 확인합니다.</summary>
        public bool HasLoadedKey(string addressableKey)
        {
            return !string.IsNullOrEmpty(addressableKey) && _recordByKey.ContainsKey(addressableKey);
        }

        /// <summary>이 로더로 로드한 라벨인지 확인합니다.</summary>
        public bool HasLoadedLabel(string label)
        {
            return !string.IsNullOrEmpty(label) && _recordByLabel.ContainsKey(label);
        }

        #endregion

        #region Private Helpers

        //== 씬 정리나 앱 종료로 SoundManager 가 먼저 파괴됐으면 로드해도 등록할 곳이 없으므로 다운로드를 시작하지 않습니다.
        private bool IsSoundManagerAlive()
        {
            if (_soundManager != null)
            {
                return true;
            }

            Log.Warning("[AddressableSoundLoader] SoundManager 가 파괴되어 로드하지 않습니다.", LogColor.Yellow);
            return false;
        }

        //== 등록을 먼저 지워 재생 중인 소리를 멈춘 뒤 클립 참조를 내립니다.
        private void ReleaseKeyRecord(string addressableKey, KeyRecord record)
        {
            UnregisterClip(record.ClipId);
            _assetLoader.Release(AssetCacheKey.ForAsset<AudioClip>(addressableKey), record.Generation);
        }

        private void ReleaseLabelRecord(string label, LabelRecord record)
        {
            for (int i = 0; i < record.ClipIds.Count; i++)
            {
                UnregisterClip(record.ClipIds[i]);
            }

            _assetLoader.Release(AssetCacheKey.ForLabel<AudioClip>(label), record.Generation);
        }

        //== 앱 종료나 씬 정리로 SoundManager 가 먼저 파괴됐을 수 있습니다. 그때는 등록 해제를 건너뛰고 참조만 돌려줍니다.
        private void UnregisterClip(string clipId)
        {
            if (_soundManager != null)
            {
                _soundManager.UnregisterClip(clipId);
            }
        }

        #endregion
    }
}
