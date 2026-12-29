using UnityEditor;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 굽기 진행 표시줄. 자주 그리면 느리므로 0.1 초보다 자주 바꾸지 않습니다. 닫기는 BakeRunner 가 합니다.
    /// </summary>
    internal sealed class BakeProgress
    {
        #region Constants

        private const double Interval = 0.1d;

        #endregion

        #region Fields

        private readonly string _title;
        private double _lastTime;

        #endregion

        #region Constructors

        public BakeProgress(string title)
        {
            _title = title;
        }

        #endregion

        #region Public API

        public void Show(string info, float progress)
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - _lastTime < Interval)
            {
                return;
            }

            _lastTime = now;
            EditorUtility.DisplayProgressBar(_title, info, progress);
        }

        /// <summary>다음 Show 가 바로 그려지게 합니다. 새 굽기를 시작할 때 부릅니다.</summary>
        public void Reset()
        {
            _lastTime = 0d;
        }

        #endregion
    }
}
