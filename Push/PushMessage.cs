using System.Collections.Generic;

namespace Cocoa.Lib.Push
{
    /// <summary>
    /// 받은 푸시 메시지 하나입니다. 알림에 표시할 제목과 본문, 라우팅에 쓸 data payload 를 담습니다.
    /// </summary>
    /// <remarks>
    /// 데이터 전용 푸시(notification payload 없음)는 Title 과 Body 가 빈 문자열입니다.
    /// </remarks>
    public readonly struct PushMessage
    {
        #region Fields

        private readonly string _messageId;
        private readonly string _from;
        private readonly string _title;
        private readonly string _body;
        private readonly IReadOnlyDictionary<string, string> _data;

        #endregion

        #region Properties

        /// <summary>공급자가 붙인 메시지 ID. 없으면 빈 문자열.</summary>
        public string MessageId
        {
            get { return _messageId ?? string.Empty; }
        }

        /// <summary>토픽 푸시면 "/topics/이름", 대상 지정 푸시면 빈 문자열.</summary>
        public string From
        {
            get { return _from ?? string.Empty; }
        }

        /// <summary>알림 제목.</summary>
        public string Title
        {
            get { return _title ?? string.Empty; }
        }

        /// <summary>알림 본문.</summary>
        public string Body
        {
            get { return _body ?? string.Empty; }
        }

        /// <summary>data payload. 없으면 null.</summary>
        public IReadOnlyDictionary<string, string> Data
        {
            get { return _data; }
        }

        /// <summary>표시할 제목이나 본문이 있는지.</summary>
        public bool HasNotification
        {
            get { return !string.IsNullOrEmpty(_title) || !string.IsNullOrEmpty(_body); }
        }

        #endregion

        #region Constructors

        public PushMessage(string messageId, string from, string title, string body, IReadOnlyDictionary<string, string> data)
        {
            _messageId = messageId;
            _from = from;
            _title = title;
            _body = body;
            _data = data;
        }

        #endregion

        #region Public API

        /// <summary>data payload 에서 값을 읽습니다. 없으면 빈 문자열.</summary>
        public string GetData(string key)
        {
            return TryGetData(key, out string value) ? value : string.Empty;
        }

        /// <summary>data payload 에서 값을 읽습니다. 키가 없으면 false.</summary>
        public bool TryGetData(string key, out string value)
        {
            if (_data != null && !string.IsNullOrEmpty(key) && _data.TryGetValue(key, out value))
            {
                return true;
            }

            value = null;
            return false;
        }

        #endregion
    }
}
