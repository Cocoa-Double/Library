using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// Project Settings > Cocoa Lib > Hotfix 화면입니다(IMGUI).
    /// </summary>
    /// <remarks>
    /// "모든 함수 자동 주입" 을 켜려 하면 경고 다이얼로그(HotfixWarningDialog)를 띄우고 "켜기" 를 눌렀을 때만 켭니다. 모달 다이얼로그를 띄운 프레임은
    /// IMGUI 의 레이아웃 그룹 짝이 맞지 않게 되므로 GUIUtility.ExitGUI 로 이번 OnGUI 를 끝냅니다. Mono.Cecil 이 없으면 설치 안내와 버튼을 보여 줍니다.
    /// 목록 값은 한 줄에 하나씩 적는 글 상자로 편집합니다.
    /// </remarks>
    public sealed class HotfixSettingsProvider : SettingsProvider
    {
        #region Constants

        public const string SettingsPath = "Project/Cocoa Lib/Hotfix";
        private const float LabelWidth = 250f;

        #endregion

        #region Static Fields

        //== OnGUI 는 매 프레임 여러 번 불리므로 라벨을 미리 만들어 둡니다.
        private static readonly GUIContent EnabledLabel = new GUIContent("핫픽스 주입 사용", "빌드 때 [Hotfixable] 함수에 원격 패치 분기를 넣습니다");
        private static readonly GUIContent AutoInjectAllLabel = new GUIContent("모든 함수 자동 주입", "[assembly: Hotfixable] 어셈블리의 모든 함수([NoHotfix]·자동 제외 빼고)에 주입합니다");
        private static readonly GUIContent AccessorScopeLabel = new GUIContent("private 접근 통로 범위", "Auto: 필드는 주입한 타입마다, 메서드·생성자는 [Hotfixable] 을 붙인 타입만. 통로는 빌드 크기를 늘립니다");
        private static readonly GUIContent MinMethodIlBytesLabel = new GUIContent("자동 주입 제외 크기(IL 바이트)", "'모든 함수 자동 주입' 에서 본문이 이 크기 이하인 짧은 함수를 뺍니다. 0 이면 크기로는 빼지 않습니다. [Hotfixable] 을 직접 붙인 함수는 크기와 상관없이 주입합니다");
        private static readonly GUIContent OriginalCopyLabel = new GUIContent("원본 복사본(__orig) 생성", "패치에서 원래 동작을 부를 수 있게 본문을 복사해 둡니다(빌드 크기 증가)");
        private static readonly GUIContent PreserveModeLabel = new GUIContent("링커 보존 범위(link.xml)", "GeneratedOnly: 생성물만 / OwnerTypes: 주입한 타입 전체 / All: 어셈블리 전체");
        private static readonly GUIContent Il2cppLabel = new GUIContent("HybridCLR 없이 IL2CPP 주입(측정용)", "HybridCLR 가 없거나 꺼져 있으면 패치는 실행되지 않습니다");
        private static readonly GUIContent BridgeCheckLabel = new GUIContent("브리지 검사(출시 빌드)", "슬롯 시그니처가 마지막 HybridCLR 빌드 준비(Generate All) 이후 바뀌었으면 빌드를 멈춥니다. 끄면 경고만");
        private static readonly GUIContent StripAotLabel = new GUIContent("AOT 메타데이터 줄이기", "패치에 넣는 AOT 메타데이터에서 제네릭이 아닌 메서드 본문을 지웁니다");
        private static readonly GUIContent MaxAotLabel = new GUIContent("AOT 메타데이터 상한(바이트)", "항목 하나의 상한. 런타임 HotfixPatchHandler.MaxAotMetadataBytes 와 맞추세요");
        private static readonly GUIContent InjectInEditorLabel = new GUIContent("에디터에서도 주입(실험적)", "Play 모드에서 패치를 시험하려면 켭니다. 스크립트 컴파일이 모두 끝난 뒤 Library/ScriptAssemblies 의 DLL 에 주입합니다");
        private static readonly GUIContent PatchSourceLabel = new GUIContent("패치 소스 폴더", "프로젝트 루트 기준. Assets 밖이라 게임 코드로 컴파일되지 않습니다");
        private static readonly GUIContent BuildsFolderLabel = new GUIContent("기준 빌드 보관 폴더", "빌드 ID 별 hotfix-map.json 과 어셈블리 목록, 공용 저장소(store)");
        private static readonly GUIContent ArchivePdbLabel = new GUIContent("기준 빌드에 PDB 보관", "패치 디버깅용. 끄면 보관 크기가 줄어듭니다");
        private static readonly GUIContent MaxPatchMethodsLabel = new GUIContent("패치당 메서드 상한", "0 이면 제한 없음");
        private static readonly Dictionary<string, GUIContent> ListLabels = new Dictionary<string, GUIContent>();
        private static readonly GUIContent DevKeyLabel = new GUIContent("개발용 키 ID", "에디터 메뉴가 서명에 쓰는 dev- 키. 비우면 키 폴더의 첫 dev- 키");

        #endregion

        #region Fields

        private Vector2 _scroll;
        private bool _saveScheduled;

        #endregion

        #region Constructors

        public HotfixSettingsProvider()
            : base(SettingsPath, SettingsScope.Project, new HashSet<string> { "hotfix", "patch", "cecil", "핫픽스", "패치", "주입" })
        {
        }

        [SettingsProvider]
        public static SettingsProvider Create()
        {
            return new HotfixSettingsProvider();
        }

        #endregion

        #region SettingsProvider

        public override void OnGUI(string searchContext)
        {
            HotfixSettings settings = HotfixSettings.instance;
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            //== 한글 라벨이 기본 폭에서 잘려(예: "HybridCLR 없이 IL2CPP 주입(측정용)") 이 화면에서만 라벨 칸을 넓힙니다. 끝에서 되돌립니다.
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = LabelWidth;
            EditorGUI.BeginChangeCheck();

            DrawCecilStatus();
            DrawBackendStatus();
            DrawHybridClrStatus();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("주입", EditorStyles.boldLabel);
            settings.Enabled = EditorGUILayout.Toggle(EnabledLabel, settings.Enabled);
            using (new EditorGUI.DisabledScope(!settings.Enabled))
            {
                DrawAutoInjectAll(settings);
                settings.AccessorScope = (HotfixAccessorScope)EditorGUILayout.EnumPopup(AccessorScopeLabel, settings.AccessorScope);
                settings.MinMethodIlBytes = Mathf.Max(0, EditorGUILayout.IntField(MinMethodIlBytesLabel, settings.MinMethodIlBytes));
                EditorGUILayout.HelpBox(DescribeAutoExclusion(settings), MessageType.None);
                settings.GenerateOriginalCopy = EditorGUILayout.Toggle(OriginalCopyLabel, settings.GenerateOriginalCopy);
                settings.PreserveMode = (HotfixPreserveMode)EditorGUILayout.EnumPopup(PreserveModeLabel, settings.PreserveMode);
                settings.InjectIl2cppWithoutInterpreter = EditorGUILayout.Toggle(Il2cppLabel, settings.InjectIl2cppWithoutInterpreter);
                settings.InjectInEditor = EditorGUILayout.Toggle(InjectInEditorLabel, settings.InjectInEditor);

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("대상 규칙", EditorStyles.boldLabel);
                settings.ExtraAssemblies = DrawList("전체 주입 어셈블리", "[assembly: Hotfixable] 없이 전체를 대상으로 볼 어셈블리(서드파티 등)", settings.ExtraAssemblies);
                settings.OptIn = DrawList("기본 제외 해제", "Save·Network 중 켤 이름(예: CocoaLib.Network, Cocoa.Lib.Save)", settings.OptIn);
                settings.DeniedNamePatterns = DrawList("금지 이름(결제·인증)", "타입·메서드·필드 이름에 이 글자가 있으면 [Hotfixable] 이 있어도 주입하지 않고, 통로도 만들지 않으며, 패치에서 부를 수도 없습니다(주입은 네임스페이스까지, 패치 검사는 타입·멤버 이름만 봄). Login 처럼 넓은 글자는 LoginReward 같은 게임 코드도 막으니 필요하면 좁히세요", settings.DeniedNamePatterns);
                EditorGUILayout.HelpBox("CocoaLib 의 Security·Ads, 핫픽스·패치 기반 코드, Unity·System 어셈블리는 설정과 상관없이 주입하지 않습니다.", MessageType.None);

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("패치 빌더", EditorStyles.boldLabel);
                settings.PatchSourceFolder = EditorGUILayout.TextField(PatchSourceLabel, settings.PatchSourceFolder);
                settings.BuildsFolder = EditorGUILayout.TextField(BuildsFolderLabel, settings.BuildsFolder);
                settings.ArchivePdb = EditorGUILayout.Toggle(ArchivePdbLabel, settings.ArchivePdb);
                settings.MaxPatchMethods = Mathf.Max(0, EditorGUILayout.IntField(MaxPatchMethodsLabel, settings.MaxPatchMethods));
                settings.ExtraForbiddenPrefixes = DrawList("추가 금지 호출", "패치에서 부를 수 없는 멤버 접두사(예: 결제 SDK 네임스페이스)", settings.ExtraForbiddenPrefixes);
                settings.DevKeyId = EditorGUILayout.TextField(DevKeyLabel, settings.DevKeyId);

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("IL2CPP (HybridCLR)", EditorStyles.boldLabel);
                settings.HybridClrBridgeCheck = EditorGUILayout.Toggle(BridgeCheckLabel, settings.HybridClrBridgeCheck);
                settings.StripAotMetadata = EditorGUILayout.Toggle(StripAotLabel, settings.StripAotMetadata);
                settings.MaxAotMetadataBytes = Mathf.Max(0, EditorGUILayout.IntField(MaxAotLabel, settings.MaxAotMetadataBytes));
            }

            //== 개인키 빌드 검사는 핫픽스 주입을 끄고 데이터 패치만 써도(Trust Store 에셋이 있으면) 돌므로 주입 설정과 따로 둡니다.
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("개인키 빌드 검사", EditorStyles.boldLabel);
            settings.KeyGuardExcludedPaths = DrawList("개인키 검사 제외 경로", "빌드 전 개인키 검사에서 건너뛸 폴더·파일(프로젝트 루트 기준). 서드파티 SDK 의 테스트 인증서처럼 일부러 둔 파일만 적으세요", settings.KeyGuardExcludedPaths);

            if (EditorGUI.EndChangeCheck())
            {
                ScheduleSave();
            }

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("기준 빌드 폴더 열기"))
                {
                    string folder = HotfixSettings.ProjectPath(settings.BuildsFolder);
                    System.IO.Directory.CreateDirectory(folder);
                    EditorUtility.RevealInFinder(folder);
                }

                if (GUILayout.Button("키 폴더 열기"))
                {
                    System.IO.Directory.CreateDirectory(PatchSigner.DefaultKeyDirectory);
                    EditorUtility.RevealInFinder(PatchSigner.DefaultKeyDirectory);
                }
            }

            EditorGUIUtility.labelWidth = previousLabelWidth;
            EditorGUILayout.EndScrollView();
        }

        //== 자동 주입에서 무엇이 빠지는지를 지금 값으로 풀어 씁니다("이 크기 이하만 주입" 으로 읽히지 않게).
        private static string DescribeAutoExclusion(HotfixSettings settings)
        {
            string scope = settings.AutoInjectAll ? "지금 '모든 함수 자동 주입' 이 켜져 있어 적용됩니다." : "'모든 함수 자동 주입' 을 켰을 때만 적용됩니다([Hotfixable] 만 쓰면 상관없음).";
            if (settings.MinMethodIlBytes <= 0)
            {
                return "크기로는 빼지 않습니다(값 0). 자동 프로퍼티 접근자({ get; set; })만 자동 주입에서 빠집니다. " + scope;
            }

            return $"본문이 IL {settings.MinMethodIlBytes} 바이트 이하인 짧은 함수와 자동 프로퍼티 접근자({{ get; set; }})는 자동 주입에서 빠지고, 그보다 큰 함수는 모두 주입합니다. "
                   + "빠진 함수도 [Hotfixable] 을 직접 붙이면 주입합니다. 0 으로 두면 크기로는 빼지 않습니다. " + scope;
        }

        //== 창을 닫거나 다른 설정으로 옮길 때는 미뤄 둔 저장을 바로 합니다(에디터를 곧바로 끄는 경우 대비).
        public override void OnDeactivate()
        {
            if (_saveScheduled)
            {
                _saveScheduled = false;
                HotfixSettings.instance.SaveSettings();
            }
        }

        #endregion

        #region Private Helpers

        //== 글자를 칠 때마다 파일을 쓰지 않도록, 바뀐 프레임 뒤에 한 번만 저장합니다.
        private void ScheduleSave()
        {
            if (_saveScheduled)
            {
                return;
            }

            _saveScheduled = true;
            EditorApplication.delayCall += () =>
            {
                _saveScheduled = false;
                HotfixSettings.instance.SaveSettings();
            };
        }

        private static void DrawAutoInjectAll(HotfixSettings settings)
        {
            bool wanted = EditorGUILayout.Toggle(AutoInjectAllLabel, settings.AutoInjectAll);
            if (wanted != settings.AutoInjectAll)
            {
                if (wanted)
                {
                    //== 모달 다이얼로그를 띄운 프레임은 레이아웃 짝이 깨지므로 값을 반영한 뒤 이번 OnGUI 를 끝냅니다.
                    if (HotfixWarningDialog.ConfirmEnableAutoInjectAll())
                    {
                        settings.AutoInjectAll = true;
                        settings.SaveSettings();
                    }

                    GUIUtility.ExitGUI();
                }

                settings.AutoInjectAll = false;
            }

            if (settings.AutoInjectAll)
            {
                EditorGUILayout.HelpBox(HotfixWarningDialog.IsKorean
                    ? "자동 주입이 켜져 있습니다. 빌드마다 주입한 함수 수를 콘솔 경고로 남깁니다. 결제·광고·인증·저장 암호화 코드에 [NoHotfix] 를 붙였는지 확인하세요. [BurstCompile] 잡이 부르는 메서드는 자동으로 빼지만, 그런 메서드에 [Hotfixable] 을 직접 붙이면 Burst 컴파일이 실패합니다."
                    : "Automatic injection is on. Each build logs a console warning with the injected method count. Make sure payments, ads, authentication and save encryption are marked [NoHotfix]. Methods called from [BurstCompile] jobs are excluded automatically, but marking them [Hotfixable] directly breaks Burst compilation.",
                    MessageType.Warning);
            }
        }

        private static void DrawCecilStatus()
        {
            if (HotfixCecilInstaller.IsInstalled)
            {
                return;
            }

            EditorGUILayout.HelpBox("Mono.Cecil(com.unity.nuget.mono-cecil)이 없어 IL 주입기와 패치 빌더가 꺼져 있습니다. 설치하면 스크립트를 다시 컴파일한 뒤 켜집니다. 설정은 미리 고칠 수 있습니다.", MessageType.Info);
            using (new EditorGUI.DisabledScope(HotfixCecilInstaller.IsInstalling))
            {
                if (GUILayout.Button(HotfixCecilInstaller.IsInstalling ? "설치 중..." : "Mono.Cecil 설치"))
                {
                    HotfixCecilInstaller.Install();
                }
            }
        }

        private static void DrawBackendStatus()
        {
            try
            {
                NamedBuildTarget target = NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget));
                if (PlayerSettings.GetScriptingBackend(target) == ScriptingImplementation.IL2CPP && !HotfixHybridClr.IsActive)
                {
                    EditorGUILayout.HelpBox("지금 빌드 대상은 IL2CPP 입니다. HybridCLR 가 없거나 꺼져 있으면 코드 패치를 실행할 수 없어 기본으로 주입을 건너뜁니다. 데이터 패치(원격 설정, 테이블, 카탈로그)는 그대로 동작합니다. "
                                            + "IL2CPP 에서 코드 패치를 쓰려면 HybridCLR 를 설치하세요.", MessageType.Info);
                    if (!HotfixHybridClr.IsPackageInstalled)
                    {
                        using (new EditorGUI.DisabledScope(HotfixHybridClrInstaller.IsInstalling))
                        {
                            if (GUILayout.Button(HotfixHybridClrInstaller.IsInstalling ? "설치 중..." : "HybridCLR 설치 (IL2CPP 핫픽스)"))
                            {
                                HotfixHybridClrInstaller.Install();
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                //== 이 에디터에서 다룰 수 없는 빌드 대상입니다.
            }
        }

        private static void DrawHybridClrStatus()
        {
            string status = HotfixHybridClr.DescribeStatus(out MessageType type);
            if (status != null)
            {
                EditorGUILayout.HelpBox(status, type);
            }
        }

        private static List<string> DrawList(string label, string tooltip, List<string> values)
        {
            string text = string.Join("\n", values ?? new List<string>());
            if (!ListLabels.TryGetValue(label, out GUIContent content))
            {
                content = new GUIContent(label, tooltip);
                ListLabels.Add(label, content);
            }

            EditorGUILayout.LabelField(content);
            string edited = EditorGUILayout.TextArea(text, GUILayout.MinHeight(36));
            if (edited == text)
            {
                return values;
            }

            List<string> result = new List<string>();
            string[] lines = edited.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length > 0)
                {
                    result.Add(line);
                }
            }

            return result;
        }

        #endregion
    }
}
