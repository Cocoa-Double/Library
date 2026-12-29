using System;
using UnityEditor;
using UnityEngine;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 굽기 진입점의 공통 틀입니다. 보고서를 만들고, 실패를 보고서에 담고, 진행 표시줄을 닫고, 성공하면 이어지는 일(다시 굽기 연쇄)을 합니다.
    /// </summary>
    /// <remarks>SpriteBakeException 은 예상된 실패라 사유만 남기고, 그 밖의 예외는 사유를 남기면서 로그에 스택도 남깁니다.</remarks>
    internal static class BakeRunner
    {
        #region Public API

        public static SpriteSheetBaker.Report Run(UnityEngine.Object context, Action<SpriteSheetBaker.Report> core, Action<SpriteSheetBaker.Report> onSuccess)
        {
            SpriteSheetBaker.Report report = new SpriteSheetBaker.Report();
            try
            {
                core(report);
            }
            catch (SpriteBakeException exception)
            {
                report.Success = false;
                report.Error = exception.Message;
            }
            catch (Exception exception)
            {
                report.Success = false;
                report.Error = exception.Message;
                Debug.LogException(exception, context);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (report.Success)
            {
                onSuccess?.Invoke(report);
            }

            return report;
        }

        #endregion
    }
}
