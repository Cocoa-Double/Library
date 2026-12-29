using System;

#if COCOALIB_UNITASK
using Cysharp.Threading.Tasks;
#else
using System.Threading.Tasks;
#endif

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// UniTask(COCOALIB_UNITASK)가 있을 때와 없을 때(Task) 똑같이 부를 수 있는 비동기 도우미입니다. 호출부마다 #if 를 두지 않게 합니다.
    /// </summary>
    /// <remarks>
    /// 반환 타입은 설치된 패키지에 따라 UniTask 계열 또는 Task 계열입니다. 모든 어셈블리가 같은 versionDefine 으로 COCOALIB_UNITASK 를 정하므로 호출하는 어셈블리와 항상 같은 쪽으로 컴파일됩니다.
    /// 호출부의 작업 타입 별칭(using StringTask = ...)은 C# 9 에 global using 이 없어 파일마다 그대로 둡니다.
    /// </remarks>
    public static class AsyncCompat
    {
#if COCOALIB_UNITASK
        #region Public API (UniTask)

        /// <summary>다음 프레임(PlayerLoop 의 다음 Update)까지 기다립니다.</summary>
        public static YieldAwaitable NextFrame()
        {
            return UniTask.Yield();
        }

        /// <summary>작업이 이미 끝났는지(성공, 실패, 취소 모두).</summary>
        public static bool IsCompleted<T>(UniTask<T> task)
        {
            return task.Status != UniTaskStatus.Pending;
        }

        /// <summary>여러 곳에서 기다릴 수 있게 바꿉니다. UniTask 는 한 번만 기다릴 수 있어 Preserve 합니다.</summary>
        public static UniTask<T> Preserve<T>(UniTask<T> task)
        {
            return task.Preserve();
        }

        /// <summary>끝난 작업을 돌려줍니다. 할당이 없습니다.</summary>
        public static UniTask<T> FromResult<T>(T value)
        {
            return UniTask.FromResult(value);
        }

        /// <summary>끝난 문자열 작업을 돌려줍니다. 할당이 없습니다.</summary>
        public static UniTask<string> FromResult(string value)
        {
            return UniTask.FromResult(value);
        }

        /// <summary>기다리지 않고 돌립니다. 새어 나온 예외는 UniTask 의 처리(UniTaskScheduler)로 남습니다.</summary>
        public static void Forget(UniTask task)
        {
            task.Forget();
        }

        #endregion
#else
        #region Fields

        //== 빈 문자열과 null 결과에 쓰는 끝난 Task. Task.FromResult 는 부를 때마다 할당하므로 미리 하나씩 만들어 둡니다.
        private static readonly Task<string> _emptyStringTask = Task.FromResult(string.Empty);
        private static readonly Task<string> _nullStringTask = Task.FromResult<string>(null);

        private static readonly Action<Task> _reportFault = ReportFault;

        #endregion

        #region Public API (Task)

        /// <summary>다음 프레임까지 기다립니다(UnitySynchronizationContext 를 거쳐 이어짐).</summary>
        public static System.Runtime.CompilerServices.YieldAwaitable NextFrame()
        {
            return Task.Yield();
        }

        /// <summary>작업이 이미 끝났는지(성공, 실패, 취소 모두).</summary>
        public static bool IsCompleted<T>(Task<T> task)
        {
            return task.IsCompleted;
        }

        /// <summary>여러 곳에서 기다릴 수 있게 바꿉니다. Task 는 원래 여러 번 기다릴 수 있어 그대로 돌려줍니다.</summary>
        public static Task<T> Preserve<T>(Task<T> task)
        {
            return task;
        }

        /// <summary>끝난 작업을 돌려줍니다.</summary>
        public static Task<T> FromResult<T>(T value)
        {
            return Task.FromResult(value);
        }

        /// <summary>끝난 문자열 작업을 돌려줍니다. null 과 빈 문자열은 미리 만든 Task 를 돌려줘 할당하지 않습니다.</summary>
        public static Task<string> FromResult(string value)
        {
            if (value == null)
            {
                return _nullStringTask;
            }

            if (value.Length == 0)
            {
                return _emptyStringTask;
            }

            return Task.FromResult(value);
        }

        /// <summary>기다리지 않고 돌립니다. 작업이 실패하면 예외를 관찰해 Debug.LogException 으로 남깁니다(관찰되지 않은 예외로 사라지지 않게). 취소는 남기지 않습니다.</summary>
        public static void Forget(this Task task)
        {
            if (task == null)
            {
                return;
            }

            if (task.IsCompleted)
            {
                if (task.IsFaulted)
                {
                    ReportFault(task);
                }

                return;
            }

            task.ContinueWith(_reportFault, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        #endregion

        #region Private Helpers

        private static void ReportFault(Task task)
        {
            //== 예전 async void 처럼 LogType.Exception 으로 남겨, 세션 로그가 바로 기록하게 합니다.
            Exception exception = task.Exception;
            UnityEngine.Debug.LogException(exception != null && exception.InnerException != null ? exception.InnerException : exception);
        }

        #endregion
#endif
    }
}
