using System;
using UnityEngine;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// Windows 로그인 때 자동 실행할지 정합니다. 현재 사용자의 Run 레지스트리 키(HKCU\Software\Microsoft\Windows\CurrentVersion\Run)를 씁니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 관리자 권한이 필요 없고, 다른 사용자 계정에는 영향이 없습니다. Windows 설정의 "시작 앱" 목록에서 사용자가 끈 경우(StartupApproved)는 이 값과 별개로 Windows 가 막습니다.
    /// </para>
    /// <para>
    /// 등록하는 명령은 기본으로 따옴표로 감싼 실행 파일 절대 경로입니다. 앱을 다른 폴더로 옮기면 경로가 낡으므로 DesktopWindow 가 시작할 때마다 설정에 맞춰 다시 씁니다(Reapply).
    /// Steam 처럼 런처를 거쳐야 하는 배포는 CommandOverride 로 "steam://rungameid/..." 같은 명령을 지정하세요.
    /// </para>
    /// <para>
    /// Windows 플레이어가 아니면 IsSupported 가 false 이고, 에디터에서는 설정만 바뀌고 레지스트리는 건드리지 않습니다.
    /// </para>
    /// </remarks>
    public static class DesktopStartup
    {
        #region Constants

        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

        #endregion

        #region Static Fields

        private static string _valueName;
        private static string _commandOverride;
        private static string _arguments;

        #endregion

        #region Properties

        /// <summary>이 플랫폼에서 자동 실행을 등록할 수 있는지.</summary>
        public static bool IsSupported
        {
            get
            {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>레지스트리 값 이름. 비우면 Application.productName 입니다. 같은 이름을 쓰는 다른 앱과 겹치지 않게 하세요.</summary>
        public static string ValueName
        {
            get { return string.IsNullOrEmpty(_valueName) ? Application.productName : _valueName; }
            set { _valueName = value; }
        }

        /// <summary>등록할 명령 전체. 비우면 실행 파일 경로(+ Arguments)를 씁니다.</summary>
        public static string CommandOverride
        {
            get { return _commandOverride ?? string.Empty; }
            set { _commandOverride = value; }
        }

        /// <summary>
        /// 실행 파일 뒤에 붙일 인자. 예: "--startup" 으로 붙여 자동 실행인지 구분할 수 있습니다. CommandOverride 를 쓰면 무시됩니다.
        /// 따옴표로 감싸지 않고 그대로 붙이므로, 공백이 든 값은 직접 따옴표를 넣으세요(예: "--profile \"My Pet\"").
        /// </summary>
        public static string Arguments
        {
            get { return _arguments ?? string.Empty; }
            set { _arguments = value; }
        }

        /// <summary>등록되어 있는지. 값 이름이 있기만 하면 true 이며 명령이 지금 것과 같은지는 보지 않습니다.</summary>
        public static bool IsEnabled
        {
            get { return GetRegisteredCommand() != null; }
        }

        /// <summary>지금 등록할 명령.</summary>
        public static string Command
        {
            get
            {
                if (!string.IsNullOrEmpty(_commandOverride))
                {
                    return _commandOverride;
                }

                string path = GetExecutablePath();
                if (string.IsNullOrEmpty(path))
                {
                    return string.Empty;
                }

                string quoted = "\"" + path + "\"";
                return string.IsNullOrEmpty(_arguments) ? quoted : quoted + " " + _arguments;
            }
        }

        #endregion

        #region Public Methods

        /// <summary>자동 실행을 켜거나 끕니다. 성공하면 true 입니다. 지원하지 않는 플랫폼에서는 false 입니다.</summary>
        public static bool SetEnabled(bool enabled)
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            return enabled ? WriteValue(ValueName, Command) : DeleteValue(ValueName);
#else
            return false;
#endif
        }

        /// <summary>
        /// 원하는 상태에 맞춥니다. 켜야 하는데 명령이 다르면(앱을 옮긴 경우) 다시 쓰고, 꺼야 하는데 남아 있으면 지웁니다. 이미 맞으면 레지스트리에 쓰지 않습니다.
        /// </summary>
        public static bool Reapply(bool enabled)
        {
            if (!IsSupported)
            {
                return false;
            }

            string registered = GetRegisteredCommand();
            if (enabled)
            {
                return registered == Command || SetEnabled(true);
            }

            return registered == null || SetEnabled(false);
        }

        /// <summary>
        /// 지정한 이름의 Run 값을 지웁니다. 제품 이름(값 이름)이 바뀐 뒤 예전 이름으로 남은 값을 지울 때 씁니다. 없으면 성공으로 봅니다.
        /// </summary>
        public static bool RemoveValue(string valueName)
        {
            if (string.IsNullOrEmpty(valueName))
            {
                return true;
            }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            return DeleteValue(valueName);
#else
            return false;
#endif
        }

        /// <summary>등록된 명령. 없으면 null 입니다.</summary>
        public static string GetRegisteredCommand()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            return ReadValue(ValueName);
#else
            return null;
#endif
        }

        #endregion

        #region Private Methods

        private static string GetExecutablePath()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            //== IL2CPP 에서 Process.GetCurrentProcess().MainModule 은 예외를 던져 GetModuleFileName 을 씁니다.
            return DesktopNative.GetExecutablePath();
#else
            return string.Empty;
#endif
        }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private static bool WriteValue(string name, string command)
        {
            if (string.IsNullOrEmpty(command))
            {
                Log.Warning("[DesktopStartup] 실행 파일 경로를 알 수 없어 자동 실행을 등록하지 못했습니다.");
                return false;
            }

            int result = DesktopNative.RegCreateKeyEx(DesktopNative.HKEY_CURRENT_USER, RunKeyPath, 0, null, 0, DesktopNative.KEY_WRITE, IntPtr.Zero, out IntPtr key, out int _);
            if (result != DesktopNative.ERROR_SUCCESS)
            {
                Log.Warning($"[DesktopStartup] Run 키를 열지 못했습니다. 오류 {result}");
                return false;
            }

            try
            {
                //== REG_SZ 크기는 끝의 널 문자까지 포함한 바이트 수입니다.
                result = DesktopNative.RegSetValueEx(key, name, 0, DesktopNative.REG_SZ, command, (command.Length + 1) * 2);
                if (result != DesktopNative.ERROR_SUCCESS)
                {
                    Log.Warning($"[DesktopStartup] 자동 실행 등록에 실패했습니다. 오류 {result}");
                }

                return result == DesktopNative.ERROR_SUCCESS;
            }
            finally
            {
                DesktopNative.RegCloseKey(key);
            }
        }

        private static bool DeleteValue(string name)
        {
            int result = DesktopNative.RegOpenKeyEx(DesktopNative.HKEY_CURRENT_USER, RunKeyPath, 0, DesktopNative.KEY_WRITE, out IntPtr key);
            if (result == DesktopNative.ERROR_FILE_NOT_FOUND)
            {
                return true;
            }

            if (result != DesktopNative.ERROR_SUCCESS)
            {
                return false;
            }

            try
            {
                result = DesktopNative.RegDeleteValue(key, name);
                return result == DesktopNative.ERROR_SUCCESS || result == DesktopNative.ERROR_FILE_NOT_FOUND;
            }
            finally
            {
                DesktopNative.RegCloseKey(key);
            }
        }

        private static string ReadValue(string name)
        {
            int result = DesktopNative.RegOpenKeyEx(DesktopNative.HKEY_CURRENT_USER, RunKeyPath, 0, DesktopNative.KEY_READ, out IntPtr key);
            if (result != DesktopNative.ERROR_SUCCESS)
            {
                return null;
            }

            try
            {
                int size = 0;
                result = DesktopNative.RegQueryValueEx(key, name, IntPtr.Zero, out int type, IntPtr.Zero, ref size);
                if (result != DesktopNative.ERROR_SUCCESS || size <= 0)
                {
                    return null;
                }

                IntPtr buffer = Marshal.AllocHGlobal(size + 2);
                try
                {
                    result = DesktopNative.RegQueryValueEx(key, name, IntPtr.Zero, out type, buffer, ref size);
                    if (result != DesktopNative.ERROR_SUCCESS)
                    {
                        return null;
                    }

                    //== 레지스트리 문자열은 널로 끝나지 않을 수도 있어 크기만큼만 읽고 끝의 널을 잘라 냅니다.
                    string value = Marshal.PtrToStringUni(buffer, size / 2);
                    return value.TrimEnd('\0');
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                DesktopNative.RegCloseKey(key);
            }
        }
#endif

        //== 도메인 리로드를 끈 에디터에서 이전 플레이 값이 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _valueName = null;
            _commandOverride = null;
            _arguments = null;
        }

        #endregion
    }
}
