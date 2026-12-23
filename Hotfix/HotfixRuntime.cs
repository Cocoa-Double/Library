using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

using Cocoa.Lib.Patch;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Hotfix
{
    /// <summary>
    /// 부팅 때 캐시에 받아 둔 코드 핫픽스를 검증해 올리고 슬롯에 대입합니다.
    /// </summary>
    /// <remarks>
    /// <para><b>언제</b></para>
    /// <para>
    /// RuntimeInitializeOnLoadMethod(BeforeSceneLoad) 에서 메인 스레드로 한 번만 돕니다. 첫 씬의 Awake 보다 먼저라 게임 코드가 원본 함수를 부르기 전에 패치가 걸립니다.
    /// AfterAssembliesLoaded 로 더 앞당기지 않은 이유: 그 시점의 persistentDataPath·Resources(공개키 Trust Store) 사용 가능 여부가 플랫폼마다 보장되지 않고(확인 필요),
    /// 설정(PatchBootOptions, 아래 속성)을 바꿀 기회가 없어지기 때문입니다. 대신 AfterAssembliesLoaded·BeforeSceneLoad 의 다른 초기화 코드는 패치 전 원본으로 돕니다(README 순서 주의).
    /// Mono 는 올린 어셈블리를 내릴 수 없어 실행 중 교체는 하지 않습니다. 새 패치는 PatchClient 가 슬롯에 받아 두고 다음 실행에서 효과가 납니다.
    /// 아래 설정 값을 바꾸려면 AfterAssembliesLoaded 시점의 [RuntimeInitializeOnLoadMethod] 에서 바꾸세요(BeforeSceneLoad 보다 먼저 돎).
    /// </para>
    /// <para><b>순서</b></para>
    /// <list type="number">
    /// <item>주입된 어셈블리를 찾아 빌드 ID 를 PatchBuildInfo.CodeBuildId 에 넣습니다(PatchClient 가 code 항목을 고를 때 씀). 없으면 끝(NotInjected).</item>
    /// <item>자동 적용(<see cref="AutoApplyOnBoot"/>)과 킬 스위치(PatchKillSwitch.IsCodeHotfixEnabled — 주입되지 않는 CocoaLib.Patch 에서 판단)를 봅니다.</item>
    /// <item>실행기(<see cref="Loader"/>)가 이 런타임을 지원하는지 봅니다. Mono 는 Assembly.Load, IL2CPP 는 HybridCLR 실행기(CocoaLib.Hotfix.HybridCLR, 선택)가 있어야 하며 없으면 Unsupported.</item>
    /// <item>code 슬롯이 비어 있으면 바로 끝냅니다(NoPatch). 있으면 슬롯의 매니페스트 서명을 PatchBootOptions 기준(채널, appId, 앱 버전, 이 빌드 ID, 만료 유예,
    /// code 종류의 슬롯 하한 이상 — 마지막으로 올렸거나 다시 찍은 sequence)으로 다시 확인합니다. 올릴 DLL 은 슬롯 기록(slot.json — 확인 때 걸러져 실제로 받아 둔 항목)에 있으면서
    /// 서명된 매니페스트에도 있는(항목 규칙 minAppVersion·buildId 를 다시 통과한) 이 빌드 ID 의 .dll 하나입니다. 슬롯 기록에 없는 항목(확인 때 꺼짐·다른 앱 버전·크기 초과로 걸러진 것)은
    /// 서명된 매니페스트에 있어도 올리지 않습니다. 그 DLL 의 SHA-256 을 대조하고, PDB 는 에디터와 Development Build 에서만 읽습니다.
    /// 실행기가 AOT 메타데이터 보충(<see cref="IHotfixAotMetadataLoader"/>, IL2CPP + HybridCLR)을 하면 같은 규칙(슬롯 기록 ∩ 서명된 매니페스트, 이 빌드 ID)으로
    /// "aotmeta.{어셈블리}" 항목도 골라 해시를 대조합니다. 하나라도 맞지 않으면 VerifyFailed 입니다.</item>
    /// <item>부팅 가드(HotfixBootGuard)로 이 패치가 크래시를 되풀이했는지 봅니다. 문턱을 넘었거나 이미 꺼진 패치면 코드 슬롯(active·previous)을 비우고
    /// 원본 코드로 돌아갑니다(RolledBack). 이전 슬롯은 부팅 하한보다 옛 매니페스트라 올릴 수 없기 때문입니다. 꺼진 패치 목록은 남깁니다.</item>
    /// <item>실행 중 표시를 쓰고, AOT 메타데이터를 먼저 보충한 뒤(실패하면 패치를 올리지 않고 LoadFailed — 원본 코드), DLL 을 올려 CocoaHotfixPatchEntry.Apply() 를 부릅니다.
    /// Apply 가 빌드 ID 를 대조하고 슬롯에 직접 대입합니다(리플렉션은 진입점 찾기 한 번).</item>
    /// </list>
    /// </remarks>
    public static class HotfixRuntime
    {
        #region Constants

        private const string LogTag = "[Hotfix]";

        #endregion

        #region Static Fields

        private static IHotfixAssemblyLoader _loader;
        private static IHotfixAssemblyLoader _platformLoader;
        private static IHotfixAssemblyLoader _defaultLoader;

        #endregion

        #region Properties

        /// <summary>부팅 때 자동으로 적용할지(기본 true).</summary>
        public static bool AutoApplyOnBoot { get; set; } = true;

        /// <summary>같은 패치로 안정되기 전에 끝난 실행이 몇 번이면 끌지(기본 3, 0 이면 끄지 않음).</summary>
        public static int CrashThreshold { get; set; } = 3;

        /// <summary>패치를 올린 뒤 이만큼(실제 시간, 초) 살아 있으면 안정으로 봅니다(기본 30).</summary>
        public static float StableSeconds { get; set; } = 30f;

        /// <summary>
        /// 실행기. 직접 넣지 않으면 플랫폼 실행기(IL2CPP 플레이어에서 HybridCLR 실행기가 등록한 것), 그것도 없으면 Mono 면 MonoHotfixAssemblyLoader, 아니면 NullHotfixAssemblyLoader.
        /// 직접 넣은 값이 언제나 먼저입니다. null 을 넣으면 기본으로 돌아갑니다.
        /// </summary>
        public static IHotfixAssemblyLoader Loader
        {
            get
            {
                if (_loader != null)
                {
                    return _loader;
                }

                if (_platformLoader != null)
                {
                    return _platformLoader;
                }

                if (_defaultLoader == null)
                {
                    MonoHotfixAssemblyLoader mono = new MonoHotfixAssemblyLoader();
                    _defaultLoader = mono.IsSupported ? (IHotfixAssemblyLoader)mono : new NullHotfixAssemblyLoader();
                }

                return _defaultLoader;
            }
            set { _loader = value; }
        }

        /// <summary>이번 실행의 결과.</summary>
        public static HotfixBootStatus Status { get; private set; }

        /// <summary>적용한 패치의 키(DLL 의 SHA-256). 없으면 null.</summary>
        public static string AppliedPatchKey { get; private set; }

        /// <summary>대입한 슬롯 수.</summary>
        public static int AppliedSlotCount { get; private set; }

        #endregion

        #region Boot

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Boot()
        {
            try
            {
                HotfixRegistry.Rescan();
                PatchBuildInfo.CodeBuildId = HotfixRegistry.BuildId;
                if (HotfixRegistry.InjectedAssemblies.Count == 0)
                {
                    Status = HotfixBootStatus.NotInjected;
                    return;
                }

#if UNITY_EDITOR
                //== 도메인 리로드 없이 Play 를 다시 들어오면 지난 Play 의 슬롯 값이 남아 있습니다. 매번 원본에서 시작합니다.
                for (int i = 0; i < HotfixRegistry.InjectedAssemblies.Count; i++)
                {
                    HotfixRegistry.ClearSlots(HotfixRegistry.InjectedAssemblies[i]);
                }

                if (HotfixEditorBridge.TryApplyPendingEditorPatch(out int editorCount))
                {
                    Status = HotfixBootStatus.AppliedUnsignedInEditor;
                    AppliedSlotCount = editorCount;
                    return;
                }
#endif

                string root = PatchBootOptions.ResolveRoot();
                Status = ApplyFromCache(root, HotfixRegistry.BuildId, out string patchKey, out int count);
                AppliedPatchKey = patchKey;
                AppliedSlotCount = count;
                if (Status == HotfixBootStatus.Applied)
                {
                    HotfixBootGuardDriver.Launch(GuardPath(root), StableSeconds);
                    Log.Info($"{LogTag} 패치 {Short(patchKey)} 를 적용했습니다(슬롯 {count} 개, 실행기 {Loader.Name}).");
                }
            }
            catch (Exception e)
            {
                Status = HotfixBootStatus.LoadFailed;
                Log.Error($"{LogTag} 부팅 적용 중 예외: {e}");
            }
        }

        #endregion

        #region Internal API

        //== 부팅 적용의 본체. 테스트가 임시 폴더와 가짜 실행기로 부릅니다.
        internal static HotfixBootStatus ApplyFromCache(string root, string buildId, out string patchKey, out int count)
        {
            patchKey = null;
            count = 0;
            if (!AutoApplyOnBoot || !PatchKillSwitch.IsCodeHotfixEnabled)
            {
                return HotfixBootStatus.Disabled;
            }

            if (!Loader.IsSupported)
            {
                Log.Warning($"{LogTag} 실행기 {Loader.Name} 는 패치를 올릴 수 없습니다. 원본 코드로 동작합니다.");
                return HotfixBootStatus.Unsupported;
            }

            PatchCacheSlots slots = new PatchCacheSlots(root);
            string guardPath = GuardPath(root);

            IHotfixAotMetadataLoader metadataLoader = Loader as IHotfixAotMetadataLoader;
            HotfixBootStatus status = TryLoadVerified(slots, buildId, metadataLoader != null, out PatchEntry entry, out byte[] dll, out byte[] pdb, out List<KeyValuePair<string, byte[]>> metadata);
            if (status != HotfixBootStatus.Applied)
            {
                return status;
            }

            patchKey = entry.sha256.ToLowerInvariant();
            HotfixBootGuard.Decision decision = HotfixBootGuard.Decide(HotfixBootGuard.Read(guardPath), patchKey, CrashThreshold, out HotfixBootGuard.State next);
            HotfixBootGuard.Write(guardPath, next);
            if (decision != HotfixBootGuard.Decision.Apply)
            {
                //== 이전 슬롯은 부팅 하한보다 옛 매니페스트라 어차피 올릴 수 없으므로, 코드 슬롯을 비우고 원본 코드로 돌아갑니다.
                //== 꺼진 패치 목록(부팅 가드)은 남겨 같은 패치를 다시 받지 않게 합니다. 서버가 새 패치를 올리면 다음 확인에서 받습니다.
                Log.Error(decision == HotfixBootGuard.Decision.DisableNow
                    ? $"{LogTag} 패치 {Short(patchKey)} 적용 뒤 비정상 종료가 {next.Failures} 번 이어져 패치를 끄고 원본 코드로 돌아갑니다."
                    : $"{LogTag} 패치 {Short(patchKey)} 는 반복된 비정상 종료로 꺼져 있어 원본 코드로 돌아갑니다.");
                slots.Deactivate(PatchKind.Code);
                patchKey = null;
                return HotfixBootStatus.RolledBack;
            }

            try
            {
                //== AOT 메타데이터를 패치보다 먼저 보충합니다. 하나라도 실패하면 패치 코드가 실행 중에 없는 제네릭으로 예외를 낼 수 있어 올리지 않습니다.
                for (int i = 0; metadataLoader != null && i < metadata.Count; i++)
                {
                    if (!metadataLoader.LoadMetadata(metadata[i].Key, metadata[i].Value, out string error))
                    {
                        HotfixBootGuard.SetRunning(guardPath, false, false);
                        Log.Error($"{LogTag} AOT 메타데이터 {metadata[i].Key} 를 보충하지 못해 패치 {Short(patchKey)} 를 올리지 않고 원본 코드로 동작합니다: {error}");
                        patchKey = null;
                        return HotfixBootStatus.LoadFailed;
                    }
                }

                Assembly assembly = Loader.Load(dll, pdb);
                int applied = InvokeEntry(assembly);
                if (applied < 0)
                {
                    HotfixBootGuard.SetRunning(guardPath, false, true);
                    Log.Warning($"{LogTag} 패치 {Short(patchKey)} 는 다른 빌드용이라 적용하지 않았습니다.");
                    return HotfixBootStatus.BuildMismatch;
                }

                count = applied;
                return HotfixBootStatus.Applied;
            }
            catch (Exception e)
            {
                //== Apply 가 슬롯 몇 개를 대입한 뒤 예외로 끝났으면 반쯤 적용된 상태가 남습니다. 모든 주입 어셈블리의 슬롯을 비워 원본 코드로 돌아갑니다.
                ClearAllSlots();
                HotfixBootGuard.SetRunning(guardPath, false, false);
                Log.Error($"{LogTag} 패치 {Short(patchKey)} 를 올리지 못해 원본 코드로 돌아갑니다: {e}");
                return HotfixBootStatus.LoadFailed;
            }
        }

        //== 플랫폼 실행기(IL2CPP 의 HybridCLR 실행기)를 등록합니다. 사용자가 Loader 에 직접 넣은 값은 바꾸지 않습니다(그 값이 언제나 먼저).
        internal static void RegisterPlatformLoader(IHotfixAssemblyLoader loader)
        {
            _platformLoader = loader;
        }

        //== 진입 타입을 찾아 Apply() 를 부릅니다. 대입한 슬롯 수, 빌드가 다르면 -1.
        internal static int InvokeEntry(Assembly assembly)
        {
            Type entry = assembly.GetType(HotfixNames.PatchEntryType, true);
            MethodInfo apply = entry.GetMethod(HotfixNames.PatchEntryMethod, BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (apply == null || apply.ReturnType != typeof(int))
            {
                throw new MissingMethodException(HotfixNames.PatchEntryType, HotfixNames.PatchEntryMethod);
            }

            try
            {
                return (int)apply.Invoke(null, null);
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                throw e.InnerException;
            }
        }

        internal static string GuardPath(string root)
        {
            return Path.Combine(Path.Combine(root, PatchKind.Code), HotfixBootGuard.FileName);
        }

        #endregion

        #region Private Helpers

        private static HotfixBootStatus TryLoadVerified(PatchCacheSlots slots, string buildId, bool withMetadata, out PatchEntry entry, out byte[] dll, out byte[] pdb,
                                                        out List<KeyValuePair<string, byte[]>> metadata)
        {
            entry = null;
            dll = null;
            pdb = null;
            metadata = new List<KeyValuePair<string, byte[]>>();

            //== 슬롯이 비어 있으면 서명 확인(공개키 로드) 없이 바로 끝냅니다. 대부분의 부팅이 이 경로입니다.
            if (slots.ReadActiveRecord(PatchKind.Code).entries.Count == 0)
            {
                return HotfixBootStatus.NoPatch;
            }

            //== 슬롯의 매니페스트를 다시 확인하고, 그 매니페스트가 말하는 항목·해시만 믿습니다(slot.json 은 서명이 없어 목록 참고용).
            PatchValidationResult signed = PatchSlotVerifier.VerifyActiveForBoot(slots, PatchKind.Code, buildId);
            if (!signed.IsOk)
            {
                Log.Error($"{LogTag} 저장된 매니페스트를 다시 확인하지 못했습니다: {signed}");
                return HotfixBootStatus.VerifyFailed;
            }

            //== 후보 = 슬롯 기록의 id ∩ 서명된 매니페스트. 기록은 확인 때 이 앱에서 걸러진(꺼짐·다른 앱 버전·크기 초과) 항목을 빼고 실제로 받아 둔 목록이라,
            //== 매니페스트 전체에서 고르면 걸러진 DLL 이 이전 슬롯이 남긴 같은 해시의 blob 으로 올라갈 수 있습니다. 해시·크기는 서명된 항목의 값만 믿습니다.
            PatchSlotRecord record = slots.ReadActiveRecord(PatchKind.Code);
            for (int i = 0; i < record.entries.Count; i++)
            {
                string id = record.entries[i]?.id;
                if (id == null || IsAotMetadataId(id) || !id.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                PatchEntry candidate = PatchSlotVerifier.FindSigned(signed.Manifest, PatchKind.Code, id);
                if (candidate != null && string.Equals(candidate.buildId, buildId, StringComparison.OrdinalIgnoreCase))
                {
                    entry = candidate;
                    break;
                }
            }

            if (entry == null)
            {
                return HotfixBootStatus.NoPatch;
            }

            dll = PatchSlotVerifier.ReadVerified(slots, PatchKind.Code, entry);
            if (dll == null)
            {
                Log.Error($"{LogTag} 캐시의 패치 DLL 이 서명된 매니페스트와 다릅니다.");
                return HotfixBootStatus.VerifyFailed;
            }

            //== AOT 메타데이터: 서명된 매니페스트가 이 빌드에 요구하는 aotmeta 는 전부 있어야 합니다. 하나라도 슬롯 기록에 없으면(확인 때 크기 초과 등으로 걸러짐)
            //== 패치가 실행 중 없는 제네릭으로 예외를 낼 수 있어 패치를 올리지 않습니다. 보충하는 실행기일 때만 봅니다(Mono 는 필요 없음).
            List<PatchEntry> signedEntries = signed.Manifest.entries ?? new List<PatchEntry>();
            for (int i = 0; withMetadata && i < signedEntries.Count; i++)
            {
                PatchEntry signedMetadata = signedEntries[i];
                if (signedMetadata == null || signedMetadata.kind != PatchKind.Code || !IsAotMetadataId(signedMetadata.id)
                    || !string.Equals(signedMetadata.buildId, buildId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                PatchEntry recorded = record.Find(signedMetadata.id);
                if (recorded == null || !PatchHash.HexEquals(recorded.sha256, signedMetadata.sha256))
                {
                    Log.Error($"{LogTag} 패치에 필요한 AOT 메타데이터 '{signedMetadata.id}' 를 받아 두지 않아(크기 초과 등으로 걸러짐) 패치를 올리지 않습니다.");
                    return HotfixBootStatus.LoadFailed;
                }

                byte[] bytes = PatchSlotVerifier.ReadVerified(slots, PatchKind.Code, signedMetadata);
                if (bytes == null)
                {
                    Log.Error($"{LogTag} 캐시의 AOT 메타데이터 '{signedMetadata.id}' 가 서명된 매니페스트와 다릅니다.");
                    return HotfixBootStatus.VerifyFailed;
                }

                metadata.Add(new KeyValuePair<string, byte[]>(signedMetadata.id.Substring(HotfixNames.AotMetadataPrefix.Length), bytes));
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            //== PDB 는 예외 스택의 줄 번호용이라 개발 빌드에서만 읽습니다(출시 빌드의 부팅 시간·메모리 절약).
            string pdbId = entry.id.Substring(0, entry.id.Length - 4) + ".pdb";
            pdb = PatchSlotVerifier.ReadVerified(slots, PatchKind.Code, PatchSlotVerifier.FindSigned(signed.Manifest, PatchKind.Code, pdbId));
#endif
            return HotfixBootStatus.Applied;
        }

        //== code 항목 id 가 AOT 메타데이터("aotmeta.{어셈블리}")인지.
        internal static bool IsAotMetadataId(string id)
        {
            return id != null && id.Length > HotfixNames.AotMetadataPrefix.Length && id.StartsWith(HotfixNames.AotMetadataPrefix, StringComparison.Ordinal);
        }

        private static void ClearAllSlots()
        {
            try
            {
                HotfixRegistry.Rescan();
                IReadOnlyList<Assembly> assemblies = HotfixRegistry.InjectedAssemblies;
                for (int i = 0; i < assemblies.Count; i++)
                {
                    HotfixRegistry.ClearSlots(assemblies[i]);
                }
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} 슬롯을 비우지 못했습니다: {e}");
            }
        }

        private static string Short(string key)
        {
            return string.IsNullOrEmpty(key) ? "(없음)" : key.Length > 12 ? key.Substring(0, 12) : key;
        }

        #endregion
    }
}
