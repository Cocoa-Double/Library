using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Cocoa.Lib.Diagnostics
{
    /// <summary>
    /// 이번 실행의 로그를 파일에 씁니다. 모바일에는 Unity 가 남기는 로그 파일이 없어 직접 남깁니다.
    /// </summary>
    /// <remarks>
    /// Application.logMessageReceivedThreaded 로 들어오는 로그는 어느 스레드에서든 올 수 있어 잠금으로 막습니다.
    /// 에러, 예외, Assert 는 쓰는 즉시 내보내 크래시 직전 로그가 버퍼에 남은 채 사라지지 않게 합니다. 일반 로그는 모아 두었다가 Flush 때 내보냅니다.
    /// 프로세스가 죽어도 운영체제 버퍼로 넘긴 내용은 디스크에 기록되므로, 매번 디스크까지 내리지는 않습니다.
    /// 파일이 maxBytes 를 넘으면 일반 로그는 버리고 에러만 이어 쓰며, 두 배를 넘으면 더 쓰지 않습니다.
    /// </remarks>
    internal sealed class SessionLogWriter : IDisposable
    {
        #region Fields

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly object _gate = new object();
        private readonly long _maxBytes;
        private StreamWriter _writer;
        private long _bytes;
        private bool _isDirty;
        private bool _wroteLimitNotice;

        #endregion

        #region Constructors

        public SessionLogWriter(string path, long maxBytes)
        {
            _maxBytes = Math.Max(1024, maxBytes);

            //== 다른 도구가 실행 중에 파일을 열어 볼 수 있게 읽기 공유를 허용합니다.
            FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            _writer = new StreamWriter(stream, Utf8);
        }

        #endregion

        #region Public API

        public void Write(string condition, string stackTrace, LogType type)
        {
            bool isImportant = type == LogType.Error || type == LogType.Exception || type == LogType.Assert;

            lock (_gate)
            {
                if (_writer == null)
                {
                    return;
                }

                if (_bytes >= _maxBytes && (!isImportant || _bytes >= _maxBytes * 2))
                {
                    if (!_wroteLimitNotice)
                    {
                        _wroteLimitNotice = true;
                        WriteLineCore($"[{DateTime.UtcNow:HH:mm:ss.fff}] [CrashReporter] 로그가 크기 한도를 넘어 이후 일반 로그는 남기지 않습니다.");
                        _writer.Flush();
                    }

                    return;
                }

                StringBuilder line = new StringBuilder(condition != null ? condition.Length + 32 : 32);
                line.Append('[').Append(DateTime.UtcNow.ToString("HH:mm:ss.fff")).Append("] [").Append(type.ToString()).Append("] ").Append(condition);

                //== 일반 로그의 스택은 양이 많고 쓸모가 적어 에러 계열만 남깁니다.
                if (isImportant && !string.IsNullOrEmpty(stackTrace))
                {
                    line.Append('\n').Append(stackTrace.TrimEnd());
                }

                WriteLineCore(line.ToString());

                if (isImportant)
                {
                    _writer.Flush();
                    _isDirty = false;
                }
                else
                {
                    _isDirty = true;
                }
            }
        }

        /// <summary>크기 한도와 상관없이 한 줄을 쓰고 바로 내보냅니다. 보고 시점이나 멈춤처럼 반드시 남아야 하는 기록에 씁니다.</summary>
        public void WriteNotice(string text)
        {
            lock (_gate)
            {
                //== 한도와 상관없이 쓰되, 반복 호출로 끝없이 커지지 않게 세 배에서는 멈춥니다.
                if (_writer == null || _bytes >= _maxBytes * 3)
                {
                    return;
                }

                WriteLineCore($"[{DateTime.UtcNow:HH:mm:ss.fff}] [Notice] {text}");
                _writer.Flush();
                _isDirty = false;
            }
        }

        /// <summary>모아 둔 일반 로그를 내보냅니다.</summary>
        public void Flush()
        {
            lock (_gate)
            {
                if (_writer == null || !_isDirty)
                {
                    return;
                }

                _writer.Flush();
                _isDirty = false;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_writer == null)
                {
                    return;
                }

                try
                {
                    _writer.Flush();
                    _writer.Dispose();
                }
                finally
                {
                    _writer = null;
                }
            }
        }

        #endregion

        #region Private Helpers

        private void WriteLineCore(string line)
        {
            _writer.Write(line);
            _writer.Write('\n');

            //== 한글은 글자당 3바이트라 글자 수로 세면 실제 파일이 한도의 몇 배가 됩니다. 인코딩한 바이트 수로 셉니다.
            _bytes += Utf8.GetByteCount(line) + 1;
        }

        #endregion
    }
}
