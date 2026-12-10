namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 재생 중에 발생한 이벤트입니다. 이름과 함께 정수, 실수, 문자열 값을 하나씩 가집니다(Spine 이벤트와 같은 구성).
    /// </summary>
    public readonly struct SpriteEvent
    {
        #region Fields

        private readonly string _name;
        private readonly int _int;
        private readonly float _float;
        private readonly string _string;
        private readonly string _clipName;
        private readonly int _track;

        #endregion

        #region Properties

        /// <summary>이벤트 이름. 예: hit</summary>
        public string Name
        {
            get { return _name; }
        }

        /// <summary>정수 값.</summary>
        public int Int
        {
            get { return _int; }
        }

        /// <summary>실수 값.</summary>
        public float Float
        {
            get { return _float; }
        }

        /// <summary>문자열 값. 없으면 빈 문자열.</summary>
        public string String
        {
            get { return _string ?? string.Empty; }
        }

        /// <summary>이벤트가 난 애니메이션 이름.</summary>
        public string ClipName
        {
            get { return _clipName; }
        }

        /// <summary>이벤트가 난 트랙.</summary>
        public int Track
        {
            get { return _track; }
        }

        #endregion

        #region Constructors

        public SpriteEvent(string name, int intValue, float floatValue, string stringValue, string clipName, int track)
        {
            _name = name;
            _int = intValue;
            _float = floatValue;
            _string = stringValue;
            _clipName = clipName;
            _track = track;
        }

        #endregion

        #region Public API

        public override string ToString()
        {
            return $"{_name} (int={_int}, float={_float}, string={String}, clip={_clipName}, track={_track})";
        }

        #endregion
    }
}
