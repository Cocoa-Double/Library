using System;
using System.Collections.Generic;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// 원격 킬 스위치입니다. 앱이 내장한 값(로컬)과 마지막으로 검증된 매니페스트의 값(원격)을 합쳐 판단합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>원격은 끄기만 할 수 있습니다.</b> 판단식은 "로컬에서 켜져 있고 AND 원격에서 끄지 않았음" 입니다. 원격 값은 모두 disable 방향이라,
    /// 앱이 꺼 둔 기능을 원격 매니페스트로 켤 방법이 없습니다. 서명 키가 유출돼도 꺼 둔 위험 기능(예: 디버그 메뉴)이 켜지지 않게 하려는 설계입니다.
    /// 더 새로운 매니페스트가 끄기를 빼면 로컬 값으로 돌아갑니다.
    /// </para>
    /// <para>
    /// 이 클래스는 핫픽스 주입 대상이 아닌 CocoaLib.Patch 어셈블리에 있습니다. 킬 스위치를 판단하는 코드 자체가 패치로 바뀌면 킬 스위치가 의미 없기 때문입니다.
    /// 원격 값은 처음 읽을 때 디스크에서 불러오므로 오프라인으로 켜도 마지막 값이 걸립니다. 부팅 채널(PatchBootOptions.Channel)의 값만 쓰며, 서명이 없는 state.json 의 그 채널 값과
    /// 서명을 다시 확인한 그 채널의 마지막 매니페스트(latest-{채널}.pack)의 끄기를 합쳐(합집합) 씁니다. 그래서 디스크를 고쳐 끄기를 지우는 방법으로는 기능을 켤 수 없습니다. 값 변경은 메인 스레드에서만 하세요.
    /// </para>
    /// </remarks>
    public static class PatchKillSwitch
    {
        #region Static Fields

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, bool> LocalFeatures = new Dictionary<string, bool>(StringComparer.Ordinal);
        private static PatchKillSwitchData _remote;
        private static bool _localCodeHotfix = true;
        private static bool _localDataPatch = true;

        #endregion

        #region Events

        /// <summary>원격 값이 바뀌면 메인 스레드에서 알립니다.</summary>
        public static event Action Changed;

        #endregion

        #region Properties

        /// <summary>코드 핫픽스를 적용해도 되는지(로컬 켬 AND 원격에서 끄지 않음).</summary>
        public static bool IsCodeHotfixEnabled
        {
            get
            {
                lock (Gate)
                {
                    return _localCodeHotfix && !Remote.disableCodeHotfix;
                }
            }
        }

        /// <summary>데이터 패치를 적용해도 되는지(로컬 켬 AND 원격에서 끄지 않음).</summary>
        public static bool IsDataPatchEnabled
        {
            get
            {
                lock (Gate)
                {
                    return _localDataPatch && !Remote.disableDataPatch;
                }
            }
        }

        private static PatchKillSwitchData Remote
        {
            get
            {
                if (_remote == null)
                {
                    PatchKillSwitchData loaded = LoadPersisted(out bool complete);
                    if (!complete)
                    {
                        //== 다 읽지 못하면(공개키 목록 미로드 등) 읽은 만큼(state.json 의 끄기)으로 이번 판단만 하고 저장하지 않아 다음에 다시 읽습니다.
                        return loaded ?? new PatchKillSwitchData();
                    }

                    _remote = loaded;
                }

                return _remote;
            }
        }

        #endregion

        #region Public API

        /// <summary>로컬에서 코드 핫픽스를 켜고 끕니다(기본 켬). 원격 값과 상관없이 끌 수 있습니다.</summary>
        public static void SetLocalCodeHotfix(bool enabled)
        {
            lock (Gate)
            {
                _localCodeHotfix = enabled;
            }
        }

        /// <summary>로컬에서 데이터 패치를 켜고 끕니다(기본 켬).</summary>
        public static void SetLocalDataPatch(bool enabled)
        {
            lock (Gate)
            {
                _localDataPatch = enabled;
            }
        }

        /// <summary>기능의 로컬 기본값을 정합니다. 등록하지 않은 기능은 켜져 있는 것으로 봅니다.</summary>
        public static void SetLocalFeature(string feature, bool enabled)
        {
            if (string.IsNullOrEmpty(feature))
            {
                return;
            }

            lock (Gate)
            {
                LocalFeatures[feature] = enabled;
            }
        }

        /// <summary>기능이 켜져 있는지(로컬 켬 AND 원격 disabledFeatures 에 없음).</summary>
        public static bool IsFeatureEnabled(string feature)
        {
            if (string.IsNullOrEmpty(feature))
            {
                return true;
            }

            lock (Gate)
            {
                if (LocalFeatures.TryGetValue(feature, out bool local) && !local)
                {
                    return false;
                }

                List<string> disabled = Remote.disabledFeatures;
                return disabled == null || !disabled.Contains(feature);
            }
        }

        #endregion

        #region Internal API

        //== 검증된 매니페스트의 값으로 바꿉니다. PatchClient 만 부릅니다.
        internal static void ApplyVerified(PatchKillSwitchData data)
        {
            lock (Gate)
            {
                _remote = data ?? new PatchKillSwitchData();
                _remote.disabledFeatures = _remote.disabledFeatures ?? new List<string>();
            }

            Action handler = Changed;
            if (handler != null)
            {
                try
                {
                    handler();
                }
                catch (Exception e)
                {
                    Cocoa.Lib.Util.Log.Error($"[Patch] PatchKillSwitch.Changed 구독자 예외: {e}");
                }
            }
        }

        //== 테스트가 상태를 처음으로 되돌립니다.
        internal static void ResetForTests()
        {
            lock (Gate)
            {
                _remote = null;
                _localCodeHotfix = true;
                _localDataPatch = true;
                LocalFeatures.Clear();
            }
        }

        #endregion

        #region Private Helpers

        //== state.json 은 서명이 없어 고쳐질 수 있으므로 "끄기" 방향으로만 믿습니다. 서명을 다시 확인한 마지막 매니페스트의 킬 스위치와 합집합을 냅니다.
        //== state 를 고쳐 끄기를 지워도 서명된 매니페스트의 끄기는 남고, state 를 고쳐 더 끄는 것은 서비스 거부일 뿐 권한 상승이 아닙니다.
        //== complete 가 false 면 일부만 읽었거나(공개키 목록을 아직 못 읽어 서명된 끄기를 빠뜨림) 못 읽은 것이라 저장하지 않습니다.
        private static PatchKillSwitchData LoadPersisted(out bool complete)
        {
            complete = false;
            try
            {
                PatchStateStore store = new PatchStateStore(PatchBootOptions.ResolveRoot());
                if (!PatchBootOptions.KeysReady())
                {
                    return Merge(store.GetKillSwitch(PatchBootOptions.Channel), null);
                }

                PatchKillSwitchData data = Merge(store.GetKillSwitch(PatchBootOptions.Channel), store.ReadVerifiedLatest()?.killSwitch);
                complete = true;
                return data;
            }
            catch (Exception)
            {
                //== 메인 스레드 밖에서 처음 읽어 persistentDataPath 를 못 얻은 경우 등.
                return null;
            }
        }

        private static PatchKillSwitchData Merge(PatchKillSwitchData a, PatchKillSwitchData b)
        {
            PatchKillSwitchData merged = new PatchKillSwitchData
            {
                disableCodeHotfix = (a?.disableCodeHotfix ?? false) || (b?.disableCodeHotfix ?? false),
                disableDataPatch = (a?.disableDataPatch ?? false) || (b?.disableDataPatch ?? false),
                disabledFeatures = new List<string>()
            };

            AddRange(merged.disabledFeatures, a?.disabledFeatures);
            AddRange(merged.disabledFeatures, b?.disabledFeatures);
            return merged;
        }

        private static void AddRange(List<string> target, List<string> source)
        {
            if (source == null)
            {
                return;
            }

            for (int i = 0; i < source.Count; i++)
            {
                if (!string.IsNullOrEmpty(source[i]) && !target.Contains(source[i]))
                {
                    target.Add(source[i]);
                }
            }
        }

        #endregion
    }
}
