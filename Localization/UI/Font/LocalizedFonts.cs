using System;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;

using Cocoa.Lib.Util;

using Conditional = System.Diagnostics.ConditionalAttribute;

#if COCOALIB_UNITASK
using BoolTask = Cysharp.Threading.Tasks.UniTask<bool>;
#else
using BoolTask = System.Threading.Tasks.Task<bool>;
#endif

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 언어마다 다른 TMP 폰트(FontGroup)를 바꿔 끼웁니다. 지금 언어의 폰트 그룹 하나만 메모리에 두고, 언어를 바꾸면 새 그룹을 먼저 읽은 뒤 이전 그룹을 놓습니다.
    /// </summary>
    /// <remarks>
    /// <para><b>흐름</b></para>
    /// <para>
    /// Initialize 가 Localizer 에 준비기(ILanguagePreparer)를 등록합니다. 언어 전환의 준비 단계(PrepareAsync)에서 새 언어의 그룹을 읽어 대기시켜 두므로,
    /// 폰트를 읽지 못하면 전환 자체가 취소되고 지금 언어가 유지됩니다(초기화 중이면 경고만 하고 계속).
    /// 언어 데이터가 바뀐 직후, UI 컴포넌트에 알리기 바로 전에 대기 중인 그룹을 현재 그룹으로 올리고 AutoLocalizedFont 들에 알립니다(Localizer 의 내부 훅).
    /// 그래서 글자(AutoLocalizedText)와 폰트가 같은 프레임에 바뀌어, 새 언어 글자가 이전 폰트로 한 프레임 깨져 보이지 않습니다.
    /// 준비기의 OnLanguageApplied 는 한 프레임 뒤(화면이 새 폰트로 그려진 뒤)에 오며, 이때 이전 그룹을 정리하고 놓습니다.
    /// 전환이 실패하면 OnLanguageApplied 가 지금 언어 코드로 오므로 대기 중이던 그룹만 놓습니다.
    /// 전환 중에는 이전 그룹과 새 그룹이 잠깐 함께 메모리에 있습니다(최대 메모리는 두 그룹). 글자와 폰트를 같은 프레임에 바꾸기 위한 의도된 동작입니다.
    /// </para>
    /// <para><b>이전 폰트 정리</b></para>
    /// <para>
    /// 이전 폰트를 놓아도 다른 곳이 참조하고 있으면 메모리에서 내려가지 않거나(Resources), 번들이 내려가며 깨진 참조가 남습니다(Addressables). 그래서 놓기 전에 다음을 합니다(StaleTextCleanup 범위 안에서).
    /// 정리 대상은 이전 그룹의 폰트와 그 폴백 폰트(재귀), 그 머티리얼이며, 새 그룹·대기 그룹(폴백 포함)과 TMP 기본 폰트가 함께 쓰는 것은 뺍니다.
    /// 1) 이전 그룹의 주 폰트를 쓰는 켜진 TMP 글자를 새 폰트로 옮기고 메시를 바로 다시 만듭니다(ForceMeshUpdate). AutoLocalizedFont 가 없는 글자는 그룹 폰트를 받지만 스타일 머티리얼은 폰트 기본값이 되므로, 언어를 따르는 글자에는 AutoLocalizedFont 를 붙이세요.
    /// 폴백 폰트는 다른 프리팹의 주 폰트일 수 있어 옮기지 않고, 아래의 캐시 비우기에만 씁니다.
    /// 2) 꺼진 글자는 다시 켜질 때까지 내부 캐시(m_currentFontAsset, m_currentMaterial, m_cached_TextElement, m_textInfo 의 글자·메시 정보)에 이전 폰트를 붙잡고 있어 리플렉션으로 비웁니다.
    /// 꺼진 서브메시(TMP_SubMeshUI, TMP_SubMesh)의 fontAsset, sharedMaterial 도 비웁니다. TMP 버전이 바뀌어 필드를 찾지 못하면 그 정리만 건너뛰고 한 번 경고합니다.
    /// 3) TMP_ResourceManager 에 등록된 이전 폰트를 뺍니다(TMP 기본 폰트는 빼지 않음).
    /// 4) 로더로 놓고, 로더가 요구하면 Resources.UnloadUnusedAssets 를 부릅니다(기본은 부르지 않음. 로딩 화면에서 UnloadUnusedFonts 를 부르세요).
    /// 정리는 씬의 모든 TMP 글자를 한 번 훑으므로 언어 전환 때만 합니다. 시점을 직접 정하려면 CleanupNow 를 부르세요.
    /// 씬 훑기는 FindObjectsByType 을 씁니다. Unity 6.4 부터는 폐기된 정렬 인자 오버로드 대신 정렬 인자 없는 오버로드를 씁니다(UNITY_6000_4_OR_NEWER).
    /// LanguageDropdown 의 언어 이름 글자처럼 모든 언어를 한 폰트로 보여야 하는 글자는 정리(옮기기)에서 빠집니다.
    /// </para>
    /// <para><b>메모리 목표를 지키려면</b></para>
    /// <para>
    /// 프리팹과 씬의 TMP 글자는 작은 기본 폰트(라틴 문자)를 참조하게 두세요. 한중일 폰트를 직접 참조하면 직렬화된 참조가 그 폰트를 메모리(또는 번들 의존성)에 붙잡아
    /// "지금 언어의 폰트만 상주" 가 깨집니다. Addressables Analyze 로 번들 의존성을 확인하세요. 정확히 놓으려면 Addressables 로더를 권합니다.
    /// </para>
    /// <para><b>쓰는 법</b></para>
    /// <code>
    /// // 부트 씬. Localizer.InitializeAsync 보다 먼저 부르세요. 첫 언어의 폰트도 초기화 진행률 안에서 읽힙니다.
    /// LocalizedFonts.Initialize(fontSettings);                                   // 기본 로더는 Resources
    /// LocalizedFonts.Initialize(fontSettings, new AddressablesFontGroupLoader());  // 또는 Addressables(권장)
    /// await Localizer.InitializeAsync();
    ///
    /// // 글자에는 AutoLocalizedFont 를 붙이고 필요하면 Style 에 "Outline" 처럼 스타일 이름을 적습니다.
    /// FontGroup group = LocalizedFonts.GetGroup();      // 코드로 직접 폰트를 고를 때
    /// await LocalizedFonts.UnloadUnusedFonts();         // 로딩 화면에서(Resources 로더)
    /// </code>
    /// <para>
    /// Localizer 초기화가 끝난 뒤나 진행 중에 Initialize 하면, 초기화의 첫 적용 시점(또는 바로) 지금 언어의 그룹을 읽어 적용합니다. 이 경우 첫 화면은 잠깐 기본 폰트로 보일 수 있습니다.
    /// 모든 멤버는 메인 스레드에서만 다루세요.
    /// </para>
    /// </remarks>
    public static class LocalizedFonts
    {
        #region Nested Types

        //== Localizer 에 등록하는 준비기. 공개 API 를 늘리지 않으려고 내부 클래스로 두고 정적 메서드로 넘깁니다.
        private sealed class FontPreparer : ILanguagePreparer
        {
            public BoolTask PrepareAsync(string code, IProgress<float> progress)
            {
                return PrepareGroupAsync(code, progress, true);
            }

            public void OnLanguageApplied(string code)
            {
                FinishLanguage(code);
            }
        }

        #endregion

        #region Constants

        private const string LogTag = "[LocalizedFonts]";
        private const BindingFlags InstanceFieldFlags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        #endregion

        #region Static Fields

        private static readonly FontPreparer _preparer = new FontPreparer();

        //== Localizer 훅에 넘길 델리게이트. 등록과 해제에 같은 인스턴스를 쓰도록 한 번만 만듭니다.
        private static readonly Action<string> _promoteHandler = PromotePending;

        //== 꺼진 TMP 글자가 이전 폰트를 붙잡는 내부 필드. TMP 버전에 따라 없을 수 있어 null 이면 그 정리만 건너뜁니다.
        //== m_textInfo 는 공개 textInfo 게터 대신 읽습니다. 게터는 비어 있으면 새 TMP_TextInfo 를 만들 수 있기 때문입니다.
        private static readonly FieldInfo _currentFontAssetField = typeof(TMP_Text).GetField("m_currentFontAsset", InstanceFieldFlags);
        private static readonly FieldInfo _currentMaterialField = typeof(TMP_Text).GetField("m_currentMaterial", InstanceFieldFlags);
        private static readonly FieldInfo _cachedTextElementField = typeof(TMP_Text).GetField("m_cached_TextElement", InstanceFieldFlags);
        private static readonly FieldInfo _textInfoField = typeof(TMP_Text).GetField("m_textInfo", InstanceFieldFlags);

        private static readonly List<AutoLocalizedFont> _targets = new List<AutoLocalizedFont>();
        private static AutoLocalizedFont[] _targetBuffer = new AutoLocalizedFont[0];

        //== 옮기기에서 빼는 글자(LanguageDropdown 의 언어 이름 글자).
        private static readonly HashSet<TMP_Text> _excludedTexts = new HashSet<TMP_Text>();

        //== 마지막 전환에서 놓은 그룹의 정리 대상. 주 폰트(_retargetFont)만 켜진 글자를 새 폰트로 옮기는 기준이고,
        //== 폴백 폰트까지 담은 집합은 꺼진 글자의 내부 캐시·textInfo·서브메시를 비우는 데만 씁니다(폴백이 다른 프리팹의 주 폰트일 수 있기 때문).
        //== 새 그룹, 대기 그룹, TMP 기본 폰트(각 폴백 포함)는 빼 둡니다. 이 집합은 놓은 폰트를 참조하므로 UnloadUnusedAssets 전에 비웁니다.
        //== Unity 오브젝트의 같음 비교는 인스턴스 기준이고 해시는 파괴된 뒤에도 같아, 이미 내려간 폰트를 붙잡은 글자도 찾을 수 있습니다.
        private static readonly HashSet<TMP_FontAsset> _staleFonts = new HashSet<TMP_FontAsset>();
        private static readonly HashSet<Material> _staleMaterials = new HashSet<Material>();
        private static TMP_FontAsset _retargetFont;

        //== 모으기용 버퍼. 호출마다 새 집합을 만들지 않으려고 재사용합니다.
        private static readonly HashSet<TMP_FontAsset> _fontScratch = new HashSet<TMP_FontAsset>();
        private static readonly HashSet<Material> _materialScratch = new HashSet<Material>();

        //== 파괴된 제외 글자를 목록에서 치우는 조건. 정리 때마다 델리게이트를 만들지 않게 한 번만 만듭니다.
        private static readonly Predicate<TMP_Text> _isDestroyedText = IsDestroyedText;

        private static LocalizedFontSettings _settings;
        private static IFontGroupLoader _loader;
        private static bool _isInitialized;

        //== 현재 그룹, 준비 단계에서 읽어 둔 대기 그룹, 적용 뒤 다음 프레임에 놓을 이전 그룹.
        private static FontGroup _current;
        private static string _currentKey;
        private static FontGroup _pending;
        private static string _pendingKey;
        private static string _pendingCode;
        private static FontGroup _previous;
        private static string _previousKey;

        //== 읽기 번호와 가장 최근 읽기의 키. 겹친 읽기 중 늦게 끝난 오래된 읽기는 자기 결과를 놓고 물러납니다.
        private static int _loadId;
        private static string _latestLoadKey;

        //== 현재 그룹이 바뀔 때마다 1 씩 늘립니다. AutoLocalizedFont 가 켜질 때 마지막으로 적용한 값과 비교해 다시 적용할지 정합니다.
        private static int _version;

        //== 도메인 리로드를 끈 에디터의 플레이 세대 번호. 이전 플레이의 비동기 흐름이 새 플레이의 상태를 건드리지 않게 합니다.
        private static int _epoch;

        private static bool _hasWarnedReflection;
        private static bool _hasWarnedExcludedFont;

        #endregion

        #region Events

        /// <summary>현재 폰트 그룹이 바뀌었을 때 보냅니다. AutoLocalizedFont 에 알린 뒤에 보냅니다. 인자는 새 그룹입니다.</summary>
        public static event Action<FontGroup> FontChanged;

        #endregion

        #region Properties

        /// <summary>Initialize 를 불렀는지.</summary>
        public static bool IsInitialized
        {
            get { return _isInitialized; }
        }

        /// <summary>지금 언어의 폰트 그룹. 아직 없거나 이 언어에 지정된 그룹이 없으면 null 입니다.</summary>
        public static FontGroup Current
        {
            get { return _current; }
        }

        /// <summary>
        /// 이전 폰트를 붙잡은 TMP 글자를 어디까지 정리할지. 기본값은 IncludeInactive 입니다.
        /// </summary>
        /// <remarks>정리 범위를 줄이면 이전 폰트가 메모리에서 내려가지 않거나(Resources) 놓은 폰트를 글자가 가리킬 수 있습니다(Addressables). StaleTextCleanup 설명을 보세요.</remarks>
        public static StaleTextCleanup StaleTextCleanup { get; set; } = StaleTextCleanup.IncludeInactive;

        //== 현재 그룹의 버전. AutoLocalizedFont 만 씁니다.
        internal static int Version
        {
            get { return _version; }
        }

        #endregion

        #region Public API

        /// <summary>
        /// 언어별 폰트를 켭니다. loader 를 생략하면 Resources 에서 읽습니다. Localizer.InitializeAsync 보다 먼저 부르는 것을 권합니다.
        /// </summary>
        public static void Initialize(LocalizedFontSettings settings, IFontGroupLoader loader = null)
        {
            if (settings == null)
            {
                Log.Error($"{LogTag} 설정(LocalizedFontSettings)이 null 입니다.", LogColor.Red);
                return;
            }

            if (_isInitialized)
            {
                Log.Warning($"{LogTag} 이미 초기화됐습니다. 설정을 바꾸려면 먼저 Shutdown 을 부르세요.", LogColor.Yellow);
                return;
            }

            _settings = settings;
            _loader = loader ?? new ResourcesFontGroupLoader();
            _isInitialized = true;
            Localizer.AddPreparer(_preparer);
            Localizer.BeforeTargetsNotified += _promoteHandler;

            //== Localizer 가 이미 준비됐으면 다음 언어 전환을 기다리지 않고 지금 언어의 그룹을 바로 읽어 적용합니다.
            //== 초기화가 진행 중이라 준비기 목록이 이미 복사됐다면, 첫 적용 훅(PromotePending)에서 같은 일을 합니다.
            if (Localizer.IsReady)
            {
                StartLoadCurrent();
            }
        }

        /// <summary>
        /// 언어별 폰트를 끕니다. 준비기 등록을 풀고 읽어 둔 그룹을 모두 놓습니다. 진행 중인 읽기는 끝나는 대로 스스로 놓습니다.
        /// </summary>
        /// <remarks>현재 그룹도 놓으므로, Addressables 로더라면 그 폰트를 쓰는 글자가 화면에 남아 있을 때 부르지 마세요(씬을 정리한 뒤 부르세요).</remarks>
        public static void Shutdown()
        {
            if (!_isInitialized)
            {
                return;
            }

            Localizer.RemovePreparer(_preparer);
            Localizer.BeforeTargetsNotified -= _promoteHandler;

            DiscardPending();
            ReleasePrevious();
            if (_current != null)
            {
                SafeRelease(_loader, _currentKey, _current);
            }

            _current = null;
            _currentKey = null;
            _settings = null;
            _loader = null;
            _isInitialized = false;
            _latestLoadKey = null;
            _loadId++;
            _version++;
        }

        /// <summary>지금 언어의 폰트 그룹. 코드에서 폰트를 직접 고를 때 씁니다. Current 와 같습니다.</summary>
        public static FontGroup GetGroup()
        {
            return _current;
        }

        /// <summary>
        /// 놓을 이전 그룹이 남아 있으면 지금 정리하고 놓습니다. 없으면 마지막 전환에서 놓은 폰트를 붙잡은 글자를 다시 한 번 정리합니다.
        /// </summary>
        /// <remarks>
        /// 언어 전환 뒤 꺼져 있던 화면을 열기 전처럼, 정리 시점을 직접 정하고 싶을 때 씁니다. 범위는 StaleTextCleanup 을 따릅니다.
        /// 다시 정리하는 대상은 마지막 전환의 것뿐이며, 정리한 뒤 그 기록을 비워 놓은 폰트를 더는 붙잡지 않습니다.
        /// </remarks>
        public static void CleanupNow()
        {
            if (_previous != null)
            {
                ReleasePrevious();
                return;
            }

            TMP_FontAsset currentFont = _current != null ? _current.Font : null;
            try
            {
                ExcludeKeptAssets();
                CleanupTexts(currentFont);
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} 글자 정리 중 예외 발생: {e}", LogColor.Red);
            }

            ClearStaleAssets();
        }

        /// <summary>
        /// 놓은 폰트를 붙잡은 글자를 정리한 뒤 Resources.UnloadUnusedAssets 를 부릅니다. 로딩 화면처럼 잠깐 멈춰도 되는 시점에 부르세요.
        /// </summary>
        /// <remarks>Resources 로더는 놓기만으로 메모리가 풀리지 않습니다. UnloadUnusedAssets 는 모든 에셋을 훑는 무거운 호출이라 전환마다 자동으로 부르지 않는 것이 기본입니다.</remarks>
        public static AsyncOperation UnloadUnusedFonts()
        {
            CleanupNow();
            ClearStaleAssets();
            return Resources.UnloadUnusedAssets();
        }

        #endregion

        #region Internal API - Targets

        //== AutoLocalizedFont 등록. Localizer 의 대상 목록과 같은 방식(자기 번호 기억, swap-remove)으로 O(1) 입니다.
        //== 폰트는 언어가 아니라 그룹이 바뀔 때만 다시 적용하면 되므로(언어가 달라도 그룹이 같을 수 있음) Localizer 목록과 따로 둡니다.
        internal static void RegisterTarget(AutoLocalizedFont target)
        {
            if (target == null)
            {
                return;
            }

            int index = target.FontTargetIndex;
            if (index >= 0 && index < _targets.Count && ReferenceEquals(_targets[index], target))
            {
                return;
            }

            target.FontTargetIndex = _targets.Count;
            _targets.Add(target);
        }

        internal static void UnregisterTarget(AutoLocalizedFont target)
        {
            if (target == null)
            {
                return;
            }

            int index = target.FontTargetIndex;
            target.FontTargetIndex = -1;
            if (index < 0 || index >= _targets.Count || !ReferenceEquals(_targets[index], target))
            {
                return;
            }

            int last = _targets.Count - 1;
            if (index != last)
            {
                AutoLocalizedFont moved = _targets[last];
                _targets[index] = moved;
                moved.FontTargetIndex = index;
            }

            _targets.RemoveAt(last);
        }

        //== 정리(새 폰트로 옮기기)에서 빼는 글자를 등록하고 풉니다. LanguageDropdown 이 언어 이름 글자에 씁니다.
        internal static void ExcludeText(TMP_Text text)
        {
            if (text != null)
            {
                _excludedTexts.Add(text);
            }
        }

        //== 파괴된 글자도 목록에서 빠지도록 Unity 의 null 비교 대신 참조 비교를 씁니다.
        internal static void IncludeText(TMP_Text text)
        {
            if ((object)text != null)
            {
                _excludedTexts.Remove(text);
            }
        }

        #endregion

        #region Private Helpers - Flow

        //== 준비 단계. 새 언어의 그룹을 읽어 대기시킵니다. 이 언어에 지정된 그룹이 없거나 지금과 같은 그룹이면 읽지 않고 성공입니다.
        //== 읽지 못하면 false 를 돌려 Localizer 가 전환을 취소하게 합니다.
        //== 읽는 사이 Shutdown 됐으면 결과를 그 로더로 놓고 true(폰트 없이 전환 계속)입니다.
        //== 더 새 읽기가 시작됐으면 결과를 놓고, 준비기에서 온 읽기면 true(전환은 폰트 없이 계속), LoadCurrent 에서 온 읽기면 false(올리지 않음)입니다.
        private static async BoolTask PrepareGroupAsync(string code, IProgress<float> progress, bool fromPreparer)
        {
            int epoch = _epoch;
            IFontGroupLoader loader = _loader;
            if (!_isInitialized || loader == null)
            {
                return true;
            }

            string key = _settings.GetGroupKey(code);
            if (key == null || (_current != null && string.Equals(key, _currentKey, StringComparison.Ordinal)))
            {
                //== 폰트를 바꾸지 않는 언어이거나 같은 그룹입니다. 다른 언어로 읽어 둔 대기 그룹이 있으면 놓습니다.
                DiscardPending();
                return true;
            }

            if (_pending != null && string.Equals(key, _pendingKey, StringComparison.Ordinal))
            {
                _pendingCode = code;
                return true;
            }

            DiscardPending();
            int loadId = ++_loadId;
            _latestLoadKey = key;

            FontGroup group;
            try
            {
                group = await loader.LoadAsync(key, progress);
            }
            catch (Exception e)
            {
                if (epoch == _epoch)
                {
                    if (loadId == _loadId)
                    {
                        _latestLoadKey = null;
                    }

                    Log.Error($"{LogTag} '{key}' 폰트 그룹 읽기 중 예외 발생({code}): {e}", LogColor.Red);
                }

                return false;
            }

            if (epoch != _epoch)
            {
                //== 이전 플레이의 읽기입니다. 그 핸들은 무효일 수 있어 놓지 않습니다.
                return false;
            }

            //== 가장 최근 읽기였으면 진행 중 표시를 지웁니다. 더 새 읽기가 있으면 그 키를 남겨 두어 아래에서 같은 키를 놓지 않게 합니다.
            if (loadId == _loadId)
            {
                _latestLoadKey = null;
            }

            if (!_isInitialized || !ReferenceEquals(loader, _loader))
            {
                //== 읽는 사이 Shutdown 됐습니다. 이 읽기의 결과만 같은 로더로 놓고, 전환은 폰트 없이 계속하게 합니다.
                if (group != null)
                {
                    SafeRelease(loader, key, group);
                }

                return true;
            }

            if (loadId != _loadId)
            {
                //== 더 새 읽기가 시작됐습니다. 같은 키를 다른 곳이 쓰고 있지 않을 때만 놓습니다(Addressables 로더는 같은 키의 핸들을 공유합니다).
                if (group != null && !IsKeyInUse(key))
                {
                    SafeRelease(loader, key, group);
                }

                return fromPreparer;
            }

            if (group == null || group.Font == null)
            {
                Log.Warning($"{LogTag} '{key}' 폰트 그룹을 읽지 못했거나 폰트가 비어 있습니다({code}).", LogColor.Yellow);
                if (group != null)
                {
                    SafeRelease(loader, key, group);
                }

                return false;
            }

            if (_pending != null)
            {
                DiscardPending();
            }

            _pending = group;
            _pendingKey = key;
            _pendingCode = code;
            return true;
        }

        //== Localizer 의 내부 훅. 언어 데이터가 바뀐 직후, UI 컴포넌트에 알리기 바로 전에 불립니다.
        //== 이 언어로 읽어 둔 대기 그룹이 있으면 현재 그룹으로 올리고 AutoLocalizedFont 들에 알립니다. 이전 그룹은 다음 프레임(FinishLanguage)에 놓습니다.
        //== 대기 그룹도 현재 그룹도 없으면(Localizer 초기화 도중 Initialize 해 준비기가 빠진 경우) 지금 언어의 그룹을 바로 읽기 시작합니다.
        private static void PromotePending(string code)
        {
            if (_pending == null || !string.Equals(_pendingCode, code, StringComparison.Ordinal))
            {
                if (_pending == null && _current == null && _isInitialized && _latestLoadKey == null && _settings.GetGroupKey(code) != null)
                {
                    StartLoadCurrent();
                }

                return;
            }

            //== 이전 전환의 정리가 아직 남아 있으면 먼저 끝냅니다(보통은 없습니다).
            if (_previous != null)
            {
                ReleasePrevious();
            }

            _previous = _current;
            _previousKey = _currentKey;
            _current = _pending;
            _currentKey = _pendingKey;
            _pending = null;
            _pendingKey = null;
            _pendingCode = null;
            _version++;

            WarnExcludedTextsUsingGroupFont();
            NotifyTargets();
            RaiseFontChanged(_current);
        }

        //== 준비기의 OnLanguageApplied. 성공이면 화면이 새 폰트로 그려진 다음 프레임이고, 실패면 바뀌지 않은 지금 언어 코드로 옵니다.
        //== 대기 그룹이 이 코드의 것이면(훅을 거치지 않은 경로) 지금 올리고, 다른 코드의 것이면(실패한 전환) 놓습니다. 그다음 이전 그룹을 정리합니다.
        private static void FinishLanguage(string code)
        {
            if (_pending != null)
            {
                if (string.Equals(_pendingCode, code, StringComparison.Ordinal))
                {
                    PromotePending(code);
                }
                else
                {
                    DiscardPending();
                }
            }

            ReleasePrevious();
        }

        private static void StartLoadCurrent()
        {
#if COCOALIB_UNITASK
            LoadCurrentAsync().Forget();
#else
            LoadCurrentAsync();
#endif
        }

        //== 지금 언어의 그룹을 읽어 바로 올리고 이전 그룹을 정리합니다. 언어 전환의 준비 단계 밖에서 그룹이 필요할 때 씁니다.
#if COCOALIB_UNITASK
        private static async Cysharp.Threading.Tasks.UniTaskVoid LoadCurrentAsync()
#else
        private static async void LoadCurrentAsync()
#endif
        {
            int epoch = _epoch;
            string code = Localizer.CurrentCode;
            try
            {
                bool prepared = await PrepareGroupAsync(code, null, false);
                if (epoch != _epoch || !_isInitialized)
                {
                    return;
                }

                if (prepared && string.Equals(code, Localizer.CurrentCode, StringComparison.Ordinal))
                {
                    PromotePending(code);
                    ReleasePrevious();
                }
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} 지금 언어의 폰트 적용 중 예외 발생({code}): {e}", LogColor.Red);
            }
        }

        private static bool IsKeyInUse(string key)
        {
            return string.Equals(key, _currentKey, StringComparison.Ordinal)
                || string.Equals(key, _pendingKey, StringComparison.Ordinal)
                || string.Equals(key, _previousKey, StringComparison.Ordinal)
                || string.Equals(key, _latestLoadKey, StringComparison.Ordinal);
        }

        private static void DiscardPending()
        {
            FontGroup pending = _pending;
            string key = _pendingKey;
            _pending = null;
            _pendingKey = null;
            _pendingCode = null;
            if (pending != null && !string.Equals(key, _currentKey, StringComparison.Ordinal))
            {
                SafeRelease(_loader, key, pending);
            }
        }

        //== 이전 그룹을 정리하고 놓습니다. 현재 그룹과 키가 같으면 놓지 않습니다.
        private static void ReleasePrevious()
        {
            FontGroup previous = _previous;
            string key = _previousKey;
            _previous = null;
            _previousKey = null;
            if (previous == null || string.Equals(key, _currentKey, StringComparison.Ordinal))
            {
                return;
            }

            TMP_FontAsset previousFont = previous.Font;
            TMP_FontAsset currentFont = _current != null ? _current.Font : null;

            try
            {
                ClearStaleAssets();
                CollectStaleAssets(previous);
                ExcludeKeptAssets();
                CleanupTexts(currentFont);
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} 이전 폰트 참조 정리 중 예외 발생: {e}", LogColor.Red);
            }

            try
            {
                UnregisterFromResourceManager(previousFont, currentFont);
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} TMP_ResourceManager 에서 이전 폰트를 빼는 중 예외 발생: {e}", LogColor.Red);
            }

            SafeRelease(_loader, key, previous);

            //== 정리 기록은 CleanupNow 를 위해 마지막 전환 것만 남깁니다. 다만 그 기록이 놓은 폰트를 참조하므로 UnloadUnusedAssets 전에는 비웁니다.
            if (_loader != null && _loader.UnloadUnusedAssetsAfterRelease)
            {
                ClearStaleAssets();
                Resources.UnloadUnusedAssets();
            }
        }

        private static void SafeRelease(IFontGroupLoader loader, string key, FontGroup group)
        {
            if (loader == null)
            {
                return;
            }

            try
            {
                loader.Release(key, group);
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} '{key}' 폰트 그룹 놓기 중 예외 발생: {e}", LogColor.Red);
            }
        }

        #endregion

        #region Private Helpers - Cleanup

        //== 이전 그룹의 주 폰트를 옮기기 기준으로 잡고, 주 폰트와 그 폴백 폰트(재귀), 그 머티리얼을 정리 대상에 더합니다.
        private static void CollectStaleAssets(FontGroup previous)
        {
            _retargetFont = previous.Font;

            _fontScratch.Clear();
            CollectFonts(previous.Font, _fontScratch);
            foreach (TMP_FontAsset font in _fontScratch)
            {
                _staleFonts.Add(font);
                if (font.material != null)
                {
                    _staleMaterials.Add(font.material);
                }
            }

            _fontScratch.Clear();
            _materialScratch.Clear();
            previous.CollectMaterials(_materialScratch);
            foreach (Material material in _materialScratch)
            {
                _staleMaterials.Add(material);
            }

            _materialScratch.Clear();
        }

        //== 지금 쓰는 폰트(새 그룹, 대기 그룹, TMP 기본 폰트와 각 폴백)와 그 머티리얼을 정리 대상에서 뺍니다.
        private static void ExcludeKeptAssets()
        {
            _fontScratch.Clear();
            _materialScratch.Clear();
            if (_current != null)
            {
                CollectFonts(_current.Font, _fontScratch);
                _current.CollectMaterials(_materialScratch);
            }

            if (_pending != null)
            {
                CollectFonts(_pending.Font, _fontScratch);
                _pending.CollectMaterials(_materialScratch);
            }

            CollectFonts(GetDefaultFont(), _fontScratch);
            foreach (TMP_FontAsset font in _fontScratch)
            {
                _staleFonts.Remove(font);
                if (font.material != null)
                {
                    _materialScratch.Add(font.material);
                }
            }

            foreach (Material material in _materialScratch)
            {
                _staleMaterials.Remove(material);
            }

            if (_retargetFont != null && _fontScratch.Contains(_retargetFont))
            {
                _retargetFont = null;
            }

            _fontScratch.Clear();
            _materialScratch.Clear();
        }

        private static void ClearStaleAssets()
        {
            _staleFonts.Clear();
            _staleMaterials.Clear();
            _retargetFont = null;
        }

        //== 폰트와 폴백 폰트를 재귀로 모읍니다. 이미 모은 폰트는 다시 들어가지 않아 순환 폴백에서도 끝납니다.
        private static void CollectFonts(TMP_FontAsset font, HashSet<TMP_FontAsset> into)
        {
            if (font == null || !into.Add(font))
            {
                return;
            }

            List<TMP_FontAsset> fallbacks = font.fallbackFontAssetTable;
            if (fallbacks == null)
            {
                return;
            }

            for (int i = 0; i < fallbacks.Count; i++)
            {
                CollectFonts(fallbacks[i], into);
            }
        }

        //== 이미 내려간(파괴된) 폰트도 찾아야 하므로 Unity 의 null 비교가 아니라 참조 비교로 비어 있는지만 봅니다.
        private static bool IsStale(TMP_FontAsset font)
        {
            return (object)font != null && _staleFonts.Contains(font);
        }

        private static bool IsStale(Material material)
        {
            return (object)material != null && _staleMaterials.Contains(material);
        }

        private static bool IsDestroyedText(TMP_Text text)
        {
            return text == null;
        }

        //== Unity 6.4 부터 정렬 인자(FindObjectsSortMode)를 받는 오버로드가 폐기됐습니다. 그 버전에서는 정렬 인자 없는 오버로드를 씁니다(6.4 문서가 권하는 형태).
        private static T[] FindAll<T>(FindObjectsInactive inactive) where T : UnityEngine.Object
        {
#if UNITY_6000_4_OR_NEWER
            return UnityEngine.Object.FindObjectsByType<T>(inactive);
#else
            return UnityEngine.Object.FindObjectsByType<T>(inactive, FindObjectsSortMode.None);
#endif
        }

        //== 정리 대상 폰트를 붙잡은 TMP 글자와 서브메시를 정리합니다. 씬의 TMP 글자를 한 번 훑으므로 언어 전환 때(또는 CleanupNow)만 부릅니다.
        private static void CleanupTexts(TMP_FontAsset currentFont)
        {
            StaleTextCleanup scope = StaleTextCleanup;
            if (scope == StaleTextCleanup.None || _staleFonts.Count == 0)
            {
                return;
            }

            _excludedTexts.RemoveWhere(_isDestroyedText);

            bool includeInactive = scope == StaleTextCleanup.IncludeInactive;
            if (includeInactive)
            {
                WarnMissingFieldsOnce();
            }

            TMP_Text[] texts = FindAll<TMP_Text>(includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude);
            for (int i = 0; i < texts.Length; i++)
            {
                TMP_Text text = texts[i];
                if (text == null || _excludedTexts.Contains(text))
                {
                    continue;
                }

                //== 옮기기는 이전 그룹의 주 폰트를 쓰는 글자만 합니다. 폴백 폰트는 다른 프리팹의 주 폰트일 수 있어 옮기지 않습니다.
                TMP_FontAsset font = text.font;
                bool retarget = (object)_retargetFont != null && currentFont != null && ReferenceEquals(font, _retargetFont);
                if (text.isActiveAndEnabled)
                {
                    //== 1) 켜진 글자는 새 폰트로 옮기고 메시를 바로 다시 만들어, 놓을 폰트로 그려진 메시가 남지 않게 합니다.
                    if (retarget)
                    {
                        text.font = currentFont;
                        text.ForceMeshUpdate();
                    }

                    continue;
                }

                if (!includeInactive)
                {
                    continue;
                }

                //== 2) 꺼진 글자. 폰트도 내부 현재 폰트도 정리 대상이 아니면 통째로 건너뜁니다.
                TMP_FontAsset internalFont = _currentFontAssetField != null ? _currentFontAssetField.GetValue(text) as TMP_FontAsset : null;
                if (!IsStale(font) && !IsStale(internalFont))
                {
                    continue;
                }

                if (retarget)
                {
                    text.font = currentFont;
                }

                if (_currentFontAssetField != null)
                {
                    _currentFontAssetField.SetValue(text, text.font);
                }

                if (_currentMaterialField != null && IsStale(_currentMaterialField.GetValue(text) as Material))
                {
                    _currentMaterialField.SetValue(text, text.fontSharedMaterial);
                }

                if (_cachedTextElementField != null)
                {
                    _cachedTextElementField.SetValue(text, null);
                }

                if (_textInfoField != null)
                {
                    ClearTextInfo(_textInfoField.GetValue(text) as TMP_TextInfo);
                }
            }

            if (includeInactive)
            {
                CleanupSubMeshes();
            }
        }

        //== 마지막으로 만든 글자·메시 정보에 남은 정리 대상 폰트와 머티리얼 참조를 지웁니다. 다시 켜지면 TMP 가 새로 채웁니다.
        private static void ClearTextInfo(TMP_TextInfo info)
        {
            if (info == null)
            {
                return;
            }

            TMP_CharacterInfo[] characters = info.characterInfo;
            if (characters != null)
            {
                for (int i = 0; i < characters.Length; i++)
                {
                    if (IsStale(characters[i].fontAsset))
                    {
                        characters[i].fontAsset = null;
                        characters[i].material = null;
                        characters[i].textElement = null;
                    }
                }
            }

            TMP_MeshInfo[] meshes = info.meshInfo;
            if (meshes != null)
            {
                for (int i = 0; i < meshes.Length; i++)
                {
                    if (IsStale(meshes[i].material))
                    {
                        meshes[i].material = null;
                    }
                }
            }
        }

        //== 꺼진 서브메시(폴백 폰트·스프라이트용 자식 메시)는 정리 대상 폰트와 머티리얼을 계속 들고 있어 비웁니다. 켜진 서브메시는 부모 글자의 메시 갱신이 다시 정합니다.
        private static void CleanupSubMeshes()
        {
            TMP_SubMeshUI[] uiSubMeshes = FindAll<TMP_SubMeshUI>(FindObjectsInactive.Include);
            for (int i = 0; i < uiSubMeshes.Length; i++)
            {
                TMP_SubMeshUI subMesh = uiSubMeshes[i];
                if (subMesh == null || subMesh.isActiveAndEnabled)
                {
                    continue;
                }

                if (IsStale(subMesh.fontAsset))
                {
                    subMesh.fontAsset = null;
                }

                if (IsStale(subMesh.sharedMaterial))
                {
                    subMesh.sharedMaterial = null;
                }
            }

            TMP_SubMesh[] worldSubMeshes = FindAll<TMP_SubMesh>(FindObjectsInactive.Include);
            for (int i = 0; i < worldSubMeshes.Length; i++)
            {
                TMP_SubMesh subMesh = worldSubMeshes[i];
                if (subMesh == null || subMesh.isActiveAndEnabled)
                {
                    continue;
                }

                if (IsStale(subMesh.fontAsset))
                {
                    subMesh.fontAsset = null;
                }

                if (IsStale(subMesh.sharedMaterial))
                {
                    subMesh.sharedMaterial = null;
                }
            }
        }

        //== TMP 는 쓴 폰트를 TMP_ResourceManager 에 등록해 두어, 놓은 뒤에도 참조가 남습니다. 기본 폰트(TMP_Settings)와 지금 폰트는 빼지 않습니다.
        //== TMP_ResourceManager.RemoveFontAsset 은 uGUI 2.0 문서에 있는 공개 API 입니다. 폴백 폰트는 기본 폰트의 폴백일 수도 있어 빼지 않습니다.
        private static void UnregisterFromResourceManager(TMP_FontAsset previousFont, TMP_FontAsset currentFont)
        {
            if (previousFont == null || previousFont == currentFont || previousFont == GetDefaultFont())
            {
                return;
            }

            TMP_ResourceManager.RemoveFontAsset(previousFont);
        }

        //== TMP Settings 에셋이 없으면 기본 폰트도 없는 것으로 봅니다.
        private static TMP_FontAsset GetDefaultFont()
        {
            try
            {
                return TMP_Settings.defaultFontAsset;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void WarnMissingFieldsOnce()
        {
            if (_hasWarnedReflection)
            {
                return;
            }

            if (_currentFontAssetField != null && _currentMaterialField != null && _cachedTextElementField != null && _textInfoField != null)
            {
                return;
            }

            _hasWarnedReflection = true;
            Log.Warning($"{LogTag} 이 TMP 버전에서 일부 내부 필드를 찾지 못해 그 정리는 건너뜁니다(m_currentFontAsset: {_currentFontAssetField != null}, m_currentMaterial: {_currentMaterialField != null}, m_cached_TextElement: {_cachedTextElementField != null}, m_textInfo: {_textInfoField != null}).", LogColor.Yellow);
        }

        //== 언어 이름 글자(정리 제외)가 그룹 폰트를 쓰면 다른 문자의 언어 이름이 깨질 수 있어 알립니다.
        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private static void WarnExcludedTextsUsingGroupFont()
        {
            if (_hasWarnedExcludedFont || _current == null || _current.Font == null)
            {
                return;
            }

            foreach (TMP_Text text in _excludedTexts)
            {
                if (text != null && text.font == _current.Font)
                {
                    _hasWarnedExcludedFont = true;
                    Log.Warning($"{LogTag} 언어 이름 글자 '{text.name}' 가 언어 그룹 폰트({_current.Font.name})를 씁니다. 모든 문자를 담은 별도 폰트를 Name Font 로 지정하세요.", LogColor.Yellow);
                    return;
                }
            }
        }

        #endregion

        #region Private Helpers - Notify

        //== 대상이 알림 안에서 다른 대상을 켜고 끌 수 있으므로 버퍼에 복사한 뒤 돕니다. 대상 하나의 예외가 나머지를 막지 않게 따로 잡습니다.
        private static void NotifyTargets()
        {
            int count = _targets.Count;
            if (count == 0)
            {
                return;
            }

            if (_targetBuffer.Length < count)
            {
                _targetBuffer = new AutoLocalizedFont[Math.Max(count, _targetBuffer.Length * 2)];
            }

            _targets.CopyTo(_targetBuffer);
            for (int i = 0; i < count; i++)
            {
                try
                {
                    _targetBuffer[i].OnFontGroupChanged();
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} 폰트 적용 중 예외 발생: {e}", LogColor.Red);
                }
            }

            Array.Clear(_targetBuffer, 0, count);
        }

        //== 구독자 하나의 예외가 나머지를 막지 않도록 개별로 호출합니다. 폰트가 바뀔 때만 불려 GetInvocationList 의 할당은 문제되지 않습니다.
        private static void RaiseFontChanged(FontGroup group)
        {
            Action<FontGroup> handlers = FontChanged;
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<FontGroup>)list[i]).Invoke(group);
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} {nameof(FontChanged)} 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        #endregion

        #region Domain Reload

#if UNITY_EDITOR
        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 상태가 남지 않게 합니다. 이전 플레이의 핸들은 무효일 수 있어 놓지 않고 참조만 버립니다.
        //== 세대 번호를 올려, 아직 기다리던 이전 플레이의 읽기가 깨어나도 새 플레이의 상태를 건드리지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _epoch++;
            _targets.Clear();
            _excludedTexts.Clear();
            _staleFonts.Clear();
            _staleMaterials.Clear();
            _retargetFont = null;
            _fontScratch.Clear();
            _materialScratch.Clear();
            _settings = null;
            _loader = null;
            _isInitialized = false;
            _current = null;
            _currentKey = null;
            _pending = null;
            _pendingKey = null;
            _pendingCode = null;
            _previous = null;
            _previousKey = null;
            _latestLoadKey = null;
            _loadId = 0;
            _version++;
            _hasWarnedReflection = false;
            _hasWarnedExcludedFont = false;
            StaleTextCleanup = StaleTextCleanup.IncludeInactive;
            FontChanged = null;
        }
#endif

        #endregion
    }
}
