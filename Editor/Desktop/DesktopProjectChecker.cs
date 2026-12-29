using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

using Cocoa.Lib.Desktop;

namespace Cocoa.Lib.Editor.Desktop
{
    /// <summary>
    /// 투명 데스크톱 창에 필요한 Player Settings, 카메라, 렌더 파이프라인 설정을 점검하고 고칩니다.
    /// </summary>
    /// <remarks>
    /// <para>필수 항목이 틀리면 창이 투명해지지 않거나(검은 배경) 클릭 통과 판정이 틀립니다. 권장 항목은 사용성 문제입니다.</para>
    /// <para>
    /// 필수: DXGI 플립 모델 끔(플립 모델 스왑체인은 DWM 알파 합성을 지원하지 않음), 창 모드, 백그라운드 실행(포커스 없이도 판정·애니메이션),
    /// Windows 그래픽 API 첫 번째가 Direct3D 11(D3D12 와 Vulkan 은 플립 모델만 써서 투명이 안 됨), 카메라를 알파 0 으로 지움, URP HDR 끔(알파 없는 HDR 버퍼).
    /// </para>
    /// <para>
    /// "필수 항목 고치기" 는 확인 없이 고칠 수 있는 필수 항목만 고칩니다. 그래픽 API 변경은 에디터 재시작을 부를 수 있어 확인을 받고, 권장 항목은 하나씩 고칩니다.
    /// </para>
    /// <para>
    /// 권장: 창 크기 변경 허용(SetWindowPos 크기 변경을 유니티가 따라가게), Alt+Enter 전체 화면 전환 끔, 단일 인스턴스, URP 후처리 알파 출력, 카메라 HDR 끔.
    /// </para>
    /// </remarks>
    public static class DesktopProjectChecker
    {
        #region Nested Types

        /// <summary>점검 결과 하나.</summary>
        public sealed class Issue
        {
            public readonly string Message;
            public readonly bool IsRequired;
            public readonly Action Fix;

            /// <summary>고치기 전에 물어볼 문구. 있으면 "필수 항목 고치기" 에서 빠지고, 하나씩 고칠 때 확인을 받습니다.</summary>
            public readonly string Confirmation;

            public Issue(string message, bool isRequired, Action fix, string confirmation = null)
            {
                Message = message;
                IsRequired = isRequired;
                Fix = fix;
                Confirmation = confirmation;
            }

            /// <summary>"필수 항목 고치기" 로 한 번에 고칠 수 있는지. 필수이고, 고칠 방법이 있고, 확인이 필요 없어야 합니다.</summary>
            public bool CanBatchFix
            {
                get { return IsRequired && Fix != null && string.IsNullOrEmpty(Confirmation); }
            }

            /// <summary>이 항목 하나를 고칩니다. 확인이 필요하면 대화 상자로 묻고, 취소하면 false.</summary>
            public bool Apply()
            {
                if (Fix == null)
                {
                    return false;
                }

                if (!string.IsNullOrEmpty(Confirmation) && !EditorUtility.DisplayDialog("Desktop 프로젝트 설정 점검", Confirmation, "고치기", "취소"))
                {
                    return false;
                }

                Fix();
                AssetDatabase.SaveAssets();
                return true;
            }
        }

        #endregion

        #region Constants

        private const string MenuPath = "Cocoa/Lib/Desktop/프로젝트 설정 점검";
        //== x64 는 필수로 봅니다. x86 은 같은 제약을 받지만 대부분 빌드하지 않으므로, 그 빌드 지원이 설치돼 있을 때만 권장 항목으로 봅니다.
        private static readonly BuildTarget[] WindowsTargets = { BuildTarget.StandaloneWindows64, BuildTarget.StandaloneWindows };

        #endregion

        #region Menu

        [MenuItem(MenuPath, priority = 130)]
        private static void OpenWindow()
        {
            DesktopProjectCheckerWindow.Open();
        }

        #endregion

        #region Public Methods

        /// <summary>문제를 모읍니다. 열린 씬의 카메라도 봅니다.</summary>
        public static List<Issue> Collect()
        {
            List<Issue> issues = new List<Issue>();
            CollectPlayerSettings(issues);
            CollectGraphicsApis(issues);
            CollectCameras(issues);
            CollectRenderPipeline(issues);
            return issues;
        }

        /// <summary>
        /// 필수 항목 중 확인 없이 고칠 수 있는 것만 고칩니다(그래픽 API 변경과 권장 항목은 빠짐). 고친 수를 돌려줍니다.
        /// </summary>
        /// <remarks>그래픽 API 변경은 에디터 재시작을 부를 수 있어 하나씩 확인을 받고, 권장 항목은 프로젝트 취향이라 하나씩 고칩니다.</remarks>
        public static int FixRequired(IEnumerable<Issue> issues)
        {
            int fixedCount = 0;
            foreach (Issue issue in issues)
            {
                if (!issue.CanBatchFix)
                {
                    continue;
                }

                issue.Fix();
                fixedCount++;
            }

            if (fixedCount > 0)
            {
                AssetDatabase.SaveAssets();
            }

            return fixedCount;
        }

        #endregion

        #region Private Methods - Player Settings

        private static void CollectPlayerSettings(List<Issue> issues)
        {
            if (PlayerSettings.useFlipModelSwapchain)
            {
                issues.Add(new Issue("Player > Resolution > Use DXGI flip model swapchain for D3D11 을 꺼야 합니다. 플립 모델에서는 창 뒤가 비치지 않습니다.", true, () => PlayerSettings.useFlipModelSwapchain = false));
            }

            if (PlayerSettings.fullScreenMode != FullScreenMode.Windowed)
            {
                issues.Add(new Issue("Player > Resolution > Fullscreen Mode 를 Windowed 로 해야 합니다.", true, () => PlayerSettings.fullScreenMode = FullScreenMode.Windowed));
            }

            if (!PlayerSettings.runInBackground)
            {
                issues.Add(new Issue("Player > Resolution > Run In Background 를 켜야 합니다. 펫은 대부분 포커스 없이 돌아갑니다.", true, () => PlayerSettings.runInBackground = true));
            }

            if (!PlayerSettings.resizableWindow)
            {
                issues.Add(new Issue("Player > Resolution > Resizable Window 를 켜는 것을 권장합니다. 꺼져 있으면 창 크기를 바꿀 때 해상도 API 로 한 번 더 맞춰야 합니다.", false, () => PlayerSettings.resizableWindow = true));
            }

            if (PlayerSettings.allowFullscreenSwitch)
            {
                issues.Add(new Issue("Player > Resolution > Allow Fullscreen Switch 를 끄는 것을 권장합니다. Alt+Enter 로 전체 화면이 되면 투명이 풀립니다.", false, () => PlayerSettings.allowFullscreenSwitch = false));
            }

            if (!PlayerSettings.forceSingleInstance)
            {
                issues.Add(new Issue("Player > Resolution > Force Single Instance 를 켜는 것을 권장합니다. 펫이 두 개 뜨면 트레이 아이콘과 저장 위치가 겹칩니다.", false, () => PlayerSettings.forceSingleInstance = true));
            }
        }

        private static void CollectGraphicsApis(List<Issue> issues)
        {
            for (int i = 0; i < WindowsTargets.Length; i++)
            {
                BuildTarget target = WindowsTargets[i];
                bool isX64 = target == BuildTarget.StandaloneWindows64;
                if (!isX64 && !BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, target))
                {
                    continue;
                }

                GraphicsDeviceType[] apis = PlayerSettings.GetGraphicsAPIs(target);
                bool usesDefault = PlayerSettings.GetUseDefaultGraphicsAPIs(target);
                if (!usesDefault && apis.Length > 0 && apis[0] == GraphicsDeviceType.Direct3D11)
                {
                    continue;
                }

                string current = usesDefault ? "자동" : string.Join(", ", apis.Select(api => api.ToString()));
                string bits = isX64 ? "x64" : "x86";
                issues.Add(new Issue($"Player > Other Settings > Graphics APIs for Windows({bits}) 의 첫 번째를 Direct3D11 로 고정해야 합니다(현재: {current}). D3D12 와 Vulkan 은 플립 모델만 써서 투명이 되지 않습니다.", isX64, () =>
                {
                    List<GraphicsDeviceType> list = new List<GraphicsDeviceType> { GraphicsDeviceType.Direct3D11 };
                    list.AddRange(PlayerSettings.GetGraphicsAPIs(target).Where(api => api != GraphicsDeviceType.Direct3D11));
                    PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
                    PlayerSettings.SetGraphicsAPIs(target, list.ToArray());
                }, $"Windows({bits}) 그래픽 API 를 Direct3D11 우선으로 바꿉니다.\n\n에디터가 지금 이 API 로 돌고 있다면 유니티가 에디터 재시작을 요청할 수 있습니다. 계속할까요?"));
            }
        }

        #endregion

        #region Private Methods - Cameras

        private static void CollectCameras(List<Issue> issues)
        {
            foreach (Camera camera in FindTargetCameras())
            {
                Camera target = camera;
                //== CameraClearFlags.Color 는 SolidColor 와 같은 값이라 하나만 봅니다.
                if (target.clearFlags != CameraClearFlags.SolidColor || target.backgroundColor.a > 0f)
                {
                    issues.Add(new Issue($"카메라 '{target.name}' 는 Solid Color 와 알파 0 인 배경색으로 지워야 합니다(현재: {target.clearFlags}, 알파 {target.backgroundColor.a:0.##}).", true, () =>
                    {
                        Undo.RecordObject(target, "Desktop 카메라 투명 배경");
                        target.clearFlags = CameraClearFlags.SolidColor;
                        Color color = target.backgroundColor;
                        target.backgroundColor = new Color(color.r, color.g, color.b, 0f);
                        EditorSceneManager.MarkSceneDirty(target.gameObject.scene);
                    }));
                }

                if (target.allowHDR)
                {
                    issues.Add(new Issue($"카메라 '{target.name}' 의 HDR 을 끄는 것을 권장합니다. 일부 HDR 버퍼 형식은 알파를 갖지 않습니다.", false, () =>
                    {
                        Undo.RecordObject(target, "Desktop 카메라 HDR 끄기");
                        target.allowHDR = false;
                        EditorSceneManager.MarkSceneDirty(target.gameObject.scene);
                    }));
                }
            }
        }

        //== 열린 씬의 DesktopWindow 가 지정한 카메라, 없으면 MainCamera 태그 카메라.
        private static List<Camera> FindTargetCameras()
        {
            List<Camera> cameras = new List<Camera>();
            DesktopWindow[] windows = UnityEngine.Object.FindObjectsByType<DesktopWindow>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < windows.Length; i++)
            {
                SerializedObject serialized = new SerializedObject(windows[i]);
                Camera camera = serialized.FindProperty("_camera")?.objectReferenceValue as Camera;
                if (camera != null && !cameras.Contains(camera))
                {
                    cameras.Add(camera);
                }
            }

            if (cameras.Count == 0 && Camera.main != null)
            {
                cameras.Add(Camera.main);
            }

            return cameras;
        }

        #endregion

        #region Private Methods - Render Pipeline

        //== URP 를 참조하지 않으려고 리플렉션으로 봅니다. 속성 이름이 바뀐 버전이면 조용히 건너뜁니다.
        private static void CollectRenderPipeline(List<Issue> issues)
        {
            RenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline;
            if (pipeline == null || pipeline.GetType().Name != "UniversalRenderPipelineAsset")
            {
                return;
            }

            AddBoolIssue(issues, pipeline, "supportsHDR", false, true, $"URP 에셋 '{pipeline.name}' 의 HDR 을 꺼야 합니다. 기본 HDR 버퍼(R11G11B10)는 알파가 없어 창 전체가 불투명해집니다.");
            AddBoolIssue(issues, pipeline, "allowPostProcessAlphaOutput", true, false, $"URP 에셋 '{pipeline.name}' 의 Post-processing > Alpha Processing 을 켜는 것을 권장합니다. 후처리를 쓰면 알파가 1 로 덮입니다.");
        }

        private static void AddBoolIssue(List<Issue> issues, UnityEngine.Object asset, string propertyName, bool expected, bool required, string message)
        {
            PropertyInfo property = asset.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);
            if (property == null || property.PropertyType != typeof(bool) || !property.CanRead)
            {
                return;
            }

            if ((bool)property.GetValue(asset) == expected)
            {
                return;
            }

            Action fix = null;
            if (property.CanWrite)
            {
                fix = () =>
                {
                    Undo.RecordObject(asset, "Desktop URP 설정");
                    property.SetValue(asset, expected);
                    EditorUtility.SetDirty(asset);
                };
            }

            issues.Add(new Issue(message, required, fix));
        }

        #endregion
    }

    /// <summary>
    /// 점검 결과를 보여 주고 고치는 창.
    /// </summary>
    public sealed class DesktopProjectCheckerWindow : EditorWindow
    {
        private List<DesktopProjectChecker.Issue> _issues = new List<DesktopProjectChecker.Issue>();
        private Vector2 _scroll;

        public static void Open()
        {
            DesktopProjectCheckerWindow window = GetWindow<DesktopProjectCheckerWindow>(true, "Desktop 프로젝트 설정 점검");
            window.minSize = new Vector2(520f, 260f);
            window.Refresh();
            window.Show();
        }

        private void OnEnable()
        {
            Refresh();
        }

        private void OnFocus()
        {
            Refresh();
        }

        private void Refresh()
        {
            _issues = DesktopProjectChecker.Collect();
            Repaint();
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(4f);
            DesktopProjectCheckerGui.DrawToolbar(_issues, Refresh, false);
            EditorGUILayout.Space(4f);
            DesktopProjectCheckerGui.DrawIssues(_issues, ref _scroll, Refresh);
        }
    }

    /// <summary>
    /// 점검 결과 목록을 그리는 공용 코드. 점검 창과 DesktopWindow 인스펙터가 함께 씁니다.
    /// </summary>
    internal static class DesktopProjectCheckerGui
    {
        private static readonly GUIContent FixRequiredContent = new GUIContent("필수 항목 고치기", "확인 없이 고칠 수 있는 필수 항목만 고칩니다. 그래픽 API 변경과 권장 항목은 각 항목의 고치기 버튼으로 하나씩 고치세요.");
        private static readonly GUILayoutOption[] RefreshWidth = { GUILayout.Width(100f) };
        private static readonly GUILayoutOption[] FixWidth = { GUILayout.Width(120f) };
        private static readonly GUILayoutOption[] NoOptions = new GUILayoutOption[0];

        //== "다시 점검" 과 "필수 항목 고치기" 버튼 줄. 인스펙터(inInspector)는 버튼 폭을 고정하지 않고 "점검 창 열기" 를 더합니다. 고친 뒤 refresh 로 다시 점검합니다.
        public static void DrawToolbar(List<DesktopProjectChecker.Issue> issues, Action refresh, bool inInspector)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("다시 점검", inInspector ? NoOptions : RefreshWidth))
                {
                    refresh();
                }

                using (new EditorGUI.DisabledScope(!issues.Exists(issue => issue.CanBatchFix)))
                {
                    if (GUILayout.Button(FixRequiredContent, inInspector ? NoOptions : FixWidth))
                    {
                        DesktopProjectChecker.FixRequired(issues);
                        refresh();
                    }
                }

                if (inInspector && GUILayout.Button("점검 창 열기"))
                {
                    DesktopProjectCheckerWindow.Open();
                }
            }
        }

        public static void DrawIssues(List<DesktopProjectChecker.Issue> issues, ref Vector2 scroll, Action onFixed)
        {
            if (issues.Count == 0)
            {
                EditorGUILayout.HelpBox("문제가 없습니다.", MessageType.Info);
                return;
            }

            scroll = EditorGUILayout.BeginScrollView(scroll);
            for (int i = 0; i < issues.Count; i++)
            {
                DesktopProjectChecker.Issue issue = issues[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.HelpBox((issue.IsRequired ? "[필수] " : "[권장] ") + issue.Message, issue.IsRequired ? MessageType.Error : MessageType.Warning);
                    using (new EditorGUI.DisabledScope(issue.Fix == null))
                    {
                        if (GUILayout.Button("고치기", GUILayout.Width(56f), GUILayout.ExpandHeight(true)))
                        {
                            if (issue.Apply())
                            {
                                onFixed?.Invoke();
                            }

                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }

            EditorGUILayout.EndScrollView();
        }
    }
}
