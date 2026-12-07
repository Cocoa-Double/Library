using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

using Cocoa.Lib.Security;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Save
{
    /// <summary>
    /// 세이브의 시간별 사본을 따로 보관합니다. 세이브가 망가졌거나 사용자가 되돌려 달라고 할 때 특정 시점으로 복구하는 데 씁니다.
    /// </summary>
    /// <remarks>
    /// FileSaveStorage 의 .bak 는 직전 한 번만 남깁니다. 잘못된 값이 저장된 지 오래 지나 발견되면 .bak 도 이미 그 값이라 되돌릴 곳이 없습니다.
    /// 이 클래스는 SaveArchivePolicy 에 따라 최근은 촘촘히, 오래된 것은 듬성듬성 남겨 며칠 전 상태로도 돌아갈 수 있게 합니다.
    /// <code>
    /// var archive = new SaveArchive(fileStorage, "archive_" + accountId);  // 암호화를 쓴다면 EncryptedSaveStorage 가 아니라 그 안의 저장소를 넘깁니다
    /// archive.Take();                                                     // 저장 직후, 동기화 직후 등에서
    /// await archive.TakeInBackground(force: true);                        // 종료 직전에는 간격 제한을 무시합니다
    /// </code>
    /// <para>
    /// 한 번 찍을 때 대상 키의 저장 원문을 모두 모아 파일 하나에 씁니다. 파일 이름은 UTC 시 단위(yyyy-MM-dd_HH)라 같은 시간 안에 다시 찍으면 덮어써 그 시간의 마지막 상태가 남습니다.
    /// 저장 원문을 그대로 옮기므로, 암호화된 세이브라면 사본도 암호화된 채로 남습니다. 그러려면 EncryptedSaveStorage 가 아니라 그것이 감싼 저장소를 넘겨야 합니다.
    /// 복구도 같은 저장소에 원문을 그대로 돌려 씁니다.
    /// </para>
    /// <para>
    /// 현재 시각은 ITrustedTimeProvider 를 넘기면 그 시각을, 아니면 기기 시계를 씁니다. 기기 시계가 크게 앞으로 가 있어도 MinKeepCount 만큼의 최신 사본은 지우지 않습니다.
    /// 시계를 앞으로 돌렸다 되돌려 미래 시각으로 남은 사본은 따로 세어 MinKeepCount 개까지만 남깁니다.
    /// 파일 쓰기는 다 쓴 임시 파일로 바꿔치기하는 방식이라 쓰는 도중 꺼져도 반쯤 쓰인 사본이 남지 않고, 바꿔치기 직전에 꺼져 남은 임시 파일은 다음 정리 때 제자리로 옮깁니다.
    /// </para>
    /// <para>
    /// 사본 하나에 대상 키의 원문을 모두 담고 JSON 문자열로 한 번 더 감싸므로, 메인 스레드에서 원문 크기의 약 3배 메모리를 잠깐 씁니다.
    /// 세이브가 수 MB 를 넘는다면 keys 로 꼭 필요한 키만 넣거나 키별로 SaveArchive 를 나누세요.
    /// 폴더는 계정마다 나누세요. 같은 폴더를 쓰면 한 계정의 사본을 다른 계정에 복구할 수 있습니다.
    /// Take 와 TakeInBackground 는 메인 스레드에서 부르세요. TakeInBackground 는 원문을 메인 스레드에서 모은 뒤 파일 쓰기와 정리만 백그라운드에서 합니다.
    /// </para>
    /// </remarks>
    public sealed class SaveArchive
    {
        #region Nested Types

        [Serializable]
        private sealed class ArchiveFile
        {
            public int format = 1;
            public long takenAtUnixSeconds;
            public List<ArchiveEntry> entries = new List<ArchiveEntry>();
        }

        [Serializable]
        private sealed class ArchiveEntry
        {
            public string key;
            public string data;
        }

        private sealed class Snapshot
        {
            public long Sequence;
            public DateTime TakenAtUtc;
            public string Json;
        }

        #endregion

        #region Constants

        private const string Extension = ".arc";
        private const string TempSuffix = ".tmp";
        private const string NameFormat = "yyyy-MM-dd_HH";
        private const string PreRestoreName = "pre_restore";

        //== 이 시각보다 앞선 사본은 시계를 앞으로 돌렸다 되돌려 생긴 미래 사본으로 봅니다.
        private static readonly TimeSpan FutureTolerance = TimeSpan.FromHours(1);

        #endregion

        #region Fields

        private readonly ISaveStorage _storage;
        private readonly string _directoryPath;
        private readonly SaveArchivePolicy _policy;
        private readonly ITrustedTimeProvider _timeProvider;
        private readonly string[] _keys;

        //== 백그라운드 쓰기가 겹쳐도 파일은 한 번에 하나만 만지고, 늦게 찍은 사본을 먼저 찍은 사본이 덮지 않게 순번으로 막습니다.
        private readonly object _writeGate = new object();
        private readonly Dictionary<string, long> _lastSequenceByPath = new Dictionary<string, long>();
        private long _nextSequence;
        private float _lastTakeRealtime = float.NegativeInfinity;

        #endregion

        #region Properties

        /// <summary>사본이 저장되는 폴더의 절대 경로.</summary>
        public string DirectoryPath
        {
            get { return _directoryPath; }
        }

        /// <summary>보관 정책. 값을 바꾸면 다음 Take 부터 적용됩니다.</summary>
        public SaveArchivePolicy Policy
        {
            get { return _policy; }
        }

        #endregion

        #region Constructors

        /// <param name="storage">사본을 뜰 저장소. 암호화를 쓴다면 EncryptedSaveStorage 가 감싼 안쪽 저장소를 넘기세요.</param>
        /// <param name="subFolder">persistentDataPath 아래 폴더 이름. 계정 ID 를 넣어 계정마다 나누세요.</param>
        /// <param name="keys">사본에 넣을 키. null 이면 찍을 때마다 저장소의 모든 키를 넣습니다.</param>
        /// <param name="policy">보관 정책. null 이면 기본값.</param>
        /// <param name="timeProvider">현재 시각 공급자. null 이면 기기 시계를 씁니다.</param>
        public SaveArchive(
            ISaveStorage storage,
            string subFolder,
            IEnumerable<string> keys = null,
            SaveArchivePolicy policy = null,
            ITrustedTimeProvider timeProvider = null)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));

            //== 감싼 저장소를 넘기면 복호화된 평문이 사본으로 남고, 그 평문을 고쳐 복구하면 다시 암호화되어 서명 검증을 우회합니다.
            if (storage is EncryptedSaveStorage)
            {
                throw new ArgumentException("EncryptedSaveStorage 대신 그것이 감싼 안쪽 저장소(Inner)를 넘기세요.", nameof(storage));
            }

            if (string.IsNullOrEmpty(subFolder))
            {
                throw new ArgumentException("폴더 이름이 비어 있습니다.", nameof(subFolder));
            }

            _directoryPath = Path.Combine(Application.persistentDataPath, subFolder);
            _keys = keys != null ? new List<string>(keys).ToArray() : null;
            _policy = policy ?? new SaveArchivePolicy();
            _timeProvider = timeProvider;
        }

        #endregion

        #region Public API - Take

        /// <summary>지금 상태의 사본을 찍어 쓰고 오래된 사본을 정리합니다. MinInterval 안에 다시 부르면 force 가 아닌 한 건너뜁니다. 썼으면 true.</summary>
        public bool Take(bool force = false)
        {
            Snapshot snapshot = Capture(force);
            return snapshot != null && WriteAndPrune(snapshot);
        }

        /// <summary>
        /// 원문은 지금 모으고, 파일 쓰기와 정리는 백그라운드에서 합니다. 종료 직전처럼 끝까지 기다려야 할 때는 결과를 await 하세요.
        /// WebGL 처럼 스레드가 없는 플랫폼에서는 그 자리에서 씁니다.
        /// </summary>
        public Task<bool> TakeInBackground(bool force = false)
        {
            Snapshot snapshot = Capture(force);
            if (snapshot == null)
            {
                return Task.FromResult(false);
            }

#if UNITY_WEBGL && !UNITY_EDITOR
            return Task.FromResult(WriteAndPrune(snapshot));
#else
            return Task.Run(() => WriteAndPrune(snapshot));
#endif
        }

        #endregion

        #region Public API - Browse / Restore

        /// <summary>보관된 사본을 최신순으로 돌려줍니다.</summary>
        public List<SaveArchiveInfo> List()
        {
            List<SaveArchiveInfo> result = new List<SaveArchiveInfo>();

            try
            {
                if (!Directory.Exists(_directoryPath))
                {
                    return result;
                }

                string[] files = Directory.GetFiles(_directoryPath, "*" + Extension);
                for (int i = 0; i < files.Length; i++)
                {
                    if (files[i].EndsWith(Extension, StringComparison.OrdinalIgnoreCase) && TryParseTakenAt(files[i], out DateTime takenAt))
                    {
                        result.Add(new SaveArchiveInfo(takenAt, files[i]));
                    }
                }
            }
            catch (Exception exception)
            {
                Log.Error($"[SaveArchive] 사본 목록 조회 실패.\n{exception}", LogColor.Red);
            }

            result.Sort((a, b) => b.TakenAtUtc.CompareTo(a.TakenAtUtc));
            return result;
        }

        /// <summary>사본에 담긴 키별 저장 원문을 읽습니다. 고객 지원 도구나 복구 전 확인에 씁니다.</summary>
        public bool TryRead(SaveArchiveInfo info, out Dictionary<string, string> dataByKey)
        {
            dataByKey = null;

            try
            {
                if (!File.Exists(info.Path))
                {
                    return false;
                }

                ArchiveFile file = JsonUtility.FromJson<ArchiveFile>(File.ReadAllText(info.Path, Encoding.UTF8));
                if (file == null || file.entries == null)
                {
                    return false;
                }

                dataByKey = new Dictionary<string, string>();
                for (int i = 0; i < file.entries.Count; i++)
                {
                    ArchiveEntry entry = file.entries[i];
                    if (entry != null && !string.IsNullOrEmpty(entry.key) && entry.data != null)
                    {
                        dataByKey[entry.key] = entry.data;
                    }
                }

                return true;
            }
            catch (Exception exception)
            {
                Log.Error($"[SaveArchive] '{info}' 사본 읽기 실패.\n{exception}", LogColor.Red);
                dataByKey = null;
                return false;
            }
        }

        /// <summary>
        /// 사본의 원문을 저장소에 그대로 돌려 씁니다. key 가 null 이면 사본의 모든 키를 돌려 씁니다. 모두 썼으면 true.
        /// </summary>
        /// <remarks>
        /// 복구하기 전에 지금 상태를 pre_restore 사본으로 남겨 두어, 잘못 복구했을 때 TryRestore(PreRestore) 로 되돌릴 수 있습니다. 이 사본은 정리 대상이 아니고 다음 복구 때 덮어씁니다.
        /// 사본에 없는 키(사본 뒤에 새로 생긴 키)는 건드리지 않습니다.
        /// 이미 메모리에 올라온 게임 데이터는 바뀌지 않으므로, 복구한 뒤에는 SaveManager.Load 로 다시 읽거나 앱을 다시 시작하세요.
        /// SaveManager 의 자동 저장 보류분이 남아 있으면 복구한 값을 덮어쓸 수 있으니 먼저 FlushPending 이나 Dispose 를 부르세요.
        /// </remarks>
        public bool TryRestore(SaveArchiveInfo info, string key = null)
        {
            if (!TryRead(info, out Dictionary<string, string> dataByKey))
            {
                return false;
            }

            SavePreRestore();

            if (key != null)
            {
                if (!dataByKey.TryGetValue(key, out string data))
                {
                    Log.Warning($"[SaveArchive] '{info}' 사본에 '{key}' 가 없습니다.", LogColor.Yellow);
                    return false;
                }

                return _storage.Write(key, data);
            }

            int failed = 0;
            foreach (KeyValuePair<string, string> pair in dataByKey)
            {
                if (!_storage.Write(pair.Key, pair.Value))
                {
                    failed++;
                }
            }

            if (failed > 0)
            {
                Log.Warning($"[SaveArchive] '{info}' 사본 복구 중 {dataByKey.Count}개 키 가운데 {failed}개를 쓰지 못했습니다. PreRestore 로 되돌릴 수 있습니다.", LogColor.Yellow);
                return false;
            }

            Log.Info($"[SaveArchive] '{info}' 사본으로 {dataByKey.Count}개 키를 복구했습니다.");
            return true;
        }

        /// <summary>마지막 TryRestore 직전 상태의 사본. 복구를 되돌릴 때 TryRestore 에 넘깁니다. 없으면 Path 의 파일이 없습니다.</summary>
        public SaveArchiveInfo PreRestore
        {
            get { return new SaveArchiveInfo(default, Path.Combine(_directoryPath, PreRestoreName + Extension)); }
        }

        /// <summary>사본 하나를 지웁니다.</summary>
        public bool Delete(SaveArchiveInfo info)
        {
            lock (_writeGate)
            {
                return TryDeleteFile(info.Path);
            }
        }

        /// <summary>모든 사본을 지웁니다. 계정 삭제나 로그아웃 때 씁니다.</summary>
        public void Clear()
        {
            lock (_writeGate)
            {
                try
                {
                    if (Directory.Exists(_directoryPath))
                    {
                        Directory.Delete(_directoryPath, true);
                    }

                    _lastSequenceByPath.Clear();
                }
                catch (Exception exception)
                {
                    Log.Error($"[SaveArchive] 사본 전체 삭제 실패.\n{exception}", LogColor.Red);
                }
            }
        }

        #endregion

        #region Private Helpers - Capture

        //== 저장소(PlayerPrefs 등)는 메인 스레드에서만 읽을 수 있어 원문 수집과 JSON 만들기는 여기서 합니다.
        private Snapshot Capture(bool force)
        {
            float realtime = Time.realtimeSinceStartup;
            if (!force && realtime - _lastTakeRealtime < (float)_policy.MinInterval.TotalSeconds)
            {
                return null;
            }

            try
            {
                DateTime now = GetUtcNow();
                string json = CollectJson(now);

                //== 빈 사본이 쌓이면 정리 때 진짜 사본을 밀어내므로 찍지 않습니다.
                if (json == null)
                {
                    return null;
                }

                _lastTakeRealtime = realtime;

                return new Snapshot
                {
                    Sequence = ++_nextSequence,
                    TakenAtUtc = now,
                    Json = json
                };
            }
            catch (Exception exception)
            {
                Log.Error($"[SaveArchive] 사본 수집 실패. 게임은 그대로 진행합니다.\n{exception}", LogColor.Red);
                return null;
            }
        }

        //== 대상 키의 원문을 모아 사본 JSON 을 만듭니다. 담을 것이 없으면 null.
        private string CollectJson(DateTime nowUtc)
        {
            IReadOnlyList<string> keys = _keys ?? _storage.GetAllKeys();
            ArchiveFile file = new ArchiveFile();
            for (int i = 0; i < keys.Count; i++)
            {
                if (_storage.TryRead(keys[i], out string data))
                {
                    file.entries.Add(new ArchiveEntry { key = keys[i], data = data });
                }
            }

            if (file.entries.Count == 0)
            {
                return null;
            }

            file.takenAtUnixSeconds = new DateTimeOffset(nowUtc).ToUnixTimeSeconds();
            return JsonUtility.ToJson(file);
        }

        private void SavePreRestore()
        {
            try
            {
                string json = CollectJson(GetUtcNow());
                if (json == null)
                {
                    return;
                }

                lock (_writeGate)
                {
                    Directory.CreateDirectory(_directoryPath);
                    WriteAtomically(PreRestore.Path, json);
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"[SaveArchive] 복구 전 상태를 남기지 못했습니다. 복구는 계속합니다.\n{exception}", LogColor.Yellow);
            }
        }

        private DateTime GetUtcNow()
        {
            try
            {
                if (_timeProvider != null && _timeProvider.TryGetUtcNow(out DateTime trusted))
                {
                    return ServerTimeAnchor.ToUtc(trusted);
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"[SaveArchive] 시각 공급자에서 예외 발생, 기기 시계를 씁니다.\n{exception}", LogColor.Yellow);
            }

            return DateTime.UtcNow;
        }

        #endregion

        #region Private Helpers - Write / Prune

        //== 백그라운드 스레드에서도 불립니다. 유니티 API 를 쓰지 않습니다.
        private bool WriteAndPrune(Snapshot snapshot)
        {
            lock (_writeGate)
            {
                string path = Path.Combine(_directoryPath, snapshot.TakenAtUtc.ToString(NameFormat, CultureInfo.InvariantCulture) + Extension);

                //== 같은 파일을 더 늦게 찍은 사본이 이미 썼다면 이 사본은 버립니다. 다른 시간대 파일끼리는 서로 막지 않습니다.
                if (_lastSequenceByPath.TryGetValue(path, out long lastSequence) && snapshot.Sequence <= lastSequence)
                {
                    return false;
                }

                try
                {
                    Directory.CreateDirectory(_directoryPath);
                    WriteAtomically(path, snapshot.Json);
                    _lastSequenceByPath[path] = snapshot.Sequence;
                }
                catch (Exception exception)
                {
                    Log.Error($"[SaveArchive] 사본 쓰기 실패. 게임은 그대로 진행합니다.\n{exception}", LogColor.Red);
                    return false;
                }

                //== 사본은 이미 썼으므로 정리 실패는 쓰기 결과를 바꾸지 않습니다.
                try
                {
                    Prune(snapshot.TakenAtUtc, path);
                }
                catch (Exception exception)
                {
                    Log.Warning($"[SaveArchive] 오래된 사본 정리 중 오류. 다음 정리 때 다시 시도합니다.\n{exception}", LogColor.Yellow);
                }

                return true;
            }
        }

        private static void WriteAtomically(string path, string text)
        {
            string tempPath = path + TempSuffix;
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            using (FileStream stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }

            //== 지운 뒤 옮기면 그 사이에 꺼질 때 본 파일 없이 임시 파일만 남습니다. 있으면 한 번에 바꿔치기합니다.
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tempPath, path, null);
                    return;
                }
                catch (PlatformNotSupportedException)
                {
                    File.Delete(path);
                }
            }

            File.Move(tempPath, path);
        }

        //== 최신 MinKeepCount 개는 무조건, HourlyWindow 안은 모두, DailyWindow 안은 하루의 마지막 하나만 남기고 나머지는 지웁니다.
        //== 방금 쓴 파일은 정책 값과 상관없이 남깁니다.
        private void Prune(DateTime nowUtc, string justWrittenPath)
        {
            RecoverOrDeleteTemps();

            int minKeep = Math.Max(1, _policy.MinKeepCount);
            TimeSpan hourly = _policy.HourlyWindow < TimeSpan.Zero ? TimeSpan.Zero : _policy.HourlyWindow;
            TimeSpan daily = _policy.DailyWindow < hourly ? hourly : _policy.DailyWindow;
            DateTime futureLimit = nowUtc + FutureTolerance;

            List<SaveArchiveInfo> archives = List();
            HashSet<DateTime> keptDays = new HashSet<DateTime>();
            int keptFuture = 0;
            int keptPresent = 0;

            for (int i = 0; i < archives.Count; i++)
            {
                SaveArchiveInfo archive = archives[i];

                bool keep;
                if (string.Equals(archive.Path, justWrittenPath, StringComparison.OrdinalIgnoreCase))
                {
                    keep = true;
                }
                else if (archive.TakenAtUtc > futureLimit)
                {
                    //== 시계를 앞으로 돌렸다 되돌려 생긴 미래 사본은 나이로 줄지 않으므로 개수로 제한합니다.
                    if (keptFuture < minKeep)
                    {
                        keptFuture++;
                    }
                    else
                    {
                        TryDeleteFile(archive.Path);
                    }

                    continue;
                }
                else
                {
                    TimeSpan age = nowUtc - archive.TakenAtUtc;
                    if (keptPresent < minKeep || age < hourly)
                    {
                        keep = true;
                    }
                    else if (age < daily)
                    {
                        //== 최신순으로 돌므로 그날 처음 만나는 사본이 그날의 마지막 사본입니다.
                        keep = keptDays.Add(archive.TakenAtUtc.Date);
                    }
                    else
                    {
                        keep = false;
                    }
                }

                if (keep)
                {
                    keptPresent++;
                    keptDays.Add(archive.TakenAtUtc.Date);
                }
                else
                {
                    TryDeleteFile(archive.Path);
                }
            }
        }

        //== 쓰기는 한 번에 하나라 남은 임시 파일은 지난 실행이 쓰다 꺼진 것입니다.
        //== 본 파일이 없으면 바꿔치기 직전에 꺼진 완성본일 수 있어 제자리로 옮기고, 본 파일이 있으면 지웁니다.
        private void RecoverOrDeleteTemps()
        {
            string[] temps = Directory.GetFiles(_directoryPath, "*" + Extension + TempSuffix);
            for (int i = 0; i < temps.Length; i++)
            {
                string target = temps[i].Substring(0, temps[i].Length - TempSuffix.Length);
                try
                {
                    if (File.Exists(target))
                    {
                        File.Delete(temps[i]);
                    }
                    else if (IsReadableArchive(temps[i]))
                    {
                        File.Move(temps[i], target);
                    }
                    else
                    {
                        File.Delete(temps[i]);
                    }
                }
                catch (Exception exception)
                {
                    Log.Warning($"[SaveArchive] 임시 파일 '{temps[i]}' 정리 실패.\n{exception}", LogColor.Yellow);
                }
            }
        }

        private static bool IsReadableArchive(string path)
        {
            try
            {
                ArchiveFile file = JsonUtility.FromJson<ArchiveFile>(File.ReadAllText(path, Encoding.UTF8));
                return file != null && file.entries != null && file.entries.Count > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryDeleteFile(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return false;
                }

                File.Delete(path);
                return true;
            }
            catch (Exception exception)
            {
                Log.Warning($"[SaveArchive] '{path}' 삭제 실패.\n{exception}", LogColor.Yellow);
                return false;
            }
        }

        private static bool TryParseTakenAt(string path, out DateTime takenAtUtc)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            return DateTime.TryParseExact(
                name,
                NameFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out takenAtUtc);
        }

        #endregion
    }
}
