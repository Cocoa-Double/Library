using System;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 실행 중에 치트를 검사하는 감지기의 공통 계약입니다. 게임은 감지기 종류와 상관없이 Detected 하나로 대응을 묶을 수 있습니다.
    /// </summary>
    /// <remarks>
    /// 감지기는 한 번 감지하면 스스로 멈추고 Reset 전까지 다시 알리지 않습니다. 치트 상태는 보통 계속 유지되므로, 막지 않으면 검사 때마다 같은 알림이 반복됩니다.
    /// 메인 스레드에서만 다루는 것을 전제로 합니다.
    /// </remarks>
    public interface ICheatDetector
    {
        /// <summary>감지기 이름. 로그와 서버 신고에서 어느 감지기인지 구분하는 데 씁니다.</summary>
        string Name { get; }

        /// <summary>검사가 돌고 있는지.</summary>
        bool IsRunning { get; }

        /// <summary>치트를 감지했는지. Reset 전까지 유지됩니다.</summary>
        bool IsDetected { get; }

        /// <summary>마지막으로 감지한 정보. 감지 전에는 default 입니다.</summary>
        CheatDetection LastDetection { get; }

        /// <summary>치트를 처음 감지하면 발생합니다.</summary>
        event Action<CheatDetection> Detected;

        /// <summary>검사를 시작합니다. 이미 돌고 있거나 감지한 상태면 아무 일도 하지 않습니다.</summary>
        void Start();

        /// <summary>검사를 멈춥니다. 감지 상태는 그대로 둡니다.</summary>
        void Stop();

        /// <summary>검사를 멈추고 감지 상태를 지웁니다. 다시 검사하려면 Start 를 부르세요.</summary>
        void Reset();

        /// <summary>감지를 직접 일으킵니다. 대응 흐름을 시험할 때 씁니다.</summary>
        void Trigger(string reason);
    }
}
