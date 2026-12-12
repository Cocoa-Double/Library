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
    /// 예외(Exception)는 크래시로 이어질 가능성이 가장 높아 항상 즉시 내보냅니다.
    /// 에러와 Assert 는 같은 로그가 매 프레임 나는 경우 줄마다 파일 쓰기가 일어나지 않도록, 즉시 내보내기를 1초에 ImmediateFlushesPerSecond 번까지만 하고 나머지는 다음 Flush 에 맡깁니다.
    /// 프로세스가 죽어도 운영체제 버퍼로 넘긴 내용은 디스크에 기록되므로, 매번 디스크까지 내리지는 않습니다.
    /// 파일이 maxBytes 를 넘으면 일반 로그는 버리고 에러만 이어 쓰며, 두 배를 넘으면 더 쓰지 않습니다.
    /// <para>
    /// 로그 한 줄마다 불리므로 줄을 문자열로 조립하지 않고 조각을 바로 씁니다. 시각은 문화권 설정과 상관없이 HH:mm:ss.fff(UTC)로 남깁니다.
    /// </para>
    /// </remarks>
    internal sealed class SessionLogWriter : IDisposable
    {
        #region Constants

        //== 에러와 Assert 를 바로 내보내는 횟수 상한(1초당). 넘친 줄은 CrashReporter 의 주기적 Flush 로 내보냅니다. 예외는 세지 않고 늘 바로 내보냅니다.
        private const int ImmediateFlushesPerSecond = 5;

        //== StreamWriter 의 문자 버퍼 크기. 기본값(1024)이면 로그가 몰릴 때 파일 쓰기가 잦아집니다.
        private const int WriterBufferSize = 16 * 1024;

        //== "[HH:mm:ss.fff]" 의 길이.
        private const int StampLength = 14;

        #endregion

        #region Fields

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        //== LogType 값 순서(Error, Assert, Warning, Log, Exception)의 이름. 줄마다 enum 을 문자열로 바꾸면 할당이 생겨 미리 만들어 둡니다.
        private static readonly string[] LogTypeNames = { "Error", "Assert", "Warning", "Log", "Exception" };

        private readonly object _gate = new object();
        private readonly long _maxBytes;
        private readonly char[] _stamp = new char[StampLength];

        //== 문자열 앞부분만 쓸 때 쓰는 재사용 버퍼. 스택 끝의 줄바꿈을 잘라 내려고 Substring 하지 않기 위해 둡니다.
        private char[] _scratch = new char[1024];
        private StreamWriter _writer;
        private long _bytes;
        private bool _isDirty;
        private bool _wroteLimitNotice;
        private long _flushWindowStartTicks;
        private int _flushesInWindow;

        #endregion

        #region Constructors

        public SessionLogWriter(string path, long maxBytes)
        {
            _maxBytes = Math.Max(1024, maxBytes);

            //== 다른 도구가 실행 중에 파일을 열어 볼 수 있게 읽기 공유를 허용합니다.
            FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            _writer = new StreamWriter(stream, Utf8, WriterBufferSize);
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

                long nowTicks = DateTime.UtcNow.Ticks;
                if (_bytes >= _maxBytes && (!isImportant || _bytes >= _maxBytes * 2))
                {
                    if (!_wroteLimitNotice)
                    {
                        _wroteLimitNotice = true;
                        WriteStamp(nowTicks);
                        WriteTextCore(" [CrashReporter] 로그가 크기 한도를 넘어 이후 일반 로그는 남기지 않습니다.");
                        WriteNewLine();
                        _writer.Flush();
                    }

                    return;
                }

                //== [시각] [종류] 본문 순서로 조각을 바로 씁니다. 줄 전체를 문자열로 만들면 줄마다 본문 길이의 사본이 두 번 생깁니다.
                WriteStamp(nowTicks);
                WriteTextCore(" [");
                WriteTextCore(GetTypeName(type));
                WriteTextCore("] ");
                WriteTextCore(condition);

                //== 일반 로그의 스택은 양이 많고 쓸모가 적어 에러 계열만 남깁니다. 끝의 공백과 줄바꿈은 잘라 냅니다.
                if (isImportant && !string.IsNullOrEmpty(stackTrace))
                {
                    int end = stackTrace.Length;
                    while (end > 0 && char.IsWhiteSpace(stackTrace[end - 1]))
                    {
                        end--;
                    }

                    if (end > 0)
                    {
                        WriteNewLine();
                        WritePrefix(stackTrace, end);
                    }
                }

                WriteNewLine();

                //== 예외는 상한 없이 바로 내보내고, 에러와 Assert 는 상한 안에서만 바로 내보냅니다.
                if (type == LogType.Exception || (isImportant && TryTakeImmediateFlush(nowTicks)))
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

                WriteStamp(DateTime.UtcNow.Ticks);
                WriteTextCore(" [Notice] ");
                WriteTextCore(text);
                WriteNewLine();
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

        //== "[HH:mm:ss.fff]" 를 미리 잡은 버퍼에 채워 씁니다. DateTime.ToString 은 호출마다 서식을 해석하고 문화권의 시간 구분자를 따릅니다.
        private void WriteStamp(long utcTicks)
        {
            long milliseconds = (utcTicks % TimeSpan.TicksPerDay) / TimeSpan.TicksPerMillisecond;
            int hours = (int)(milliseconds / 3600000L);
            int minutes = (int)(milliseconds / 60000L % 60L);
            int seconds = (int)(milliseconds / 1000L % 60L);
            int millis = (int)(milliseconds % 1000L);

            char[] stamp = _stamp;
            stamp[0] = '[';
            stamp[1] = (char)('0' + hours / 10);
            stamp[2] = (char)('0' + hours % 10);
            stamp[3] = ':';
            stamp[4] = (char)('0' + minutes / 10);
            stamp[5] = (char)('0' + minutes % 10);
            stamp[6] = ':';
            stamp[7] = (char)('0' + seconds / 10);
            stamp[8] = (char)('0' + seconds % 10);
            stamp[9] = '.';
            stamp[10] = (char)('0' + millis / 100);
            stamp[11] = (char)('0' + millis / 10 % 10);
            stamp[12] = (char)('0' + millis % 10);
            stamp[13] = ']';

            _writer.Write(stamp, 0, StampLength);
            _bytes += StampLength;
        }

        private void WriteTextCore(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            _writer.Write(text);

            //== 한글은 글자당 3바이트라 글자 수로 세면 실제 파일이 한도의 몇 배가 됩니다. 인코딩한 바이트 수로 셉니다.
            _bytes += Utf8.GetByteCount(text);
        }

        //== text 의 앞 length 글자만 씁니다.
        private void WritePrefix(string text, int length)
        {
            if (_scratch.Length < length)
            {
                _scratch = new char[Math.Max(length, _scratch.Length * 2)];
            }

            text.CopyTo(0, _scratch, 0, length);
            _writer.Write(_scratch, 0, length);
            _bytes += Utf8.GetByteCount(_scratch, 0, length);
        }

        private void WriteNewLine()
        {
            _writer.Write('\n');
            _bytes += 1;
        }

        //== 1초 창마다 즉시 내보내기 횟수를 셉니다. 상한을 넘으면 false 를 돌려 다음 주기적 Flush 에 맡깁니다.
        private bool TryTakeImmediateFlush(long nowTicks)
        {
            if (nowTicks - _flushWindowStartTicks >= TimeSpan.TicksPerSecond || nowTicks < _flushWindowStartTicks)
            {
                _flushWindowStartTicks = nowTicks;
                _flushesInWindow = 0;
            }

            if (_flushesInWindow >= ImmediateFlushesPerSecond)
            {
                return false;
            }

            _flushesInWindow++;
            return true;
        }

        private static string GetTypeName(LogType type)
        {
            int index = (int)type;
            return index >= 0 && index < LogTypeNames.Length ? LogTypeNames[index] : type.ToString();
        }

        #endregion
    }
}
