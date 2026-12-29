using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Mono.Cecil;
using Mono.Cecil.Cil;

using Cocoa.Lib.Hotfix;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// Mono.Cecil 로 대상 메서드 시작에 원격 패치 분기를 넣는 IL 주입기입니다. UnityEditor 를 쓰지 않아 테스트가 픽스처 DLL 에 바로 씁니다.
    /// </summary>
    /// <remarks>
    /// <para><b>넣는 IL</b></para>
    /// <code>
    /// ldsfld   __HotfixSlots::S_3          // 패치 델리게이트
    /// dup
    /// brfalse.s POP                        // 없으면 원래 본문으로
    /// ldarg.0 … ldarg.n                    // 인스턴스면 this 가 첫 인자(구조체는 ref this)
    /// callvirt Invoke
    /// ret
    /// POP: pop
    /// ORIG: (원래 첫 명령어)
    /// </code>
    /// <para>
    /// 패치가 없을 때 비용은 정적 필드 읽기, dup, 분기, pop 이고 할당이 없습니다. 원래 첫 명령어 앞에 끼워 넣기만 하므로 원래 본문 안의 분기·예외 블록은 그대로 그 명령어를 가리킵니다.
    /// 넣은 뒤 본문 전체를 <see cref="HotfixIl.Optimize"/> 로 짧은 형식(ldarg.s, brfalse.s …)으로 맞춰 크기를 줄입니다. 최대 스택 크기는 Cecil 이 쓰기 때문에 다시 계산합니다.
    /// </para>
    /// <para><b>슬롯</b></para>
    /// <para>
    /// 어셈블리마다 internal static class __HotfixSlots 를 만들고 메서드마다 public static 델리게이트 필드(S_번호)를 둡니다. 정적 생성자가 없고 beforefieldinit 이라
    /// 필드 읽기에 타입 초기화 검사 비용이 거의 없습니다. 번호는 메서드 전체 이름 순이라 같은 소스는 같은 번호를 받습니다.
    /// 델리게이트 타입은 인자 16 개 이하이고 ref/out/in, 포인터, Span 같은 ref struct 가 없으면 System.Func/Action 을 다시 씁니다(대상 어셈블리가 참조하는 코어 라이브러리 — netstandard 또는 mscorlib — 의 것).
    /// 그 밖(인자 17 개 이상, 구조체 인스턴스의 ref this, 확인할 수 없는 값 타입 포함)은 시그니처마다 중첩 델리게이트 타입 Sig_번호를 만듭니다.
    /// 확인할 수 없는 값 타입을 Func 의 타입 인자로 넣었다가 ref struct 로 밝혀지면 슬롯 클래스 전체가 로드에 실패하므로, 모르면 언제나 Sig 쪽을 고릅니다.
    /// </para>
    /// <para><b>빌드 ID</b></para>
    /// <para>
    /// 어셈블리마다 자기 ID = SHA-256(이름, 주입 후 내용 해시, 플레이어 지문) 앞 32 자를 __HotfixSlots.BuildId 상수와 GetBuildId() 로 넣습니다.
    /// 플레이어 지문(<see cref="ComputeFingerprint"/>)은 Unity 버전·스크립팅 백엔드·플랫폼·development 여부와 모든 플레이어 스크립트 DLL 의 이름:MVID 를 합친 값이라,
    /// 주입하지 않은 어셈블리만 바뀐 빌드도 다른 ID 를 받습니다(패치가 다른 빌드에 잘못 올라가지 않게). 런타임 코드 빌드 ID 는 어셈블리 ID 들을 정렬해 '+' 로 이은 값이며(<see cref="CombineBuildIds"/>),
    /// hotfix-map 의 최상위 buildId 와 매니페스트 code 항목의 buildId 가 이 값입니다. 패치 Apply 는 어셈블리마다 따로 대조합니다.
    /// </para>
    /// <para>
    /// 주입한 어셈블리에는 그 어셈블리의 map 기록을 리소스(<see cref="MapResourceName"/>)로 넣어 둡니다. Bee 증분 빌드가 이미 주입된 DLL 을 다시 넘기면 두 번 주입하지 않고,
    /// 넣어 둔 기록의 내용 해시·지문·ID 가 지금과 같은지 확인합니다. 다르면 <see cref="HotfixBuildMismatchException"/> 을 던집니다(Clean Build 필요).
    /// </para>
    /// <para><b>접근 통로와 그 밖의 생성물</b></para>
    /// <list type="bullet">
    /// <item>T/__HotfixAccess: 주입한 메서드가 있는 타입 T(와 그 중첩 타입) 안의 internal 중첩 클래스입니다. 범위는 <see cref="HotfixInjectionOptions.AccessorScope"/> 를 따릅니다.
    /// private·protected 필드(ref 반환 F_, readonly 는 값 반환 R_), 메서드(호출 전달 M_), 생성자(N_)를 AggressiveInlining 정적 메서드로 엽니다.
    /// private 은 같은 어셈블리라도 선언 타입 밖에서 접근할 수 없어 타입마다 안쪽에 둡니다. private 중첩 타입은 바깥 타입의 통로 클래스가 전달합니다. 패치 빌더가 패치 IL 의 private 접근을 이리로 돌립니다.</item>
    /// <item>[assembly: InternalsVisibleTo("CocoaHotfixPatch")]: internal 멤버는 통로 없이 직접 씁니다.</item>
    /// <item>__HotfixInjected 표시 타입과 map 리소스.</item>
    /// <item>Cocoa.Hotfix.Generated.PreserveAttribute: 게임 코드가 부르지 않는 생성물(통로, 원본 사본, GetBuildId)을 UnityLinker 가 지우지 않게 붙입니다. 추가 보존 범위는 link.xml(<see cref="HotfixLinkXml"/>)로 정합니다.</item>
    /// </list>
    /// </remarks>
    public sealed partial class HotfixInjector
    {
        #region Constants

        /// <summary>주입한 어셈블리에 넣는 map 기록 리소스 이름.</summary>
        public const string MapResourceName = "CocoaHotfix.map.json";

        private const string GeneratedNamespace = "Cocoa.Hotfix.Generated";
        private const string PreserveName = "PreserveAttribute";
        private const int MaxFuncArguments = 16;

        #endregion

        #region Fields

        private readonly HotfixInjectionOptions _options;

        //== 어셈블리 하나를 주입하는 동안만 쓰는 상태.
        private ModuleDefinition _module;
        private IMetadataScope _corlib;
        private TypeDefinition _slots;
        private MethodReference _preserveCtor;
        private Dictionary<string, TypeReference> _signatureTypes;
        private HashSet<string> _funcActionTypes;
        private HotfixInjectionStats _stats;

        #endregion

        #region Constructors

        public HotfixInjector(HotfixInjectionOptions options)
        {
            _options = options ?? new HotfixInjectionOptions();
        }

        #endregion

        #region Public API - Inject

        /// <summary>메모리에 읽은 어셈블리에 주입합니다. 쓰기는 호출하는 쪽이 합니다. 빌드 ID 는 넣지 않습니다(<see cref="SetBuildId"/>).</summary>
        public HotfixInjectionResult Inject(AssemblyDefinition assembly)
        {
            HotfixInjectionResult result = new HotfixInjectionResult { AssemblyName = assembly.Name.Name };
            result.Map.name = result.AssemblyName;
            ModuleDefinition module = assembly.MainModule;

            if (module.GetType(HotfixNames.InjectedMarkerType) != null)
            {
                throw new InvalidOperationException($"{result.AssemblyName} 는 이미 주입된 어셈블리입니다. InjectFiles 는 넣어 둔 기록으로 확인합니다.");
            }

            List<HotfixCandidate> candidates = HotfixTargetSelector.Select(assembly, _options);
            List<MethodDefinition> targets = new List<MethodDefinition>();
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Selected)
                {
                    targets.Add(candidates[i].Method);
                    if (candidates[i].Reason != null)
                    {
                        result.Warnings.Add($"{candidates[i].Method.FullName}: {candidates[i].Reason}");
                    }
                }
                else
                {
                    result.Map.excluded.Add(new HotfixMapExclusion { method = candidates[i].Method.FullName, reason = candidates[i].Reason });
                    if (HotfixTargetSelector.IsDirectlyMarked(candidates[i].Method)
                        || (candidates[i].Reason != null && candidates[i].Reason.EndsWith("(타입 표시 [Hotfixable])", StringComparison.Ordinal)))
                    {
                        result.Warnings.Add($"[Hotfixable] 을 붙였지만 주입하지 않았습니다: {candidates[i].Method.FullName} — {candidates[i].Reason}");
                    }

                    if (candidates[i].Reason != null && candidates[i].Reason.EndsWith("자동 주입)", StringComparison.Ordinal))
                    {
                        result.Stats.AutoExcluded++;
                    }
                }
            }

            if (targets.Count == 0)
            {
                result.Skipped = true;
                result.SkipReason = candidates.Count == 0 ? "대상 없음" : "후보가 모두 제외됨";
                return result;
            }

            _module = module;
            _corlib = module.TypeSystem.CoreLibrary;
            _signatureTypes = new Dictionary<string, TypeReference>(StringComparer.Ordinal);
            _funcActionTypes = new HashSet<string>(StringComparer.Ordinal);
            _stats = result.Stats;
            try
            {
                using (HotfixIlHash.Hasher hasher = new HotfixIlHash.Hasher())
                {
                    _preserveCtor = CreatePreserveAttribute();
                    _slots = new TypeDefinition(string.Empty, HotfixNames.SlotsType,
                        TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
                        module.TypeSystem.Object);
                    AddPreserve(_slots);
                    module.Types.Add(_slots);
                    _stats.AddedTypes++;

                    HashSet<TypeDefinition> owners = new HashSet<TypeDefinition>();
                    for (int i = 0; i < targets.Count; i++)
                    {
                        MethodDefinition method = targets[i];
                        string ilHash = hasher.Compute(method);
                        string originalName = string.Empty;
                        if (_options.GenerateOriginalCopy)
                        {
                            MethodDefinition copy = CloneMethod(method, UniqueName(method.DeclaringType, method.Name + HotfixNames.OriginalSuffix));
                            HotfixIl.Optimize(copy.Body);
                            AddPreserve(copy);
                            method.DeclaringType.Methods.Add(copy);
                            originalName = copy.Name;
                            result.AddedIlBytes += HotfixIl.CodeSize(copy.Body);
                        }

                        TypeReference delegateType = GetDelegateType(method, out MethodReference invoke);
                        FieldDefinition slot = new FieldDefinition("S_" + i.ToString(CultureInfo.InvariantCulture), FieldAttributes.Public | FieldAttributes.Static, delegateType);
                        _slots.Fields.Add(slot);
                        result.AddedIlBytes += InsertPrologue(method, slot, invoke);
                        owners.Add(method.DeclaringType);
                        _stats.Slots++;

                        result.Map.slots.Add(new HotfixMapSlot
                        {
                            field = slot.Name,
                            method = method.FullName,
                            declaringType = method.DeclaringType.FullName,
                            name = method.Name,
                            signature = HotfixIlHash.Signature(method),
                            signatureHash = HotfixIlHash.SignatureHash(method),
                            ilHash = ilHash,
                            delegateType = delegateType.FullName,
                            hasThis = method.HasThis,
                            originalCopy = originalName
                        });
                    }

                    //== 통로 범위가 None 이어도 원본 복사본(__orig)을 만들었으면 그 통로는 만듭니다(패치가 원래 동작을 부를 길).
                    if (_options.AccessorScope != HotfixAccessorScope.None || _options.GenerateOriginalCopy)
                    {
                        result.AddedIlBytes += GenerateAccessors(owners, result.Map);
                    }

                    AddInternalsVisibleTo(assembly);
                    TypeDefinition marker = new TypeDefinition(string.Empty, HotfixNames.InjectedMarkerType,
                        TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
                        module.TypeSystem.Object);
                    AddPreserve(marker);
                    module.Types.Add(marker);
                    _stats.AddedTypes++;
                    if (_options.HybridClr)
                    {
                        result.HybridClr = true;
                        TypeDefinition hybridMarker = new TypeDefinition(string.Empty, HotfixNames.HybridClrMarkerType,
                            TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
                            module.TypeSystem.Object);
                        AddPreserve(hybridMarker);
                        module.Types.Add(hybridMarker);
                        _stats.AddedTypes++;
                    }

                    result.ContentHash = ComputeContentHash(assembly, hasher);
                    result.Map.contentHash = result.ContentHash;
                    return result;
                }
            }
            finally
            {
                _module = null;
                _corlib = null;
                _slots = null;
                _preserveCtor = null;
                _signatureTypes = null;
                _funcActionTypes = null;
                _stats = null;
            }
        }

        /// <summary>
        /// 슬롯 클래스에 빌드 ID 상수(BuildId)와 그 값을 돌려주는 GetBuildId() 를 넣습니다.
        /// </summary>
        public static void SetBuildId(AssemblyDefinition assembly, string buildId)
        {
            ModuleDefinition module = assembly.MainModule;
            TypeDefinition slots = module.GetType(HotfixNames.SlotsType) ?? throw new InvalidOperationException("주입되지 않은 어셈블리입니다.");
            if (ReadBuildId(slots) != null)
            {
                throw new InvalidOperationException("빌드 ID 가 이미 있습니다.");
            }

            FieldDefinition field = new FieldDefinition(HotfixNames.BuildIdField, FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, module.TypeSystem.String)
            {
                Constant = buildId
            };
            slots.Fields.Add(field);

            MethodDefinition getter = new MethodDefinition(HotfixNames.BuildIdMethod, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.String);
            ILProcessor il = getter.Body.GetILProcessor();
            il.Emit(OpCodes.Ldstr, buildId);
            il.Emit(OpCodes.Ret);
            slots.Methods.Add(getter);

            //== 패치만 부르는 메서드라 UnityLinker 가 지우지 않게 표시합니다.
            TypeDefinition preserve = module.GetType(GeneratedNamespace, PreserveName);
            if (preserve != null)
            {
                for (int i = 0; i < preserve.Methods.Count; i++)
                {
                    if (preserve.Methods[i].IsConstructor && !preserve.Methods[i].IsStatic)
                    {
                        getter.CustomAttributes.Add(new CustomAttribute(preserve.Methods[i]));
                        field.CustomAttributes.Add(new CustomAttribute(preserve.Methods[i]));
                        break;
                    }
                }
            }
        }

        /// <summary>슬롯 클래스의 BuildId 상수. 없으면 null.</summary>
        public static string ReadBuildId(TypeDefinition slots)
        {
            for (int i = 0; slots != null && i < slots.Fields.Count; i++)
            {
                if (slots.Fields[i].Name == HotfixNames.BuildIdField)
                {
                    return slots.Fields[i].Constant as string;
                }
            }

            return null;
        }

        /// <summary>어셈블리의 모든 필드·메서드 본문 해시를 합친 값. 빌드 ID 상수와 GetBuildId() 는 빼므로 SetBuildId 전후가 같습니다.</summary>
        public static string ComputeContentHash(AssemblyDefinition assembly)
        {
            using (HotfixIlHash.Hasher hasher = new HotfixIlHash.Hasher())
            {
                return ComputeContentHash(assembly, hasher);
            }
        }

        /// <summary>어셈블리 하나의 빌드 ID(16 진수 32 자) = SHA-256(이름, 내용 해시, 플레이어 지문) 앞 32 자.</summary>
        public static string ComputeAssemblyBuildId(string assemblyName, string contentHash, string fingerprint)
        {
            return HotfixIlHash.Hash(assemblyName + "\n" + contentHash + "\n" + (fingerprint ?? string.Empty)).Substring(0, 32);
        }

        /// <summary>어셈블리 ID 들을 정렬해 '+' 로 이은 코드 빌드 ID(런타임 HotfixRegistry.BuildId 와 같은 규칙).</summary>
        public static string CombineBuildIds(IEnumerable<string> assemblyBuildIds)
        {
            SortedSet<string> ids = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string id in assemblyBuildIds)
            {
                if (!string.IsNullOrEmpty(id))
                {
                    ids.Add(id);
                }
            }

            return string.Join("+", ids);
        }

        /// <summary>결과들의 어셈블리 ID 를 이은 코드 빌드 ID. 주입·재사용한 것이 없으면 null.</summary>
        public static string CombineBuildIds(IEnumerable<HotfixInjectionResult> results)
        {
            List<string> ids = new List<string>();
            foreach (HotfixInjectionResult result in results)
            {
                if (!result.Skipped && !string.IsNullOrEmpty(result.Map.buildId))
                {
                    ids.Add(result.Map.buildId);
                }
            }

            return ids.Count == 0 ? null : CombineBuildIds(ids);
        }

        /// <summary>
        /// 플레이어 지문(16 진수 32 자). environment 는 Unity 버전·스크립팅 백엔드·플랫폼·development 여부 같은 빌드 조건을 적은 문자열이고,
        /// scriptAssemblies 는 이 빌드의 모든 플레이어 스크립트 DLL 경로입니다(주입 대상이 아닌 것 포함). DLL 마다 이름:MVID 를 정렬해 넣습니다.
        /// Cecil 은 다시 쓸 때 MVID 를 그대로 두므로 이미 주입된 DLL 도 같은 값을 냅니다.
        /// </summary>
        public static string ComputeFingerprint(string environment, IEnumerable<string> scriptAssemblies)
        {
            List<string> parts = new List<string>();
            if (scriptAssemblies != null)
            {
                foreach (string path in scriptAssemblies)
                {
                    try
                    {
                        using (ModuleDefinition module = ModuleDefinition.ReadModule(path, HotfixCecil.Deferred()))
                        {
                            parts.Add(Path.GetFileNameWithoutExtension(path) + ":" + module.Mvid.ToString("N"));
                        }
                    }
                    catch (BadImageFormatException)
                    {
                        //== .NET 어셈블리가 아닌 파일입니다.
                    }
                }
            }

            parts.Sort(StringComparer.Ordinal);
            return HotfixIlHash.Hash((environment ?? string.Empty) + "\n" + string.Join("\n", parts)).Substring(0, 32);
        }

        #endregion

        #region Private Helpers - Build ID

        private static string ComputeContentHash(AssemblyDefinition assembly, HotfixIlHash.Hasher hasher)
        {
            List<string> lines = new List<string>();
            foreach (TypeDefinition type in HotfixTargetSelector.AllTypes(assembly.MainModule))
            {
                bool isSlots = type.DeclaringType == null && type.Name == HotfixNames.SlotsType && string.IsNullOrEmpty(type.Namespace);
                for (int i = 0; i < type.Fields.Count; i++)
                {
                    if (isSlots && type.Fields[i].Name == HotfixNames.BuildIdField)
                    {
                        continue;
                    }

                    lines.Add("F " + hasher.NameOf(type.Fields[i]));
                }

                for (int i = 0; i < type.Methods.Count; i++)
                {
                    if (isSlots && type.Methods[i].Name == HotfixNames.BuildIdMethod)
                    {
                        continue;
                    }

                    lines.Add("M " + hasher.NameOf(type.Methods[i]) + " " + hasher.Compute(type.Methods[i]));
                }
            }

            lines.Sort(StringComparer.Ordinal);
            return hasher.Hash(assembly.Name.Name + "\n" + string.Join("\n", lines));
        }

        private static void EmbedMap(AssemblyDefinition assembly, HotfixMapAssembly map)
        {
            byte[] data = AtomicFile.Utf8NoBom.GetBytes(UnityEngine.JsonUtility.ToJson(map));
            assembly.MainModule.Resources.Add(new EmbeddedResource(MapResourceName, ManifestResourceAttributes.Private, data));
        }

        private static HotfixBuildMismatchException Mismatch(string assemblyName, string reason)
        {
            return new HotfixBuildMismatchException(
                $"[Hotfix] {assemblyName}: 이미 주입된 DLL 이 이번 빌드와 맞지 않습니다 — {reason} 빌드 창의 Clean Build 로 다시 빌드하세요. / "
                + $"{assemblyName}: an already-injected DLL does not match this build. Rebuild with Clean Build.");
        }

        #endregion

        #region Private Helpers - Prologue

        //== 원래 첫 명령어 앞에 분기를 끼우고 본문을 짧은 형식으로 맞춥니다. 늘어난 IL 바이트 수를 돌려줍니다.
        private static int InsertPrologue(MethodDefinition method, FieldDefinition slot, MethodReference invoke)
        {
            MethodBody body = method.Body;
            int before = HotfixIl.CodeSize(body);
            ILProcessor il = body.GetILProcessor();
            Instruction original = body.Instructions[0];
            Instruction pop = il.Create(OpCodes.Pop);
            List<Instruction> prologue = new List<Instruction>
            {
                il.Create(OpCodes.Ldsfld, slot),
                il.Create(OpCodes.Dup),
                il.Create(OpCodes.Brfalse, pop)
            };

            if (method.HasThis)
            {
                prologue.Add(il.Create(OpCodes.Ldarg_0));
            }

            for (int i = 0; i < method.Parameters.Count; i++)
            {
                prologue.Add(il.Create(OpCodes.Ldarg, method.Parameters[i]));
            }

            prologue.Add(il.Create(OpCodes.Callvirt, invoke));
            prologue.Add(il.Create(OpCodes.Ret));
            prologue.Add(pop);
            for (int i = 0; i < prologue.Count; i++)
            {
                il.InsertBefore(original, prologue[i]);
            }

            //== 끼운 자리 뒤의 상대 거리는 그대로지만, 넣은 분기와 ldarg 를 짧게 하고 본문도 같은 형식으로 맞춥니다.
            HotfixIl.Optimize(body);
            return HotfixIl.CodeSize(body) - before;
        }

        #endregion
    }
}
