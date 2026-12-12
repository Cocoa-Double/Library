using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Cocoa.Lib.Editor.Localization
{
    /// <summary>
    /// Localizer 의 조회 모드를 정하는 스크립팅 정의 기호 COCOALIB_LOCALIZATION_PRELOAD 를 메뉴로 켜고 끕니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 기호는 asmdef 가 아니라 Player Settings 의 Scripting Define Symbols 에 둡니다. 게임 코드 어셈블리도 같은 기호를 봐야 어느 조회 API 가 있는지 알 수 있기 때문입니다.
    /// 플랫폼을 바꿨을 때 모드가 달라지지 않도록 알려진 모든 빌드 대상에 함께 넣고 뺍니다. 체크 표시는 현재 활성 빌드 대상을 기준으로 합니다.
    /// </para>
    /// <para>
    /// 메뉴는 두 모드를 나란히 보여 주고 지금 모드에 체크를 붙입니다. 지금 모드의 메뉴는 눌러도 바뀔 것이 없으므로 비활성으로 둡니다.
    /// </para>
    /// <para>
    /// Localization 패키지에 의존하지 않으므로 패키지를 설치하기 전에도 모드를 미리 정해 둘 수 있습니다.
    /// 기호를 바꾸면 스크립트가 다시 컴파일되고, 다른 모드의 조회 함수(Get 과 GetAsync 등)를 부르는 코드는 컴파일 오류가 납니다.
    /// </para>
    /// <para>
    /// 이 메뉴는 전역 Player Settings 의 정의 기호만 읽고 씁니다. Unity 6 의 Build Profile 에 자체 Scripting Defines 를 둔 경우 그 프로필로 빌드할 때는 프로필의 기호가 쓰이므로,
    /// 그 Build Profile 에도 COCOALIB_LOCALIZATION_PRELOAD 를 직접 넣거나 빼 주세요. 그렇지 않으면 에디터와 빌드의 모드가 달라질 수 있습니다.
    /// </para>
    /// </remarks>
    public static class LocalizationModeMenu
    {
        #region Constants

        private const string PreloadMenuPath = "Cocoa/Lib/Localization/조회 모드/미리 캐싱 (동기 조회)";
        private const string OnDemandMenuPath = "Cocoa/Lib/Localization/조회 모드/필요할 때 조회 (비동기 조회)";
        private const string Symbol = "COCOALIB_LOCALIZATION_PRELOAD";
        private const string LogTag = "[Localization]";

        #endregion

        #region Fields

        //== 메뉴를 열 때마다 검증 함수가 불리므로 대상 목록은 처음 한 번만 만듭니다.
        private static NamedBuildTarget[] _targets;

        #endregion

        #region Menu Items

        [MenuItem(PreloadMenuPath, false, 130)]
        private static void SelectPreload()
        {
            ChangeMode(true);
        }

        [MenuItem(PreloadMenuPath, true)]
        private static bool ValidatePreload()
        {
            return ValidateMode(true);
        }

        [MenuItem(OnDemandMenuPath, false, 131)]
        private static void SelectOnDemand()
        {
            ChangeMode(false);
        }

        [MenuItem(OnDemandMenuPath, true)]
        private static bool ValidateOnDemand()
        {
            return ValidateMode(false);
        }

        #endregion

        #region Private Helpers - Mode

        //== 두 메뉴의 체크를 함께 맞추고, 지금 모드의 메뉴는 비활성으로 둡니다.
        private static bool ValidateMode(bool preload)
        {
            bool enabled = IsEnabled();
            Menu.SetChecked(PreloadMenuPath, enabled);
            Menu.SetChecked(OnDemandMenuPath, !enabled);

            //== 컴파일 중이나 플레이 중에 기호를 바꾸면 도메인 리로드가 겹치므로 막습니다.
            if (EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return false;
            }

            return enabled != preload;
        }

        private static void ChangeMode(bool enable)
        {
            if (enable == IsEnabled())
            {
                return;
            }

            string message = enable
                ? "미리 캐싱 모드로 바꿉니다.\n\n" +
                  "초기화와 언어 전환 때 문자열 테이블을 모두 읽어 두고, Localizer.Get / TryGet / Format / Contains 를 동기로 씁니다.\n" +
                  "GetAsync / FormatAsync 는 사라지므로 그 호출은 컴파일 오류가 납니다.\n\n" +
                  "모든 빌드 대상의 Scripting Define Symbols 에 " + Symbol + " 를 추가하고 스크립트를 다시 컴파일합니다."
                : "필요할 때 조회 모드로 바꿉니다.\n\n" +
                  "Localizer.GetAsync / FormatAsync 로 필요할 때 비동기로 조회합니다.\n" +
                  "Get / TryGet / Format / Contains 는 사라지므로 그 호출은 컴파일 오류가 납니다.\n\n" +
                  "모든 빌드 대상의 Scripting Define Symbols 에서 " + Symbol + " 를 빼고 스크립트를 다시 컴파일합니다.";

            if (!EditorUtility.DisplayDialog("Localization 조회 모드 변경", message, "변경", "취소"))
            {
                return;
            }

            int changed = 0;
            NamedBuildTarget[] targets = GetTargets();
            for (int i = 0; i < targets.Length; i++)
            {
                try
                {
                    string current = PlayerSettings.GetScriptingDefineSymbols(targets[i]);
                    string updated = enable ? AddSymbol(current) : RemoveSymbol(current);
                    if (!string.Equals(current, updated, StringComparison.Ordinal))
                    {
                        PlayerSettings.SetScriptingDefineSymbols(targets[i], updated);
                        changed++;
                    }
                }
                catch (Exception e)
                {
                    //== 이 에디터에서 다룰 수 없는 대상은 건너뜁니다.
                    Debug.LogWarning($"{LogTag} {targets[i].TargetName} 의 정의 기호를 바꾸지 못했습니다: {e.Message}");
                }
            }

            Debug.Log($"{LogTag} {(enable ? "미리 캐싱" : "필요할 때 조회")} 모드로 바꿨습니다. 빌드 대상 {changed} 개의 정의 기호를 바꿨습니다.");
        }

        #endregion

        #region Private Helpers

        //== 현재 활성 빌드 대상에 기호가 있는지로 판단합니다.
        private static bool IsEnabled()
        {
            try
            {
                BuildTargetGroup group = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget);
                NamedBuildTarget target = NamedBuildTarget.FromBuildTargetGroup(group);
                return HasSymbol(PlayerSettings.GetScriptingDefineSymbols(target));
            }
            catch (Exception)
            {
                return false;
            }
        }

        //== BuildTargetGroup 의 모든 값을 NamedBuildTarget 으로 바꿔 모읍니다. Unknown 이나 폐기된 값은 FromBuildTargetGroup 이 예외를 던지므로 건너뜁니다.
        //== Server 는 BuildTargetGroup 이 아니라 Standalone 의 하위 대상이라 따로 더합니다. 같은 이름은 한 번만 넣습니다.
        private static NamedBuildTarget[] GetTargets()
        {
            if (_targets != null)
            {
                return _targets;
            }

            List<NamedBuildTarget> targets = new List<NamedBuildTarget>();
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            Array groups = Enum.GetValues(typeof(BuildTargetGroup));
            for (int i = 0; i < groups.Length; i++)
            {
                BuildTargetGroup group = (BuildTargetGroup)groups.GetValue(i);
                if (group == BuildTargetGroup.Unknown)
                {
                    continue;
                }

                try
                {
                    NamedBuildTarget target = NamedBuildTarget.FromBuildTargetGroup(group);
                    if (!string.IsNullOrEmpty(target.TargetName) && names.Add(target.TargetName))
                    {
                        targets.Add(target);
                    }
                }
                catch (Exception)
                {
                    //== 이 에디터 버전에서 쓰지 않는 그룹입니다.
                }
            }

            if (names.Add(NamedBuildTarget.Server.TargetName))
            {
                targets.Add(NamedBuildTarget.Server);
            }

            _targets = targets.ToArray();
            return _targets;
        }

        private static bool HasSymbol(string defines)
        {
            if (string.IsNullOrEmpty(defines))
            {
                return false;
            }

            string[] parts = defines.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                if (string.Equals(parts[i].Trim(), Symbol, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static string AddSymbol(string defines)
        {
            if (HasSymbol(defines))
            {
                return defines;
            }

            return string.IsNullOrEmpty(defines) ? Symbol : defines.TrimEnd(';') + ";" + Symbol;
        }

        private static string RemoveSymbol(string defines)
        {
            if (!HasSymbol(defines))
            {
                return defines;
            }

            string[] parts = defines.Split(';');
            StringBuilder builder = new StringBuilder(defines.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0 || string.Equals(part, Symbol, StringComparison.Ordinal))
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append(';');
                }

                builder.Append(part);
            }

            return builder.ToString();
        }

        #endregion
    }
}
