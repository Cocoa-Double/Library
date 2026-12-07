using System;

namespace Cocoa.Lib.Save
{
    /// <summary>
    /// 보관된 사본 하나의 정보입니다. SaveArchive.List 가 돌려줍니다.
    /// </summary>
    public readonly struct SaveArchiveInfo
    {
        #region Fields

        private readonly DateTime _takenAtUtc;
        private readonly string _path;

        #endregion

        #region Properties

        /// <summary>사본을 찍은 시간 구간의 시작(UTC, 시 단위).</summary>
        public DateTime TakenAtUtc
        {
            get { return _takenAtUtc; }
        }

        /// <summary>사본 파일의 절대 경로. 고객 지원에서 파일을 받을 때 씁니다.</summary>
        public string Path
        {
            get { return _path ?? string.Empty; }
        }

        #endregion

        #region Constructors

        public SaveArchiveInfo(DateTime takenAtUtc, string path)
        {
            _takenAtUtc = takenAtUtc;
            _path = path;
        }

        #endregion

        #region Public API

        public override string ToString()
        {
            return $"{_takenAtUtc:yyyy-MM-dd HH}:00 UTC";
        }

        #endregion
    }
}
