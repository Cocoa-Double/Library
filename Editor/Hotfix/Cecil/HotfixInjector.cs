using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

using Cocoa.Lib.Hotfix;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>주입으로 더한 것의 개수입니다. IL2CPP 빌드 크기를 가늠하는 데 씁니다(보고서에 적음).</summary>
    public sealed class HotfixInjectionStats
    {
        /// <summary>주입한 메서드(슬롯) 수.</summary>
        public int Slots;

        /// <summary>슬롯 타입으로 쓴 고유 Func/Action 닫힌 제네릭 수.</summary>
        public int FuncActionTypes;

        /// <summary>그중 값 타입 인자가 있는 것(IL2CPP 는 값 타입 인스턴스화마다 코드를 따로 만듦).</summary>
        public int ValueTypeFuncActionTypes;

        /// <summary>만든 Sig_N 델리게이트 타입 수.</summary>
        public int SignatureTypes;

        /// <summary>접근 통로 메서드 수.</summary>
        public int Accessors;

        /// <summary>숨은 중첩 타입용 전달 메서드 수.</summary>
        public int Forwarders;

        /// <summary>더한 타입 수(슬롯, 표식, 통로 클래스, Sig_N, PreserveAttribute).</summary>
        public int AddedTypes;

        /// <summary>[Preserve] 를 붙인 멤버·타입 수.</summary>
        public int PreservedMembers;

        /// <summary>자동 주입에서 단순 메서드·자동 프로퍼티라 뺀 수.</summary>
        public int AutoExcluded;

        /// <summary>통로 범위 밖이거나 [NoHotfix]·금지 이름이라 통로를 만들지 않은 멤버 수.</summary>
        public int AccessorsSkipped;
    }

    /// <summary>어셈블리 하나의 주입 결과입니다.</summary>
    public sealed class HotfixInjectionResult
    {
        public string AssemblyName;

        /// <summary>주입하지 않았으면 true(대상 없음, 금지 어셈블리).</summary>
        public bool Skipped;

        public string SkipReason;

        /// <summary>
        /// 이미 주입된 어셈블리를 다시 만났고(Bee 증분 빌드), 안에 넣어 둔 기록과 지금 내용·지문이 같아 그대로 썼으면 true. Map 은 넣어 둔 기록입니다.
        /// </summary>
        public bool Reused;

        /// <summary>hotfix-map 에 들어갈 기록(Skipped 면 후보 제외 목록만).</summary>
        public HotfixMapAssembly Map = new HotfixMapAssembly();

        /// <summary>더한 IL 바이트(분기 + 생성 타입 메서드 본문, 명령어 크기 합).</summary>
        public int AddedIlBytes;

        /// <summary>주입 후 본문 해시(빌드 ID 재료). BuildId 상수와 GetBuildId() 는 빼고 계산합니다.</summary>
        public string ContentHash;

        public HotfixInjectionStats Stats = new HotfixInjectionStats();

        /// <summary>경고(예: [Hotfixable] 을 직접 붙였는데 주입하지 못한 메서드). 빌드 훅이 콘솔에 남기고 보고서에 적습니다.</summary>
        public List<string> Warnings = new List<string>();

        /// <summary>HybridCLR 표시 타입을 넣었는지(HotfixInjectionOptions.HybridClr). link.xml 이 그 타입을 보존합니다.</summary>
        public bool HybridClr;
    }

    /// <summary>
    /// 이미 주입된 어셈블리가 지금 빌드와 맞지 않을 때(Bee 증분 빌드가 옛 DLL 을 넘김 등) 던집니다. 빌드 훅은 BuildFailedException 으로 바꿔 빌드를 멈춥니다.
    /// </summary>
    public sealed class HotfixBuildMismatchException : Exception
    {
        public HotfixBuildMismatchException(string message) : base(message)
        {
        }
    }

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
    public sealed class HotfixInjector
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
                        using (ModuleDefinition module = ModuleDefinition.ReadModule(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true }))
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

        #region Public API - Files

        /// <summary>
        /// 여러 DLL 을 하나씩 읽고→주입하고→빌드 ID·map 리소스를 넣고→제자리에 쓰고→닫습니다(PDB 가 옆에 있으면 함께). 이미 주입된 DLL 은 넣어 둔 기록과 지금이 같은지만 확인합니다.
        /// </summary>
        /// <param name="paths">대상 후보 DLL 경로.</param>
        /// <param name="searchDirectories">참조 어셈블리를 찾을 폴더.</param>
        /// <param name="fingerprint">플레이어 지문(<see cref="ComputeFingerprint"/>). 에디터 주입처럼 지문이 없으면 고정 문자열.</param>
        /// <param name="buildId">코드 빌드 ID(어셈블리 ID 를 정렬해 이은 값). 주입·재사용한 것이 없으면 null.</param>
        /// <exception cref="HotfixBuildMismatchException">이미 주입된 DLL 이 지금 빌드와 맞지 않고, 보관한 원본도 없음.</exception>
        public List<HotfixInjectionResult> InjectFiles(IList<string> paths, IList<string> searchDirectories, string fingerprint, out string buildId)
        {
            return InjectFiles(paths, searchDirectories, fingerprint, out buildId, null);
        }

        /// <summary>
        /// <see cref="InjectFiles(IList{string}, IList{string}, string, out string)"/> 에 원본 보관소를 더한 판입니다. pristineDirectory 를 주면 주입하기 전 원본 DLL(과 PDB)을
        /// 주입 결과의 SHA-256 이름으로 보관해 두고, 이미 주입된 DLL 의 기록이 지금 지문과 맞지 않으면(Bee 가 지난 빌드의 출력을 다시 넘김) 보관한 원본으로 되돌려 다시 주입합니다.
        /// 30 일 넘게 쓰지 않은 보관본은 지웁니다.
        /// </summary>
        public List<HotfixInjectionResult> InjectFiles(IList<string> paths, IList<string> searchDirectories, string fingerprint, out string buildId, string pristineDirectory)
        {
            PrunePristine(pristineDirectory);
            List<HotfixInjectionResult> results = new List<HotfixInjectionResult>();
            using (InMemoryAssemblyResolver resolver = new InMemoryAssemblyResolver())
            {
                for (int i = 0; i < searchDirectories.Count; i++)
                {
                    resolver.AddSearchDirectory(searchDirectories[i]);
                }

                for (int i = 0; i < paths.Count; i++)
                {
                    string name = Path.GetFileNameWithoutExtension(paths[i]);
                    if (HotfixTargetSelector.IsAssemblyDenied(name, _options))
                    {
                        continue;
                    }

                    if (IsInjectedFile(paths[i]))
                    {
                        try
                        {
                            results.Add(VerifyInjectedFile(paths[i], fingerprint));
                            continue;
                        }
                        catch (HotfixBuildMismatchException) when (TryRestorePristine(pristineDirectory, paths[i]))
                        {
                            //== 원본으로 되돌렸으니 아래에서 이번 지문으로 다시 주입합니다.
                        }
                    }

                    byte[] originalDll = pristineDirectory != null ? File.ReadAllBytes(paths[i]) : null;
                    string originalPdbPath = Path.ChangeExtension(paths[i], ".pdb");
                    byte[] originalPdb = pristineDirectory != null && File.Exists(originalPdbPath) ? File.ReadAllBytes(originalPdbPath) : null;
                    AssemblyDefinition assembly = Read(paths[i], resolver);
                    try
                    {
                        HotfixInjectionResult result = Inject(assembly);
                        results.Add(result);
                        if (result.Skipped)
                        {
                            continue;
                        }

                        result.Map.fingerprint = fingerprint ?? string.Empty;
                        result.Map.buildId = ComputeAssemblyBuildId(result.AssemblyName, result.ContentHash, fingerprint);
                        SetBuildId(assembly, result.Map.buildId);
                        EmbedMap(assembly, result.Map);
                        Write(assembly, paths[i]);
                        SavePristine(pristineDirectory, paths[i], originalDll, originalPdb);
                    }
                    finally
                    {
                        assembly.Dispose();
                    }
                }
            }

            buildId = CombineBuildIds(results);
            return results;
        }

        /// <summary>DLL 에 주입 표식(__HotfixInjected)이 있는지 Deferred 읽기로 봅니다.</summary>
        public static bool IsInjectedFile(string path)
        {
            try
            {
                using (ModuleDefinition module = ModuleDefinition.ReadModule(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true }))
                {
                    return module.GetType(HotfixNames.InjectedMarkerType) != null;
                }
            }
            catch (BadImageFormatException)
            {
                return false;
            }
        }

        /// <summary>
        /// 이미 주입된 DLL 의 넣어 둔 map 기록을 읽고, 지금 내용 해시·지문으로 다시 계산한 ID 가 BuildId 상수·기록과 같은지 확인합니다.
        /// </summary>
        /// <exception cref="HotfixBuildMismatchException">기록이 없거나 내용·지문·ID 가 다름.</exception>
        public static HotfixInjectionResult VerifyInjectedFile(string path, string fingerprint)
        {
            using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true }))
            {
                //== 빌드 ID 는 어셈블리 이름으로 만들었으므로 파일 이름이 아니라 어셈블리 이름으로 다시 계산합니다.
                string name = assembly.Name.Name;
                HotfixMapAssembly map = ReadEmbeddedMap(assembly);
                string stored = ReadBuildId(assembly.MainModule.GetType(HotfixNames.SlotsType));
                if (map == null || string.IsNullOrEmpty(stored))
                {
                    throw Mismatch(name, "주입 기록(map 리소스 또는 BuildId)이 없습니다. 다른 버전의 주입기가 만든 DLL 일 수 있습니다.");
                }

                string contentHash = ComputeContentHash(assembly);
                if (contentHash != map.contentHash)
                {
                    throw Mismatch(name, "주입 뒤 내용이 바뀌었습니다.");
                }

                string expected = ComputeAssemblyBuildId(name, contentHash, fingerprint);
                if (stored != map.buildId || expected != stored)
                {
                    throw Mismatch(name, "이번 빌드의 플레이어 지문(Unity 버전·백엔드·플랫폼·다른 스크립트 DLL)과 주입 당시 지문이 다릅니다.");
                }

                return new HotfixInjectionResult
                {
                    AssemblyName = name, Reused = true, Map = map, ContentHash = contentHash, HybridClr = assembly.MainModule.GetType(HotfixNames.HybridClrMarkerType) != null
                };
            }
        }

        /// <summary>어셈블리에 넣어 둔 map 기록. 없으면 null.</summary>
        public static HotfixMapAssembly ReadEmbeddedMap(AssemblyDefinition assembly)
        {
            for (int i = 0; i < assembly.MainModule.Resources.Count; i++)
            {
                if (assembly.MainModule.Resources[i] is EmbeddedResource resource && resource.Name == MapResourceName)
                {
                    string json = new UTF8Encoding(false).GetString(resource.GetResourceData());
                    return UnityEngine.JsonUtility.FromJson<HotfixMapAssembly>(json);
                }
            }

            return null;
        }

        /// <summary>
        /// 파일이 주입 후보인지 빠르게 봅니다. CocoaLib.Hotfix 를 참조하거나(속성을 쓰려면 참조가 필요) ExtraAssemblies 에 있는 어셈블리만 끝까지 읽습니다.
        /// </summary>
        public bool IsCandidateFile(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (HotfixTargetSelector.IsAssemblyDenied(name, _options))
            {
                return false;
            }

            if (HotfixInjectionOptions.MatchesName(name, _options.ExtraAssemblies))
            {
                return true;
            }

            try
            {
                using (ModuleDefinition module = ModuleDefinition.ReadModule(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true }))
                {
                    for (int i = 0; i < module.AssemblyReferences.Count; i++)
                    {
                        if (module.AssemblyReferences[i].Name == "CocoaLib.Hotfix")
                        {
                            return true;
                        }
                    }
                }
            }
            catch (BadImageFormatException)
            {
                //== .NET 어셈블리가 아닌 파일입니다.
            }

            return false;
        }

        /// <summary>파일을 메모리로 읽습니다(같은 경로에 다시 쓸 수 있게). 옆에 .pdb 가 있으면 심볼도 읽습니다.</summary>
        public static AssemblyDefinition Read(string path, IAssemblyResolver resolver)
        {
            byte[] bytes = File.ReadAllBytes(path);
            string pdbPath = Path.ChangeExtension(path, ".pdb");
            ReaderParameters parameters = new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate };
            if (File.Exists(pdbPath))
            {
                parameters.ReadSymbols = true;
                parameters.SymbolStream = new MemoryStream(File.ReadAllBytes(pdbPath));
            }

            try
            {
                return AssemblyDefinition.ReadAssembly(new MemoryStream(bytes), parameters);
            }
            catch (Exception) when (parameters.ReadSymbols)
            {
                //== 읽을 수 없는 형식의 PDB(Windows 전용 PDB 등)는 버리고 IL 만 다룹니다.
                return AssemblyDefinition.ReadAssembly(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate });
            }
        }

        /// <summary>DLL 을 쓰고, 심볼을 읽었으면 PDB 도 함께 씁니다.</summary>
        public static void Write(AssemblyDefinition assembly, string path)
        {
            bool symbols = assembly.MainModule.HasSymbols;
            using (FileStream dll = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                if (symbols)
                {
                    using (FileStream pdb = new FileStream(Path.ChangeExtension(path, ".pdb"), FileMode.Create, FileAccess.Write))
                    {
                        assembly.Write(dll, new WriterParameters { WriteSymbols = true, SymbolStream = pdb, SymbolWriterProvider = new PortablePdbWriterProvider() });
                    }
                }
                else
                {
                    assembly.Write(dll);
                }
            }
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
            byte[] data = new UTF8Encoding(false).GetBytes(UnityEngine.JsonUtility.ToJson(map));
            assembly.MainModule.Resources.Add(new EmbeddedResource(MapResourceName, ManifestResourceAttributes.Private, data));
        }

        //== 주입 결과 파일의 SHA-256 을 이름으로 원본을 보관합니다.
        private static void SavePristine(string directory, string injectedPath, byte[] originalDll, byte[] originalPdb)
        {
            if (directory == null || originalDll == null)
            {
                return;
            }

            Directory.CreateDirectory(directory);
            string key = Cocoa.Lib.Patch.PatchHash.Sha256Hex(File.ReadAllBytes(injectedPath));
            File.WriteAllBytes(Path.Combine(directory, key + ".dll"), originalDll);
            if (originalPdb != null)
            {
                File.WriteAllBytes(Path.Combine(directory, key + ".pdb"), originalPdb);
            }
        }

        //== 이미 주입된 파일의 원본이 보관돼 있으면 되돌립니다.
        private static bool TryRestorePristine(string directory, string injectedPath)
        {
            if (directory == null)
            {
                return false;
            }

            string key = Cocoa.Lib.Patch.PatchHash.Sha256Hex(File.ReadAllBytes(injectedPath));
            string dll = Path.Combine(directory, key + ".dll");
            if (!File.Exists(dll))
            {
                return false;
            }

            File.Copy(dll, injectedPath, true);
            File.SetLastWriteTimeUtc(dll, DateTime.UtcNow);
            string pdb = Path.Combine(directory, key + ".pdb");
            string targetPdb = Path.ChangeExtension(injectedPath, ".pdb");
            if (File.Exists(pdb))
            {
                //== 쓴 시각을 DLL 과 함께 갱신해, 오래된 보관본 정리(PrunePristine)가 아직 쓰는 PDB 만 먼저 지우지 않게 합니다.
                File.Copy(pdb, targetPdb, true);
                File.SetLastWriteTimeUtc(pdb, DateTime.UtcNow);
            }

            return true;
        }

        private static void PrunePristine(string directory)
        {
            if (directory == null || !Directory.Exists(directory))
            {
                return;
            }

            DateTime limit = DateTime.UtcNow.AddDays(-30);
            foreach (string file in Directory.GetFiles(directory))
            {
                if (File.GetLastWriteTimeUtc(file) < limit)
                {
                    Cocoa.Lib.Patch.PatchFiles.TryDelete(file);
                }
            }
        }

        private static HotfixBuildMismatchException Mismatch(string assemblyName, string reason)
        {
            return new HotfixBuildMismatchException(
                $"[Hotfix] {assemblyName}: 이미 주입된 DLL 이 이번 빌드와 맞지 않습니다 — {reason} 빌드 창의 Clean Build 로 다시 빌드하세요. / "
                + $"{assemblyName}: an already-injected DLL does not match this build. Rebuild with Clean Build.");
        }

        //== 참조 어셈블리를 파일을 열어 둔 채가 아니라 메모리로 읽습니다. 열어 두면 Windows 에서 뒤이어 같은 파일(다른 대상 DLL)을 쓸 수 없습니다.
        private sealed class InMemoryAssemblyResolver : BaseAssemblyResolver
        {
            private readonly Dictionary<string, AssemblyDefinition> _cache = new Dictionary<string, AssemblyDefinition>(StringComparer.Ordinal);

            public override AssemblyDefinition Resolve(AssemblyNameReference name)
            {
                if (_cache.TryGetValue(name.FullName, out AssemblyDefinition cached))
                {
                    return cached;
                }

                AssemblyDefinition assembly = Resolve(name, new ReaderParameters { AssemblyResolver = this, ReadingMode = ReadingMode.Deferred, InMemory = true });
                _cache[name.FullName] = assembly;
                return assembly;
            }

            protected override void Dispose(bool disposing)
            {
                foreach (AssemblyDefinition assembly in _cache.Values)
                {
                    assembly.Dispose();
                }

                _cache.Clear();
                base.Dispose(disposing);
            }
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

        #region Private Helpers - Delegate Types

        private TypeReference GetDelegateType(MethodDefinition method, out MethodReference invoke)
        {
            List<TypeReference> parameters = new List<TypeReference>();
            if (method.HasThis)
            {
                TypeReference self = method.DeclaringType;
                parameters.Add(method.DeclaringType.IsValueType ? new ByReferenceType(self) : self);
            }

            for (int i = 0; i < method.Parameters.Count; i++)
            {
                parameters.Add(StripModifiers(method.Parameters[i].ParameterType));
            }

            TypeReference returnType = StripModifiers(method.ReturnType);
            bool isVoid = returnType.MetadataType == MetadataType.Void;
            bool reusable = parameters.Count <= MaxFuncArguments && (isVoid || IsGenericArgumentSafe(returnType));
            for (int i = 0; reusable && i < parameters.Count; i++)
            {
                reusable = IsGenericArgumentSafe(parameters[i]);
            }

            if (reusable)
            {
                return CreateFuncOrAction(parameters, isVoid ? null : returnType, out invoke);
            }

            return GetSignatureType(parameters, returnType, method, out invoke);
        }

        //== virtual 메서드의 in 매개변수(modreq InAttribute)처럼 맨 바깥에 붙은 수식자를 뗍니다. 델리게이트 Invoke 는 우리가 만드는 시그니처라 수식자가 필요 없고,
        //== 수식자를 남기면 같은 모양의 패치 메서드(수식자 없음)와 델리게이트 시그니처가 달라집니다.
        private static TypeReference StripModifiers(TypeReference type)
        {
            TypeReference current = type;
            while (current is IModifierType modifier)
            {
                current = modifier.ElementType;
            }

            return current;
        }

        //== Func/Action 의 타입 인자로 넣어도 되는지. ref/out, 포인터, ref struct, 확인할 수 없는 값 타입은 안 됩니다.
        private static bool IsGenericArgumentSafe(TypeReference type)
        {
            if (type.IsByReference || type.IsPointer || type.IsFunctionPointer || type.IsPinned || type.IsRequiredModifier || type.IsOptionalModifier || type.IsSentinel)
            {
                return false;
            }

            if (type.MetadataType == MetadataType.TypedByReference || type.MetadataType == MetadataType.Void)
            {
                return false;
            }

            if (!type.IsValueType || type.IsPrimitive)
            {
                return true;
            }

            string name = type.GetElementType().FullName;
            if (name == "System.Span`1" || name == "System.ReadOnlySpan`1")
            {
                return false;
            }

            try
            {
                TypeDefinition definition = type.Resolve();
                if (definition == null)
                {
                    return false;
                }

                return !HotfixTargetSelector.HasAttribute(definition.CustomAttributes, "System.Runtime.CompilerServices.IsByRefLikeAttribute");
            }
            catch (Exception)
            {
                return false;
            }
        }

        private TypeReference CreateFuncOrAction(List<TypeReference> parameters, TypeReference returnType, out MethodReference invoke)
        {
            bool isFunc = returnType != null;
            int arity = parameters.Count + (isFunc ? 1 : 0);
            if (arity == 0)
            {
                TypeReference action = new TypeReference("System", "Action", _module, _corlib, false);
                invoke = new MethodReference("Invoke", _module.TypeSystem.Void, action) { HasThis = true };
                CountFuncAction(action);
                return action;
            }

            TypeReference open = new TypeReference("System", (isFunc ? "Func`" : "Action`") + arity.ToString(CultureInfo.InvariantCulture), _module, _corlib, false);
            for (int i = 0; i < arity; i++)
            {
                open.GenericParameters.Add(new GenericParameter(open));
            }

            GenericInstanceType closed = new GenericInstanceType(open);
            for (int i = 0; i < parameters.Count; i++)
            {
                closed.GenericArguments.Add(parameters[i]);
            }

            if (isFunc)
            {
                closed.GenericArguments.Add(returnType);
            }

            CountFuncAction(closed);

            //== 제네릭 인스턴스의 메서드 참조는 열린 타입의 제네릭 인자(!0, !1 …)로 시그니처를 적습니다.
            invoke = new MethodReference("Invoke", isFunc ? (TypeReference)open.GenericParameters[parameters.Count] : _module.TypeSystem.Void, closed) { HasThis = true };
            for (int i = 0; i < parameters.Count; i++)
            {
                invoke.Parameters.Add(new ParameterDefinition(open.GenericParameters[i]));
            }

            return closed;
        }

        //== IL2CPP 는 참조 타입 인자끼리 제네릭 코드를 나눠 쓰지만 값 타입 인자는 인스턴스화마다 코드를 따로 만듭니다. 크기 가늠용으로 셉니다.
        private void CountFuncAction(TypeReference type)
        {
            if (!_funcActionTypes.Add(type.FullName))
            {
                return;
            }

            _stats.FuncActionTypes++;
            if (type is GenericInstanceType generic)
            {
                for (int i = 0; i < generic.GenericArguments.Count; i++)
                {
                    if (generic.GenericArguments[i].IsValueType)
                    {
                        _stats.ValueTypeFuncActionTypes++;
                        break;
                    }
                }
            }
        }

        private TypeReference GetSignatureType(List<TypeReference> parameters, TypeReference returnType, MethodDefinition source, out MethodReference invoke)
        {
            StringBuilder key = new StringBuilder(returnType.FullName).Append('(');
            for (int i = 0; i < parameters.Count; i++)
            {
                key.Append(parameters[i].FullName).Append(',');
            }

            string signatureKey = key.ToString();
            if (_signatureTypes.TryGetValue(signatureKey, out TypeReference existing))
            {
                invoke = FindInvoke((TypeDefinition)existing);
                return existing;
            }

            TypeReference multicast = new TypeReference("System", "MulticastDelegate", _module, _corlib, false);
            TypeDefinition signature = new TypeDefinition(string.Empty, "Sig_" + _stats.SignatureTypes.ToString(CultureInfo.InvariantCulture),
                TypeAttributes.NestedPublic | TypeAttributes.Sealed | TypeAttributes.Class, multicast);
            _stats.SignatureTypes++;
            _stats.AddedTypes++;

            MethodDefinition ctor = new MethodDefinition(".ctor",
                MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, _module.TypeSystem.Void)
            {
                ImplAttributes = MethodImplAttributes.Runtime | MethodImplAttributes.Managed
            };
            ctor.Parameters.Add(new ParameterDefinition("object", ParameterAttributes.None, _module.TypeSystem.Object));
            ctor.Parameters.Add(new ParameterDefinition("method", ParameterAttributes.None, _module.TypeSystem.IntPtr));
            signature.Methods.Add(ctor);

            MethodDefinition invokeMethod = new MethodDefinition("Invoke",
                MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual, returnType)
            {
                ImplAttributes = MethodImplAttributes.Runtime | MethodImplAttributes.Managed
            };

            int offset = source.HasThis ? 1 : 0;
            for (int i = 0; i < parameters.Count; i++)
            {
                ParameterAttributes attributes = ParameterAttributes.None;
                string name = i < offset ? "self" : source.Parameters[i - offset].Name;
                if (i >= offset && source.Parameters[i - offset].IsOut)
                {
                    attributes |= ParameterAttributes.Out;
                }

                invokeMethod.Parameters.Add(new ParameterDefinition(string.IsNullOrEmpty(name) ? "arg" + i : name, attributes, parameters[i]));
            }

            signature.Methods.Add(invokeMethod);
            _slots.NestedTypes.Add(signature);
            _signatureTypes.Add(signatureKey, signature);
            invoke = invokeMethod;
            return signature;
        }

        private static MethodReference FindInvoke(TypeDefinition signature)
        {
            for (int i = 0; i < signature.Methods.Count; i++)
            {
                if (signature.Methods[i].Name == "Invoke")
                {
                    return signature.Methods[i];
                }
            }

            throw new InvalidOperationException("Invoke 가 없는 시그니처 타입입니다.");
        }

        #endregion

        #region Private Helpers - Accessors

        //== 통로는 그 멤버를 선언한 타입 안의 중첩 클래스 T/__HotfixAccess(internal)에 둡니다. private 은 같은 어셈블리라도 선언 타입(과 그 중첩 타입) 밖에서는
        //== 접근할 수 없어(FieldAccessException), 어셈블리 전역 클래스에 두면 동작하지 않기 때문입니다. 패치는 InternalsVisibleTo 로 이 internal 중첩 클래스를 부릅니다.
        //== private 중첩 타입 T 의 통로는 패치에서 보이지 않으므로, 바깥 타입 V 의 V/__HotfixAccess 에 같은 모양의 전달 메서드를 하나 더 둡니다(V 안에서는 T 가 보임).
        //== 그보다 깊게 숨은 타입(private 안의 private)은 통로를 만들지 않습니다.
        private int GenerateAccessors(HashSet<TypeDefinition> owners, HotfixMapAssembly map)
        {
            //== 범위가 None 이면 원본 복사본(__orig) 통로만 만듭니다.
            bool originalCopiesOnly = _options.AccessorScope == HotfixAccessorScope.None;

            //== 소유 타입의 중첩 타입(private 중첩 클래스 등)도 패치가 쓰는 경우가 많아 함께 엽니다. 컴파일러 생성·제네릭 중첩 타입, 열거형·델리게이트(통로로 열 멤버가 없음)는 뺍니다.
            HashSet<TypeDefinition> withNested = new HashSet<TypeDefinition>(owners);
            Stack<TypeDefinition> pending = new Stack<TypeDefinition>(owners);
            while (pending.Count > 0)
            {
                TypeDefinition current = pending.Pop();
                for (int i = 0; i < current.NestedTypes.Count; i++)
                {
                    TypeDefinition nested = current.NestedTypes[i];
                    if (!nested.HasGenericParameters && !nested.IsEnum && !IsDelegateType(nested) && !HotfixTargetSelector.IsCompilerGeneratedType(nested)
                        && nested.Name != HotfixNames.AccessType && withNested.Add(nested))
                    {
                        pending.Push(nested);
                    }
                }
            }

            List<TypeDefinition> ordered = new List<TypeDefinition>(withNested);
            ordered.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
            Dictionary<TypeDefinition, TypeDefinition> hosts = new Dictionary<TypeDefinition, TypeDefinition>();
            int bytes = 0;
            int counter = 0;

            for (int t = 0; t < ordered.Count; t++)
            {
                TypeDefinition type = ordered[t];
                bool typeHidden = !HotfixAccessRules.IsTypeVisibleToFriend(type);
                TypeDefinition visible = type;
                if (typeHidden)
                {
                    visible = type.DeclaringType != null && HotfixAccessRules.IsTypeVisibleToFriend(type.DeclaringType) ? type.DeclaringType : null;
                    if (visible == null)
                    {
                        continue;
                    }
                }

                //== 메서드·생성자 통로는 범위가 FieldsAndMethods 이거나, Auto 에서 타입(또는 바깥 타입)에 [Hotfixable] 이 붙은 경우만 만듭니다.
                bool allowMethods = _options.AccessorScope == HotfixAccessorScope.FieldsAndMethods
                                    || (_options.AccessorScope == HotfixAccessorScope.Auto && HotfixTargetSelector.IsTypeMarked(type));
                TypeReference selfType = type.IsValueType ? (TypeReference)new ByReferenceType(type) : type;
                for (int i = 0; !originalCopiesOnly && i < type.Fields.Count; i++)
                {
                    FieldDefinition field = type.Fields[i];
                    if (field.IsLiteral || field.Name.IndexOf('<') >= 0 || (!typeHidden && HotfixAccessRules.IsMemberVisibleToFriend(field)) || !IsAccessorSafe(field.FieldType))
                    {
                        continue;
                    }

                    if (HotfixTargetSelector.AccessorExclusion(field, type, _options) != null)
                    {
                        _stats.AccessorsSkipped++;
                        continue;
                    }

                    //== readonly 필드는 값을 돌려주는 getter(R_)만 엽니다. ref 를 돌려주면 패치가 readonly 를 깨고 쓸 수 있습니다.
                    bool readOnly = field.IsInitOnly;
                    MethodDefinition accessor = NewAccessor((readOnly ? "R_" : "F_") + counter++, readOnly ? field.FieldType : new ByReferenceType(StripModifiers(field.FieldType)));
                    ILProcessor il = accessor.Body.GetILProcessor();
                    if (field.IsStatic)
                    {
                        il.Emit(readOnly ? OpCodes.Ldsfld : OpCodes.Ldsflda, field);
                    }
                    else
                    {
                        accessor.Parameters.Add(new ParameterDefinition("self", ParameterAttributes.None, selfType));
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(readOnly ? OpCodes.Ldfld : OpCodes.Ldflda, field);
                    }

                    il.Emit(OpCodes.Ret);
                    bytes += HotfixIl.CodeSize(accessor.Body) + Publish(accessor, type, visible, hosts, map, readOnly ? "field-readonly" : "field", field.FullName);
                }

                for (int i = 0; i < type.Methods.Count; i++)
                {
                    MethodDefinition method = type.Methods[i];
                    //== HybridCLR 빌드는 public 이 아닌 비제네릭 메서드(internal 계열)도 통로로 엽니다(브리지가 public·제네릭 메서드에만 생김). Mono 빌드는 친구에게 보이면 직접 부릅니다.
                    bool directlyCallable = HotfixAccessRules.IsDirectlyCallable(method, _options.HybridClr);
                    if (method.HasGenericParameters || method.Name.IndexOf('<') >= 0 || (method.IsConstructor && method.IsStatic)
                        || (!typeHidden && directlyCallable) || (method.IsAbstract && !method.IsVirtual))
                    {
                        continue;
                    }

                    if (method.IsConstructor && type.IsAbstract)
                    {
                        continue;
                    }

                    //== 주입기가 만든 원본 사본(__orig)은 범위·[NoHotfix] 와 상관없이 통로(M_)를 만듭니다. 원래 메서드가 이미 주입 대상으로 골라졌고,
                    //== 패치가 self.Foo__orig(...) 로 원래 동작을 부르는 유일한 길이기 때문입니다(재작성기가 이 호출을 통로로 바꿈).
                    bool originalCopy = method.Name.EndsWith(HotfixNames.OriginalSuffix, StringComparison.Ordinal) && HasPreserve(method);
                    if (originalCopiesOnly && !originalCopy)
                    {
                        continue;
                    }

                    if (!IsAccessorSafe(method.ReturnType) || method.ReturnType.IsByReference || method.CallingConvention == MethodCallingConvention.VarArg)
                    {
                        continue;
                    }

                    bool unsafeParameter = false;
                    for (int p = 0; p < method.Parameters.Count; p++)
                    {
                        TypeReference parameterType = method.Parameters[p].ParameterType;
                        unsafeParameter |= !IsAccessorSafe(parameterType.IsByReference ? ((ByReferenceType)parameterType).ElementType : parameterType);
                    }

                    if (unsafeParameter)
                    {
                        continue;
                    }

                    if (!originalCopy && (!allowMethods || HotfixTargetSelector.AccessorExclusion(method, type, _options) != null))
                    {
                        _stats.AccessorsSkipped++;
                        continue;
                    }

                    bool isCtor = method.IsConstructor;
                    MethodDefinition accessor = NewAccessor((isCtor ? "N_" : "M_") + counter++, isCtor ? type : method.ReturnType);
                    ILProcessor il = accessor.Body.GetILProcessor();
                    if (method.HasThis && !isCtor)
                    {
                        accessor.Parameters.Add(new ParameterDefinition("self", ParameterAttributes.None, selfType));
                        il.Emit(OpCodes.Ldarg_0);
                    }

                    for (int p = 0; p < method.Parameters.Count; p++)
                    {
                        ParameterDefinition source = method.Parameters[p];
                        ParameterDefinition copy = new ParameterDefinition(source.Name, source.Attributes & (ParameterAttributes.In | ParameterAttributes.Out), source.ParameterType);
                        accessor.Parameters.Add(copy);
                        il.Emit(OpCodes.Ldarg, copy);
                    }

                    if (isCtor)
                    {
                        il.Emit(OpCodes.Newobj, method);
                    }
                    else
                    {
                        //== 참조 타입의 인스턴스 메서드는 언제나 callvirt 입니다. 가상 메서드는 패치에서 self.Foo() 를 부른 것과 같은 가상 호출이 되고,
                        //== 비가상 메서드도 callvirt 의 null 검사가 남아 패치의 self.Foo() (C# 은 callvirt 로 컴파일)처럼 null 이면 NullReferenceException 이 납니다.
                        //== 구조체(ref self)와 정적 메서드는 call 입니다.
                        il.Emit(method.HasThis && !type.IsValueType ? OpCodes.Callvirt : OpCodes.Call, method);
                    }

                    il.Emit(OpCodes.Ret);
                    HotfixIl.Optimize(accessor.Body);
                    bytes += HotfixIl.CodeSize(accessor.Body) + Publish(accessor, type, visible, hosts, map, isCtor ? "ctor" : "method", method.FullName);
                }
            }

            return bytes;
        }

        //== 통로를 선언 타입의 통로 클래스에 넣고 hotfix-map 에 적습니다. 선언 타입이 숨어 있으면 보이는 바깥 타입에 전달 메서드를 더해 그쪽을 적습니다. 더한 바이트(전달 메서드)를 돌려줍니다.
        private int Publish(MethodDefinition accessor, TypeDefinition owner, TypeDefinition visible, Dictionary<TypeDefinition, TypeDefinition> hosts,
                            HotfixMapAssembly map, string kind, string member)
        {
            TypeDefinition host = GetAccessHost(owner, hosts);
            host.Methods.Add(accessor);
            _stats.Accessors++;
            if (visible == owner)
            {
                map.accessors.Add(new HotfixMapAccessor { kind = kind, member = member, host = host.FullName, accessor = accessor.Name });
                return 0;
            }

            MethodDefinition forwarder = NewAccessor(accessor.Name, accessor.ReturnType);
            ILProcessor il = forwarder.Body.GetILProcessor();
            for (int i = 0; i < accessor.Parameters.Count; i++)
            {
                ParameterDefinition copy = new ParameterDefinition(accessor.Parameters[i].Name, accessor.Parameters[i].Attributes, accessor.Parameters[i].ParameterType);
                forwarder.Parameters.Add(copy);
                il.Emit(OpCodes.Ldarg, copy);
            }

            il.Emit(OpCodes.Call, accessor);
            il.Emit(OpCodes.Ret);
            HotfixIl.Optimize(forwarder.Body);
            TypeDefinition visibleHost = GetAccessHost(visible, hosts);
            visibleHost.Methods.Add(forwarder);
            _stats.Forwarders++;
            map.accessors.Add(new HotfixMapAccessor { kind = kind, member = member, host = visibleHost.FullName, accessor = forwarder.Name });
            return HotfixIl.CodeSize(forwarder.Body);
        }

        private TypeDefinition GetAccessHost(TypeDefinition owner, Dictionary<TypeDefinition, TypeDefinition> hosts)
        {
            if (hosts.TryGetValue(owner, out TypeDefinition host))
            {
                return host;
            }

            host = new TypeDefinition(string.Empty, HotfixNames.AccessType,
                TypeAttributes.NestedAssembly | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
                _module.TypeSystem.Object);
            AddPreserve(host);
            owner.NestedTypes.Add(host);
            hosts.Add(owner, host);
            _stats.AddedTypes++;
            return host;
        }

        //== 통로와 전달 메서드는 한 줄짜리라 AggressiveInlining 을 붙여 IL2CPP·JIT 가 호출 자리에 펼치게 합니다(패치 쪽 호출 비용과 C++ 함수 수를 줄임).
        private MethodDefinition NewAccessor(string name, TypeReference returnType)
        {
            MethodDefinition accessor = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, returnType)
            {
                ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed | MethodImplAttributes.AggressiveInlining
            };
            AddPreserve(accessor);
            return accessor;
        }

        private static bool IsDelegateType(TypeDefinition type)
        {
            string baseName = type.BaseType?.FullName;
            return baseName == "System.MulticastDelegate" || baseName == "System.Delegate";
        }

        private static bool HasPreserve(MethodDefinition method)
        {
            for (int i = 0; i < method.CustomAttributes.Count; i++)
            {
                TypeReference type = method.CustomAttributes[i].AttributeType;
                if (type.Name == PreserveName && type.Namespace == GeneratedNamespace)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsAccessorSafe(TypeReference type)
        {
            for (TypeReference current = type; current != null;)
            {
                if (current.IsPointer || current.IsFunctionPointer || current.IsPinned || current.MetadataType == MetadataType.TypedByReference)
                {
                    return false;
                }

                if (current is GenericInstanceType generic)
                {
                    for (int i = 0; i < generic.GenericArguments.Count; i++)
                    {
                        if (!IsAccessorSafe(generic.GenericArguments[i]))
                        {
                            return false;
                        }
                    }
                }

                if (current is GenericParameter)
                {
                    return false;
                }

                current = current is TypeSpecification specification ? specification.ElementType : null;
            }

            return true;
        }

        #endregion

        #region Private Helpers - Clone / Attributes

        //== 본문을 그대로 복사한 private 메서드를 만듭니다(Foo__orig). 분기 대상, 지역 변수, 인자, 예외 블록을 새 객체로 바꿔 끼웁니다.
        private static MethodDefinition CloneMethod(MethodDefinition source, string name)
        {
            MethodAttributes attributes = (source.Attributes & ~(MethodAttributes.MemberAccessMask | MethodAttributes.Virtual | MethodAttributes.Abstract
                                                                 | MethodAttributes.NewSlot | MethodAttributes.Final | MethodAttributes.SpecialName
                                                                 | MethodAttributes.RTSpecialName | MethodAttributes.CheckAccessOnOverride))
                                         | MethodAttributes.Private | MethodAttributes.HideBySig;
            MethodDefinition copy = new MethodDefinition(name, attributes, source.ReturnType) { ImplAttributes = source.ImplAttributes };
            for (int i = 0; i < source.Parameters.Count; i++)
            {
                ParameterDefinition parameter = source.Parameters[i];
                copy.Parameters.Add(new ParameterDefinition(parameter.Name, parameter.Attributes, parameter.ParameterType));
            }

            MethodBody from = source.Body;
            MethodBody to = copy.Body;
            to.InitLocals = from.InitLocals;
            Dictionary<VariableDefinition, VariableDefinition> variables = new Dictionary<VariableDefinition, VariableDefinition>();
            for (int i = 0; i < from.Variables.Count; i++)
            {
                VariableDefinition variable = new VariableDefinition(from.Variables[i].VariableType);
                variables.Add(from.Variables[i], variable);
                to.Variables.Add(variable);
            }

            Dictionary<Instruction, Instruction> map = new Dictionary<Instruction, Instruction>();
            for (int i = 0; i < from.Instructions.Count; i++)
            {
                Instruction original = from.Instructions[i];
                Instruction clone = Instruction.Create(OpCodes.Nop);
                clone.OpCode = original.OpCode;
                clone.Operand = original.Operand;
                map.Add(original, clone);
                to.Instructions.Add(clone);
            }

            for (int i = 0; i < to.Instructions.Count; i++)
            {
                Instruction clone = to.Instructions[i];
                object operand = clone.Operand;
                if (operand is Instruction target)
                {
                    clone.Operand = map[target];
                }
                else if (operand is Instruction[] targets)
                {
                    Instruction[] mapped = new Instruction[targets.Length];
                    for (int k = 0; k < targets.Length; k++)
                    {
                        mapped[k] = map[targets[k]];
                    }

                    clone.Operand = mapped;
                }
                else if (operand is VariableDefinition variable)
                {
                    clone.Operand = variables[variable];
                }
                else if (operand is ParameterDefinition parameter)
                {
                    clone.Operand = parameter == from.ThisParameter ? to.ThisParameter : copy.Parameters[parameter.Index];
                }
            }

            for (int i = 0; i < from.ExceptionHandlers.Count; i++)
            {
                ExceptionHandler handler = from.ExceptionHandlers[i];
                to.ExceptionHandlers.Add(new ExceptionHandler(handler.HandlerType)
                {
                    CatchType = handler.CatchType,
                    TryStart = MapOrNull(map, handler.TryStart),
                    TryEnd = MapOrNull(map, handler.TryEnd),
                    HandlerStart = MapOrNull(map, handler.HandlerStart),
                    HandlerEnd = MapOrNull(map, handler.HandlerEnd),
                    FilterStart = MapOrNull(map, handler.FilterStart)
                });
            }

            return copy;
        }

        private static Instruction MapOrNull(Dictionary<Instruction, Instruction> map, Instruction instruction)
        {
            return instruction != null ? map[instruction] : null;
        }

        private static string UniqueName(TypeDefinition type, string name)
        {
            string candidate = name;
            int suffix = 1;
            while (HasMethodNamed(type, candidate))
            {
                candidate = name + suffix++;
            }

            return candidate;
        }

        private static bool HasMethodNamed(TypeDefinition type, string name)
        {
            for (int i = 0; i < type.Methods.Count; i++)
            {
                if (type.Methods[i].Name == name)
                {
                    return true;
                }
            }

            return false;
        }

        private MethodReference CreatePreserveAttribute()
        {
            TypeDefinition existing = _module.GetType(GeneratedNamespace, PreserveName);
            TypeDefinition attribute = existing;
            if (attribute == null)
            {
                TypeReference baseType = new TypeReference("System", "Attribute", _module, _corlib, false);
                attribute = new TypeDefinition(GeneratedNamespace, PreserveName,
                    TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class, baseType);
                MethodDefinition ctor = new MethodDefinition(".ctor",
                    MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, _module.TypeSystem.Void);
                ILProcessor il = ctor.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, new MethodReference(".ctor", _module.TypeSystem.Void, baseType) { HasThis = true });
                il.Emit(OpCodes.Ret);
                attribute.Methods.Add(ctor);
                _module.Types.Add(attribute);
                _stats.AddedTypes++;
            }

            for (int i = 0; i < attribute.Methods.Count; i++)
            {
                if (attribute.Methods[i].IsConstructor && !attribute.Methods[i].IsStatic)
                {
                    return attribute.Methods[i];
                }
            }

            throw new InvalidOperationException("PreserveAttribute 생성자를 찾지 못했습니다.");
        }

        private void AddPreserve(ICustomAttributeProvider target)
        {
            target.CustomAttributes.Add(new CustomAttribute(_preserveCtor));
            _stats.PreservedMembers++;
        }

        private void AddInternalsVisibleTo(AssemblyDefinition assembly)
        {
            const string attributeName = "System.Runtime.CompilerServices.InternalsVisibleToAttribute";
            for (int i = 0; i < assembly.CustomAttributes.Count; i++)
            {
                CustomAttribute existing = assembly.CustomAttributes[i];
                if (existing.AttributeType.FullName == attributeName && existing.ConstructorArguments.Count == 1
                    && existing.ConstructorArguments[0].Value as string == HotfixNames.PatchAssemblyName)
                {
                    return;
                }
            }

            TypeReference type = new TypeReference("System.Runtime.CompilerServices", "InternalsVisibleToAttribute", _module, _corlib, false);
            MethodReference ctor = new MethodReference(".ctor", _module.TypeSystem.Void, type) { HasThis = true };
            ctor.Parameters.Add(new ParameterDefinition(_module.TypeSystem.String));
            CustomAttribute attribute = new CustomAttribute(ctor);
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(_module.TypeSystem.String, HotfixNames.PatchAssemblyName));
            assembly.CustomAttributes.Add(attribute);
        }

        #endregion
    }

    /// <summary>
    /// 패치 어셈블리(InternalsVisibleTo 를 받은 친구 어셈블리)에서 멤버를 직접 쓸 수 있는지의 규칙입니다. 주입기(통로를 만들지)와 패치 빌더(통로로 돌릴지)가 같은 규칙을 씁니다.
    /// </summary>
    public static class HotfixAccessRules
    {
        /// <summary>타입과 바깥 타입이 모두 친구에게 보이는지(public 또는 internal 계열).</summary>
        public static bool IsTypeVisibleToFriend(TypeDefinition type)
        {
            for (TypeDefinition current = type; current != null; current = current.DeclaringType)
            {
                TypeAttributes visibility = current.Attributes & TypeAttributes.VisibilityMask;
                bool visible = visibility == TypeAttributes.Public || visibility == TypeAttributes.NotPublic || visibility == TypeAttributes.NestedPublic
                               || visibility == TypeAttributes.NestedAssembly || visibility == TypeAttributes.NestedFamORAssem;
                if (!visible)
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsMemberVisibleToFriend(FieldDefinition field)
        {
            return field.IsPublic || field.IsAssembly || field.IsFamilyOrAssembly;
        }

        public static bool IsMemberVisibleToFriend(MethodDefinition method)
        {
            return method.IsPublic || method.IsAssembly || method.IsFamilyOrAssembly;
        }

        /// <summary>
        /// 패치가 통로 없이 직접 부를 수 있는지. Mono 는 친구에게 보이면(public·internal 계열) 됩니다. IL2CPP + HybridCLR 는 거기에 더해 public 이거나 제네릭(메서드 자신 또는
        /// 선언 타입·바깥 타입이 제네릭)이어야 합니다. HybridCLR 브리지 생성기(MethodBridge Generator.ProcessMethod)는 private·internal 비제네릭 메서드만 건너뛰고,
        /// 제네릭 인스턴스는 접근 수준과 상관없이 브리지 대상으로 보기 때문입니다.
        /// </summary>
        public static bool IsDirectlyCallable(MethodDefinition method, bool hybridClr)
        {
            if (!IsMemberVisibleToFriend(method))
            {
                return false;
            }

            if (!hybridClr || method.IsPublic || method.HasGenericParameters)
            {
                return true;
            }

            for (TypeDefinition type = method.DeclaringType; type != null; type = type.DeclaringType)
            {
                if (type.HasGenericParameters)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
