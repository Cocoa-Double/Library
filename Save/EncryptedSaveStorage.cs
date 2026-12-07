using System;
using System.Collections.Generic;
using System.Text;

using Cocoa.Lib.Security;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Save
{
    /// <summary>
    /// 다른 저장소를 감싸, 쓸 때 암호화하고 읽을 때 고쳐지지 않았는지 확인한 뒤 풉니다. FileSaveStorage, PlayerPrefsSaveStorage 어느 쪽에도 씌울 수 있습니다.
    /// </summary>
    /// <remarks>
    /// <code>
    /// var keys = new DerivedSaveKeyProvider(AppSecret, () => SteamId);
    /// SaveManager.Default.Configure(storage: new EncryptedSaveStorage(new FileSaveStorage(), keys));
    /// </code>
    /// 암호화는 <see cref="AuthenticatedCipher"/> 를 씁니다. 세이브 키 이름을 서명에 넣으므로, 한 키의 파일을 다른 키 자리에 복사해도 열리지 않습니다.
    /// 저장 매체에는 Base64 문자열로 들어가 원문보다 약 3분의 1 커집니다.
    /// <para>
    /// 본 데이터가 열리지 않으면 감싼 저장소의 백업(ISaveBackupStorage)으로 한 번 더 시도합니다. 둘 다 열리지 않으면 IntegrityFailed 를 알리고 읽기에 실패합니다.
    /// 이때 SaveManager.Load 는 데이터가 있는데 읽지 못했으므로 SaveStatus.Failed 를 돌려줍니다. 새 데이터로 덮어쓰지 말고 IntegrityFailed 에서 대응을 정하세요.
    /// 디스크 손상과 사용자 조작은 구분되지 않습니다. 둘 다 "내용이 서명과 맞지 않음"입니다.
    /// </para>
    /// <para>
    /// 키를 받을 수 없으면(계정이 아직 준비되지 않음) 쓰기와 읽기 모두 실패하고 IntegrityFailed 는 알리지 않습니다.
    /// </para>
    /// <para>
    /// 게스트 계정을 정식 계정에 연동하는 것처럼 소유자가 바뀌면 키도 바뀌어 기존 세이브가 열리지 않습니다. 이때는 이전 소유자의 키 공급자를 fallbackKeyProvider 로 넘기세요.
    /// 기본 키로 열리지 않는 데이터를 이전 키로 열고, 다음 저장부터 기본 키로 다시 암호화합니다.
    /// </para>
    /// <para>
    /// 암호화하지 않던 게임에 도입할 때는 allowPlaintextRead 를 켜면 기존 평문 세이브를 읽고, 다음 저장부터 암호화합니다.
    /// 평문은 JSON 처럼 '{' 나 '[' 로 시작하는 데이터만 받아들이므로, 암호화된 데이터의 글자를 고친 것은 평문으로 새지 않고 IntegrityFailed 로 갑니다.
    /// 그래도 켜 두면 평문 파일로 바꿔치기하는 것은 받아들이므로 이전이 끝나면 끄세요.
    /// </para>
    /// <para>
    /// 키 이름은 유니코드 정규화(NFC)한 뒤 서명에 넣어, 파일 시스템이 이름을 다른 형식으로 돌려줘도 같은 키로 봅니다.
    /// SaveManager 와 마찬가지로 메인 스레드에서만 다루세요.
    /// </para>
    /// </remarks>
    public sealed class EncryptedSaveStorage : ISaveStorage, ISaveBackupStorage
    {
        #region Nested Types

        private sealed class CipherSlot
        {
            public readonly byte[] Key;
            public readonly AuthenticatedCipher Cipher;

            public CipherSlot(byte[] key, AuthenticatedCipher cipher)
            {
                Key = key;
                Cipher = cipher;
            }
        }

        #endregion

        #region Fields

        private readonly ISaveStorage _inner;
        private readonly ISaveKeyProvider _keyProvider;
        private readonly bool _allowPlaintextRead;
        private readonly ISaveKeyProvider _fallbackKeyProvider;
        private Action<string> _integrityFailed;

        private CipherSlot _primary;
        private CipherSlot _fallback;

        #endregion

        #region Properties

        /// <summary>감싼 저장소.</summary>
        public ISaveStorage Inner
        {
            get { return _inner; }
        }

        #endregion

        #region Events

        /// <summary>데이터가 있는데 서명이 맞지 않아(조작, 손상, 다른 계정의 파일) 백업까지 열지 못했을 때 키 이름과 함께 발생합니다.</summary>
        public event Action<string> IntegrityFailed
        {
            add { _integrityFailed += value; }
            remove { _integrityFailed -= value; }
        }

        #endregion

        #region Constructors

        /// <param name="inner">실제로 기록할 저장소.</param>
        /// <param name="keyProvider">마스터 키 공급자.</param>
        /// <param name="allowPlaintextRead">true 면 암호화되지 않은 기존 데이터도 읽습니다. 평문 세이브를 이전하는 동안만 켜세요.</param>
        /// <param name="fallbackKeyProvider">기본 키로 열리지 않을 때 시도할 이전 키. 소유자가 바뀌는 계정 연동에 씁니다. 읽기에만 쓰입니다.</param>
        public EncryptedSaveStorage(ISaveStorage inner, ISaveKeyProvider keyProvider, bool allowPlaintextRead = false, ISaveKeyProvider fallbackKeyProvider = null)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _keyProvider = keyProvider ?? throw new ArgumentNullException(nameof(keyProvider));
            _allowPlaintextRead = allowPlaintextRead;
            _fallbackKeyProvider = fallbackKeyProvider;
        }

        #endregion

        #region Public API

        /// <remarks>본 데이터가 없어도 백업이 있으면 true 입니다. 백업만 남은 데이터를 읽지 못했을 때 "없음"으로 보고 새 데이터로 덮어쓰지 않게 하기 위해서입니다.</remarks>
        public bool Exists(string key)
        {
            if (_inner.Exists(key))
            {
                return true;
            }

            ISaveBackupStorage backupStorage = _inner as ISaveBackupStorage;
            return backupStorage != null && backupStorage.TryReadBackup(key, out _);
        }

        public bool Write(string key, string data)
        {
            if (!TryGetCipher(_keyProvider, ref _primary, out AuthenticatedCipher cipher))
            {
                Log.Error($"[EncryptedSaveStorage] 키를 받을 수 없어 '{key}' 를 저장하지 않습니다.", LogColor.Red);
                return false;
            }

            try
            {
                byte[] sealedData = cipher.Encrypt(Encoding.UTF8.GetBytes(data ?? string.Empty), Associated(key));
                return _inner.Write(key, Convert.ToBase64String(sealedData));
            }
            catch (Exception exception)
            {
                //== 평문으로 흘려 저장하지 않습니다. 이번 저장은 실패로 돌려 호출하는 쪽이 다시 시도하게 합니다.
                Log.Error($"[EncryptedSaveStorage] '{key}' 암호화 실패.\n{exception}", LogColor.Red);
                return false;
            }
        }

        public bool TryRead(string key, out string data)
        {
            data = null;
            if (!_inner.TryRead(key, out string raw))
            {
                return false;
            }

            if (!TryGetCipher(_keyProvider, ref _primary, out AuthenticatedCipher cipher))
            {
                Log.Error($"[EncryptedSaveStorage] 키를 받을 수 없어 '{key}' 를 읽지 않습니다.", LogColor.Red);
                return false;
            }

            if (TryOpenAny(cipher, key, raw, out data))
            {
                return true;
            }

            ISaveBackupStorage backupStorage = _inner as ISaveBackupStorage;
            if (backupStorage != null && backupStorage.TryReadBackup(key, out string backup) && backup != raw && TryOpenAny(cipher, key, backup, out data))
            {
                Log.Warning($"[EncryptedSaveStorage] '{key}' 본 데이터가 서명과 맞지 않아 백업에서 읽었습니다.", LogColor.Yellow);
                return true;
            }

            data = null;
            Log.Error($"[EncryptedSaveStorage] '{key}' 가 서명과 맞지 않습니다. 조작, 손상, 다른 계정의 파일 중 하나입니다.", LogColor.Red);
            RaiseIntegrityFailed(key);
            return false;
        }

        public bool TryReadBackup(string key, out string data)
        {
            data = null;
            ISaveBackupStorage backupStorage = _inner as ISaveBackupStorage;
            if (backupStorage == null || !backupStorage.TryReadBackup(key, out string raw))
            {
                return false;
            }

            return TryGetCipher(_keyProvider, ref _primary, out AuthenticatedCipher cipher) && TryOpenAny(cipher, key, raw, out data);
        }

        public bool Delete(string key)
        {
            return _inner.Delete(key);
        }

        public IReadOnlyList<string> GetAllKeys()
        {
            return _inner.GetAllKeys();
        }

        public void DeleteAll()
        {
            _inner.DeleteAll();
        }

        #endregion

        #region Private Helpers

        //== 기본 키로 먼저 열고, 안 되면 이전 키로 엽니다.
        private bool TryOpenAny(AuthenticatedCipher primary, string key, string raw, out string data)
        {
            if (TryOpen(primary, key, raw, out data))
            {
                return true;
            }

            if (_fallbackKeyProvider != null && TryGetCipher(_fallbackKeyProvider, ref _fallback, out AuthenticatedCipher fallback) && TryOpen(fallback, key, raw, out data))
            {
                Log.Warning($"[EncryptedSaveStorage] '{key}' 를 이전 키로 열었습니다. 다음 저장부터 현재 키로 암호화합니다.", LogColor.Yellow);
                return true;
            }

            return false;
        }

        private bool TryOpen(AuthenticatedCipher cipher, string key, string raw, out string data)
        {
            data = null;
            if (string.IsNullOrEmpty(raw))
            {
                return false;
            }

            byte[] sealedData = TryFromBase64(raw);
            if (sealedData != null && AuthenticatedCipher.LooksSealed(sealedData))
            {
                if (!cipher.TryDecrypt(sealedData, out byte[] plain, Associated(key)))
                {
                    return false;
                }

                data = Encoding.UTF8.GetString(plain);
                return true;
            }

            //== 암호화 형식이 아닌 데이터는 이전 중일 때만, 그리고 JSON 처럼 보일 때만 평문으로 받아들입니다.
            //== 암호화된 데이터의 글자를 고쳐 형식이 깨진 것은 여기서 걸러 무결성 실패로 보냅니다.
            if (_allowPlaintextRead && LooksLikePlainJson(raw))
            {
                data = raw;
                return true;
            }

            return false;
        }

        private static bool TryGetCipher(ISaveKeyProvider provider, ref CipherSlot slot, out AuthenticatedCipher cipher)
        {
            cipher = null;
            byte[] key;
            try
            {
                if (!provider.TryGetKey(out key) || key == null)
                {
                    return false;
                }
            }
            catch (Exception exception)
            {
                Log.Error($"[EncryptedSaveStorage] 키 공급자에서 예외 발생.\n{exception}", LogColor.Red);
                return false;
            }

            //== 계정이 바뀌면 키도 바뀌므로, 받은 키가 직전과 다를 때만 다시 만듭니다. 키와 암호기를 한 객체로 묶어 함께 바꿉니다.
            if (slot == null || !SameKey(slot.Key, key))
            {
                try
                {
                    slot = new CipherSlot((byte[])key.Clone(), new AuthenticatedCipher(key));
                }
                catch (ArgumentException exception)
                {
                    Log.Error($"[EncryptedSaveStorage] 쓸 수 없는 키입니다. {exception.Message}", LogColor.Red);
                    slot = null;
                    return false;
                }
            }

            cipher = slot.Cipher;
            return true;
        }

        private void RaiseIntegrityFailed(string key)
        {
            Action<string> handlers = _integrityFailed;
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<string>)list[i]).Invoke(key);
                }
                catch (Exception exception)
                {
                    Log.Error($"[EncryptedSaveStorage] IntegrityFailed 구독자에서 예외 발생: {exception}", LogColor.Red);
                }
            }
        }

        private static byte[] Associated(string key)
        {
            return Encoding.UTF8.GetBytes((key ?? string.Empty).Normalize(NormalizationForm.FormC));
        }

        private static bool LooksLikePlainJson(string raw)
        {
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsWhiteSpace(c))
                {
                    continue;
                }

                return c == '{' || c == '[';
            }

            return false;
        }

        private static byte[] TryFromBase64(string raw)
        {
            try
            {
                return Convert.FromBase64String(raw);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static bool SameKey(byte[] a, byte[] b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }

        #endregion
    }
}
