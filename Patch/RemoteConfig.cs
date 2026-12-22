using System;
using System.Collections.Generic;
using System.Globalization;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// 원격 설정 키-값 저장소입니다. 서명이 확인된 매니페스트(인라인 config)와 kind=config 파일의 값만 받아들입니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 값은 출처(source)별 층으로 둡니다. 조회 순서는 config 파일 층(id 순) → 매니페스트 인라인 층 → 코드로 넣은 기본값(<see cref="SetDefault"/>) → 호출할 때 준 기본값입니다.
    /// </para>
    /// <para>
    /// <b>오프라인·재시작</b>: 따로 저장한 값 파일을 믿지 않고, 처음 읽을 때 디스크의 서명된 원본에서 다시 만듭니다. 인라인 층은 부팅 채널에서 마지막으로 받아들인 매니페스트 사본(latest-{채널}.pack — 서명과 묶음),
    /// 파일 층은 config 슬롯의 매니페스트 서명과 그 해시로 확인한 파일입니다(PatchBootOptions 기준, 만료 유예 포함). 서명이 없는 파일을 고쳐 값을 바꿀 수 없고,
    /// 네트워크에 실패하거나 오프라인으로 켜도 마지막으로 검증된 값을 씁니다. 원본이 없거나 확인에 실패하면 내장 기본값입니다. 데이터 패치가 킬 스위치로 꺼져 있으면 파일 층은 올리지 않습니다.
    /// 디스크에서 다시 만들지 못하면(메인 스레드가 아닌 곳에서 처음 조회해 경로를 얻지 못함 등) 그 조회는 기본값으로 답하고, 실패를 저장하지 않아 다음 조회에서 다시 시도합니다.
    /// </para>
    /// <para>
    /// <b>성능</b>: 층이 바뀔 때마다 모든 층과 기본값을 합친 사전 하나를 새로 만들어 참조만 바꿉니다(불변 스냅숏). 조회는 그 사전 하나를 잠금 없이 찾으므로 할당이 없습니다.
    /// 같은 내용으로 다시 적용하면 스냅숏도 Changed 도 만들지 않습니다. 숫자는 InvariantCulture 로 읽고, bool 은 true/false/1/0 을 받습니다.
    /// 읽기는 여러 스레드에서 해도 되고, 바꾸기는 PatchClient 와 RemoteConfigPatchHandler 가 메인 스레드에서 합니다.
    /// </para>
    /// </remarks>
    public static class RemoteConfig
    {
        #region Constants

        /// <summary>매니페스트 인라인 config 층의 이름.</summary>
        public const string ManifestSource = "manifest";

        /// <summary>config 파일 층 이름의 접두사(뒤에 항목 id).</summary>
        public const string FileSourcePrefix = "file:";

        #endregion

        #region Nested Types

        internal sealed class Snapshot
        {
            public SortedDictionary<string, Dictionary<string, string>> Layers;
        }

        #endregion

        #region Static Fields

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        private static SortedDictionary<string, Dictionary<string, string>> _layers;
        private static bool _warnedLoadFailure;

        //== 조회용으로 모든 층과 기본값을 합친 불변 사전. 바뀔 때 통째로 바꿉니다.
        private static volatile Dictionary<string, string> _merged;

        #endregion

        #region Events

        /// <summary>검증된 원격 값이 바뀌면 메인 스레드에서 알립니다.</summary>
        public static event Action Changed;

        #endregion

        #region Public API - Defaults

        /// <summary>내장 기본값을 정합니다. 원격 값이 없을 때 씁니다.</summary>
        public static void SetDefault(string key, string value)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            lock (Gate)
            {
                Defaults[key] = value;
                if (_layers != null)
                {
                    RebuildMerged();
                }
            }
        }

        public static void SetDefault(string key, int value)
        {
            SetDefault(key, value.ToString(CultureInfo.InvariantCulture));
        }

        public static void SetDefault(string key, float value)
        {
            SetDefault(key, value.ToString("R", CultureInfo.InvariantCulture));
        }

        public static void SetDefault(string key, bool value)
        {
            SetDefault(key, value ? "true" : "false");
        }

        #endregion

        #region Public API - Lookup

        /// <summary>값이 원격 또는 기본값으로 있는지.</summary>
        public static bool Contains(string key)
        {
            return TryGetRaw(key, out _);
        }

        /// <summary>문자열 값. 없으면 fallback.</summary>
        public static string GetString(string key, string fallback = null)
        {
            return TryGetRaw(key, out string value) ? value : fallback;
        }

        /// <summary>정수 값. 없거나 읽을 수 없으면 fallback.</summary>
        public static int GetInt(string key, int fallback = 0)
        {
            return TryGetRaw(key, out string value) && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) ? result : fallback;
        }

        /// <summary>실수 값. 없거나 읽을 수 없으면 fallback.</summary>
        public static float GetFloat(string key, float fallback = 0f)
        {
            return TryGetRaw(key, out string value) && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float result) ? result : fallback;
        }

        /// <summary>bool 값(true/false/1/0, 대소문자 무시). 없거나 읽을 수 없으면 fallback.</summary>
        public static bool GetBool(string key, bool fallback = false)
        {
            if (!TryGetRaw(key, out string value) || value == null)
            {
                return fallback;
            }

            string trimmed = value.Trim();
            if (trimmed == "1" || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (trimmed == "0" || string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return fallback;
        }

        /// <summary>층 순서대로 찾아 원문 값을 돌려줍니다. 처음 한 번을 빼면 잠금과 할당이 없습니다.</summary>
        public static bool TryGetRaw(string key, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            Dictionary<string, string> merged = _merged;
            if (merged == null)
            {
                lock (Gate)
                {
                    if (!EnsureLoaded())
                    {
                        //== 이번 조회는 기본값으로만 답하고, 실패는 저장하지 않아 다음 조회에서 다시 읽습니다.
                        return Defaults.TryGetValue(key, out value);
                    }

                    merged = _merged;
                }
            }

            return merged.TryGetValue(key, out value);
        }

        #endregion

        #region Internal API

        //== 검증된 값으로 출처 층 하나를 통째로 바꿉니다. items 가 null 이면 그 층을 지웁니다. 내용이 같으면 아무것도 하지 않습니다.
        internal static void ApplyVerified(string source, IList<PatchConfigItem> items)
        {
            lock (Gate)
            {
                EnsureLoadedOrEmpty();
                Dictionary<string, string> layer = items != null ? ToLayer(items) : null;
                _layers.TryGetValue(source, out Dictionary<string, string> existing);
                if (SameLayer(existing, layer))
                {
                    return;
                }

                if (layer == null)
                {
                    _layers.Remove(source);
                }
                else
                {
                    _layers[source] = layer;
                }

                RebuildMerged();
            }

            RaiseChanged();
        }

        //== 되돌리기용 사본. 층 사전은 바뀔 때 통째로 바꾸므로 얕은 복사로 충분합니다.
        internal static Snapshot TakeSnapshot()
        {
            lock (Gate)
            {
                EnsureLoadedOrEmpty();
                return new Snapshot { Layers = new SortedDictionary<string, Dictionary<string, string>>(_layers, StringComparer.Ordinal) };
            }
        }

        internal static void RestoreSnapshot(Snapshot snapshot)
        {
            lock (Gate)
            {
                _layers = new SortedDictionary<string, Dictionary<string, string>>(snapshot.Layers, StringComparer.Ordinal);
                RebuildMerged();
            }

            RaiseChanged();
        }

        //== 테스트가 메모리 상태를 버립니다. 다음 조회 때 디스크의 서명된 원본에서 다시 만듭니다.
        internal static void ResetForTests()
        {
            lock (Gate)
            {
                _layers = null;
                _merged = null;
                _warnedLoadFailure = false;
                Defaults.Clear();
            }
        }

        #endregion

        #region Private Helpers

        //== 디스크의 서명된 원본으로 층을 만듭니다. 실패하면(경로를 얻지 못함 등) 아무것도 저장하지 않고 false — 다음 조회에서 다시 시도합니다.
        private static bool EnsureLoaded()
        {
            if (_layers != null)
            {
                return true;
            }

            SortedDictionary<string, Dictionary<string, string>> layers = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            try
            {
                LoadSignedLayers(layers);
            }
            catch (Exception e)
            {
                if (!_warnedLoadFailure)
                {
                    _warnedLoadFailure = true;
                    Cocoa.Lib.Util.Log.Warning($"[Patch] 원격 설정을 디스크에서 다시 만들지 못했습니다(다음 조회에서 다시 시도): {e.Message}");
                }

                return false;
            }

            _layers = layers;
            RebuildMerged();
            return true;
        }

        //== 값을 바꾸는 쪽(PatchClient·handler, 메인 스레드)은 층이 있어야 하므로, 디스크에서 만들지 못하면 빈 층에서 시작합니다(이번에 받은 검증된 값이 곧 최신).
        private static void EnsureLoadedOrEmpty()
        {
            if (!EnsureLoaded())
            {
                _layers = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                RebuildMerged();
            }
        }

        //== 서명을 다시 확인한 원본만으로 층을 만듭니다.
        private static void LoadSignedLayers(SortedDictionary<string, Dictionary<string, string>> layers)
        {
            //== 기본 키 목록(Resources)을 아직 읽지 못했으면 서명 확인이 모두 실패해 빈 층이 저장되므로, 로드 실패로 다뤄 다음 조회에서 다시 시도합니다.
            if (!PatchBootOptions.KeysReady())
            {
                throw new InvalidOperationException("공개키 목록(Resources/CocoaPatchTrustStore)을 아직 읽지 못했습니다.");
            }

            string root = PatchBootOptions.ResolveRoot();
            PatchManifest latest = new PatchStateStore(root).ReadVerifiedLatest();
            if (latest?.config != null)
            {
                layers[ManifestSource] = ToLayer(latest.config);
            }

            if (!PatchKillSwitch.IsDataPatchEnabled)
            {
                return;
            }

            PatchCacheSlots slots = new PatchCacheSlots(root);
            PatchValidationResult signed = PatchSlotVerifier.VerifyActiveForBoot(slots, PatchKind.Config, null);
            if (!signed.IsOk)
            {
                return;
            }

            PatchSlotRecord record = slots.ReadActiveRecord(PatchKind.Config);
            for (int i = 0; i < record.entries.Count; i++)
            {
                PatchEntry entry = PatchSlotVerifier.FindSigned(signed.Manifest, PatchKind.Config, record.entries[i]?.id);
                byte[] bytes = PatchSlotVerifier.ReadVerified(slots, PatchKind.Config, entry);
                PatchConfigFile file = bytes != null ? PatchManifestValidator.TryParse<PatchConfigFile>(PatchManifestValidator.DecodeUtf8(bytes)) : null;
                if (file?.items != null)
                {
                    layers[FileSourcePrefix + entry.id] = ToLayer(file.items);
                }
            }
        }

        //== 낮은 우선순위부터 덮어써 합칩니다: 기본값 → 매니페스트 층 → 파일 층(이름 역순, 그래서 이름이 앞인 층이 이김).
        private static void RebuildMerged()
        {
            Dictionary<string, string> merged = new Dictionary<string, string>(Defaults, StringComparer.Ordinal);
            List<string> names = new List<string>(_layers.Keys);
            for (int i = names.Count - 1; i >= 0; i--)
            {
                foreach (KeyValuePair<string, string> pair in _layers[names[i]])
                {
                    merged[pair.Key] = pair.Value;
                }
            }

            _merged = merged;
        }

        private static Dictionary<string, string> ToLayer(IList<PatchConfigItem> items)
        {
            Dictionary<string, string> layer = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] != null && !string.IsNullOrEmpty(items[i].key))
                {
                    layer[items[i].key] = items[i].value;
                }
            }

            return layer;
        }

        private static bool SameLayer(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            if (a == null || b == null)
            {
                return a == b;
            }

            if (a.Count != b.Count)
            {
                return false;
            }

            foreach (KeyValuePair<string, string> pair in a)
            {
                if (!b.TryGetValue(pair.Key, out string other) || !string.Equals(other, pair.Value, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static void RaiseChanged()
        {
            Action handler = Changed;
            if (handler == null)
            {
                return;
            }

            try
            {
                handler();
            }
            catch (Exception e)
            {
                Cocoa.Lib.Util.Log.Error($"[Patch] RemoteConfig.Changed 구독자 예외: {e}");
            }
        }

        #endregion
    }
}
