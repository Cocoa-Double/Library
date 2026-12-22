using UnityEditor;
using UnityEngine;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// "모든 함수 자동 주입"(AutoInjectAll)을 켤 때 띄우는 경고입니다. 시스템 언어가 한국어면 한국어, 아니면 영어로 보여 주고 "켜기" 를 눌렀을 때만 켭니다.
    /// </summary>
    public static class HotfixWarningDialog
    {
        #region Constants

        public const string TitleKo = "모든 함수에 핫픽스 자동 주입을 켭니다";

        public const string MessageKo =
            "이 설정을 켜면 핫픽스를 허용한 어셈블리의 모든 함수([NoHotfix] 와 자동 제외 대상은 빼고)에 원격 패치 분기가 들어가고, private 멤버 접근 통로가 함께 만들어집니다.\n\n" +
            "- 출시 후 서명된 패치로 이 함수들의 동작을 바꿀 수 있게 됩니다. 서명 키가 유출되면 앱 동작이 원격으로 바뀔 수 있습니다.\n" +
            "- 빌드 크기와 IL2CPP 빌드 시간이 늘어납니다. 늘어난 크기는 Injection Report 에서 확인하세요.\n" +
            "- iOS App Store 심사 지침과 Google Play 정책은 앱의 기능을 바꾸는 코드 다운로드를 제한합니다. 핫픽스는 버그 수정에만 쓰세요. 스토어 정책을 지킬 책임은 앱 개발자에게 있습니다.\n" +
            "- 결제·광고·인증·저장 암호화처럼 바뀌면 안 되는 코드에 [NoHotfix] 를 붙였는지 확인하세요.\n\n" +
            "계속하시겠습니까?";

        public const string OkKo = "켜기";
        public const string CancelKo = "취소";

        public const string TitleEn = "Enable automatic hotfix injection for all methods";

        public const string MessageEn =
            "When enabled, every method in hotfix-enabled assemblies (except [NoHotfix] and automatically excluded methods) gets a remote patch branch, and accessors for private members are generated.\n\n" +
            "- After release, signed patches can change how these methods behave. If your signing key leaks, your app's behavior could be changed remotely.\n" +
            "- Build size and IL2CPP build time will increase. Check the added size in the Injection Report.\n" +
            "- The iOS App Store Review Guidelines and Google Play policies restrict downloading code that changes an app's features. Use hotfixes for bug fixes only. You are responsible for complying with store policies.\n" +
            "- Make sure code that must not change, such as payments, ads, authentication and save encryption, is marked [NoHotfix].\n\n" +
            "Do you want to continue?";

        public const string OkEn = "Enable";
        public const string CancelEn = "Cancel";

        #endregion

        #region Public API

        /// <summary>시스템 언어가 한국어인지.</summary>
        public static bool IsKorean
        {
            get { return Application.systemLanguage == SystemLanguage.Korean; }
        }

        /// <summary>경고를 띄우고 "켜기" 를 누르면 true.</summary>
        public static bool ConfirmEnableAutoInjectAll()
        {
            return IsKorean
                ? EditorUtility.DisplayDialog(TitleKo, MessageKo, OkKo, CancelKo)
                : EditorUtility.DisplayDialog(TitleEn, MessageEn, OkEn, CancelEn);
        }

        #endregion
    }
}
