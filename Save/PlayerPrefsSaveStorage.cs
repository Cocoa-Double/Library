using System;
using System.Collections.Generic;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Save
{
    /// <summary>
    /// PlayerPrefs 에 저장하는 가벼운 저장소입니다. 설정값이나 플래그처럼 작은 데이터에 씁니다.
    /// </summary>
    /// <remarks>
    /// 쓰기의 원자성은 PlayerPrefs 구현에 맡기므로 진행도 같은 본 세이브에는 FileSaveStorage 를 씁니다.
    /// PlayerPrefs 에는 키를 나열하는 API 가 없어 GetAllKeys 를 위해 키 목록을 별도 키(접두어 + "__keys__")에 함께 보관합니다.
    /// <para>
    /// 키 목록은 접두어마다 하나를 모든 인스턴스가 함께 씁니다. 같은 접두어로 인스턴스를 여럿 만들어도 서로의 목록을 덮어쓰지 않습니다.
    /// 서로 다른 데이터 묶음을 나누려면 접두어를 달리하세요. 한 접두어가 다른 접두어로 시작하면 실제 키가 겹칠 수 있으니 피하세요.
    /// </para>
    /// </remarks>
    public sealed class PlayerPrefsSaveStorage : ISaveStorage
    {
        #region Nested Types

        //== 한 접두어의 키 목록. 같은 접두어의 인스턴스가 모두 이 객체 하나를 씁니다.
        private sealed class Manifest
        {
            public readonly List<string> Keys = new List<string>();
            public readonly HashSet<string> KeySet = new HashSet<string>(StringComparer.Ordinal);
        }

        #endregion

        #region Constants

        /// <summary>접두어를 지정하지 않았을 때 쓰는 기본 접두어. SaveManager.Light 가 씁니다.</summary>
        public const string DefaultKeyPrefix = "Cocoa.Lib.Save.";

        private const string ManifestSuffix = "__keys__";
        private const char ManifestSeparator = '\n';

        #endregion

        #region Static Fields

        //== 키 목록을 인스턴스마다 들고 있으면, 나중에 쓴 인스턴스가 자기 목록으로 저장된 목록을 덮어써 다른 인스턴스가 더한 키가 사라집니다.
        //== PlayerPrefs 는 프로세스에 하나뿐이므로 목록도 접두어마다 하나만 둡니다. PlayerPrefs 는 메인 스레드에서만 쓰므로 잠그지 않습니다.
        private static readonly Dictionary<string, Manifest> _manifestByPrefix = new Dictionary<string, Manifest>(StringComparer.Ordinal);

        #endregion

        #region Fields

        private readonly string _keyPrefix;
        private readonly string _manifestKey;

        #endregion

        #region Properties

        /// <summary>PlayerPrefs 에 실제로 쓰는 키 앞에 붙는 접두어.</summary>
        public string KeyPrefix
        {
            get { return _keyPrefix; }
        }

        #endregion

        #region Constructors

        /// <param name="keyPrefix">PlayerPrefs 키 앞에 붙일 접두어. null 이나 빈 문자열이면 DefaultKeyPrefix 를 씁니다. 이미 저장한 데이터를 읽으려면 저장할 때와 같은 접두어를 넘기세요.</param>
        public PlayerPrefsSaveStorage(string keyPrefix = null)
        {
            _keyPrefix = string.IsNullOrEmpty(keyPrefix) ? DefaultKeyPrefix : keyPrefix;
            _manifestKey = _keyPrefix + ManifestSuffix;
        }

        #endregion

        #region Public API

        public bool Exists(string key)
        {
            return IsValidKey(key) && PlayerPrefs.HasKey(_keyPrefix + key);
        }

        public bool Write(string key, string data)
        {
            if (!IsValidKey(key))
            {
                Log.Error($"[PlayerPrefsSaveStorage] '{key}' 는 쓸 수 없는 키입니다. 비어 있거나 줄바꿈을 포함할 수 없습니다.", LogColor.Red);
                return false;
            }

            PlayerPrefs.SetString(_keyPrefix + key, data ?? string.Empty);

            Manifest manifest = GetManifest();
            if (manifest.KeySet.Add(key))
            {
                manifest.Keys.Add(key);
                WriteManifest(manifest);
            }

            PlayerPrefs.Save();
            return true;
        }

        public bool TryRead(string key, out string data)
        {
            if (IsValidKey(key) && PlayerPrefs.HasKey(_keyPrefix + key))
            {
                data = PlayerPrefs.GetString(_keyPrefix + key);
                return true;
            }

            data = null;
            return false;
        }

        public bool Delete(string key)
        {
            if (!Exists(key))
            {
                return false;
            }

            PlayerPrefs.DeleteKey(_keyPrefix + key);

            Manifest manifest = GetManifest();
            if (manifest.KeySet.Remove(key))
            {
                manifest.Keys.Remove(key);
                WriteManifest(manifest);
            }

            PlayerPrefs.Save();
            return true;
        }

        public IReadOnlyList<string> GetAllKeys()
        {
            //== 내부 목록을 그대로 넘기면 호출자가 순회하는 중에 Write/Delete 가 목록을 바꿀 수 있어 복사본을 줍니다.
            return new List<string>(GetManifest().Keys);
        }

        public void DeleteAll()
        {
            Manifest manifest = GetManifest();
            for (int i = 0; i < manifest.Keys.Count; i++)
            {
                PlayerPrefs.DeleteKey(_keyPrefix + manifest.Keys[i]);
            }

            manifest.Keys.Clear();
            manifest.KeySet.Clear();
            PlayerPrefs.DeleteKey(_manifestKey);
            PlayerPrefs.Save();
        }

        #endregion

        #region Private Helpers

        //== 매번 PlayerPrefs 에서 목록 문자열을 읽어 나누지 않도록 접두어마다 처음 한 번만 읽어 둡니다.
        //== 인스턴스에 목록을 붙잡아 두지 않고 매번 공용 사전에서 찾습니다. 그래야 ResetStatics 뒤에 살아남은 인스턴스도 새 인스턴스와 같은 목록을 씁니다.
        private Manifest GetManifest()
        {
            if (!_manifestByPrefix.TryGetValue(_keyPrefix, out Manifest manifest))
            {
                manifest = LoadManifest(_manifestKey);
                _manifestByPrefix[_keyPrefix] = manifest;
            }

            return manifest;
        }

        private static Manifest LoadManifest(string manifestKey)
        {
            Manifest manifest = new Manifest();

            string raw = PlayerPrefs.GetString(manifestKey, string.Empty);
            if (string.IsNullOrEmpty(raw))
            {
                return manifest;
            }

            string[] parts = raw.Split(ManifestSeparator);
            for (int i = 0; i < parts.Length; i++)
            {
                if (!string.IsNullOrEmpty(parts[i]) && manifest.KeySet.Add(parts[i]))
                {
                    manifest.Keys.Add(parts[i]);
                }
            }

            return manifest;
        }

        private void WriteManifest(Manifest manifest)
        {
            PlayerPrefs.SetString(_manifestKey, string.Join(ManifestSeparator.ToString(), manifest.Keys));
        }

        private static bool IsValidKey(string key)
        {
            //== 목록을 줄바꿈으로 구분해 저장하므로 줄바꿈이 든 키는 목록을 깨뜨립니다.
            return !string.IsNullOrEmpty(key) && key.IndexOf(ManifestSeparator) < 0;
        }

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 목록이 남으면, 그 사이 에디터에서 지운 PlayerPrefs 와 어긋납니다.
        //== 비운 뒤에는 남아 있던 인스턴스와 새 인스턴스 모두 다음 접근에서 PlayerPrefs 를 다시 읽어 같은 목록을 씁니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _manifestByPrefix.Clear();
        }

        #endregion
    }
}
