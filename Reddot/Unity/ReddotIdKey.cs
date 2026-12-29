namespace Cocoa.Lib.Reddot
{
    //== ReddotBadge·ReddotAction 이 함께 쓰는 실행 중 ID 상태와 키 만들기. 직렬화하지 않습니다(프리팹의 _key/_useId 필드는 각 컴포넌트에 그대로 둡니다).
    //== 정수 ID 는 박싱하지 않고 따로 들고, 같은 (키, ID) 로 다시 만들면 마지막에 만든 키 문자열을 그대로 돌려줍니다(스크롤 재사용 칸, 클릭마다 실행).
    internal struct ReddotIdKey
    {
        private object _id;
        private long _numericId;
        private bool _hasNumericId;

        //== 마지막으로 만든 키와 그 기본 키. 정수와 문자열 ID 만 캐시합니다(다른 객체는 ToString 이 바뀔 수 있어 매번 만듭니다).
        private string _resolvedBase;
        private string _resolvedKey;

        //== ID 를 정합니다. 바뀌었으면 true. 박싱된 int/long 은 정수 경로로 옮겨, 같은 정수가 다시 오면 바뀌지 않은 것으로 봅니다.
        public bool SetId(object id)
        {
            if (id is int intId)
            {
                return SetId((long)intId);
            }

            if (id is long longId)
            {
                return SetId(longId);
            }

            if (!_hasNumericId && Equals(_id, id))
            {
                return false;
            }

            _hasNumericId = false;
            _numericId = 0L;
            _id = id;
            _resolvedKey = null;
            return true;
        }

        public bool SetId(long id)
        {
            if (_hasNumericId && _numericId == id)
            {
                return false;
            }

            _hasNumericId = true;
            _numericId = id;
            _id = null;
            _resolvedKey = null;
            return true;
        }

        //== 빈 키면 null, useId 가 아니면 key 그대로, ID 가 없으면 null, 있으면 "key#id" 입니다.
        public string Resolve(string key, bool useId)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

            if (!useId)
            {
                return key;
            }

            if (!_hasNumericId && _id == null)
            {
                return null;
            }

            if (_resolvedKey != null && string.Equals(_resolvedBase, key, System.StringComparison.Ordinal))
            {
                return _resolvedKey;
            }

            string resolved = _hasNumericId ? ReddotManager.Key(key, _numericId) : ReddotManager.Key(key, _id);
            if (_hasNumericId || _id is string)
            {
                _resolvedBase = key;
                _resolvedKey = resolved;
            }

            return resolved;
        }
    }
}
