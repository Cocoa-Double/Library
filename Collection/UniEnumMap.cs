using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Collection
{
    /// <summary>
    /// 누락된 키에 대한 처리 정책.
    /// </summary>
    public enum MissingKeyPolicy
    {
        /// <summary>default(TValue)를 반환합니다 (가장 안전).</summary>
        ReturnDefault,
        /// <summary>지정된 fallback 값을 반환합니다.</summary>
        ReturnFallback,
        /// <summary>KeyNotFoundException을 발생시킵니다 (엄격 모드).</summary>
        Throw
    }

    /// <summary>
    /// enum 키 전용 맵. 누락된 키에 대한 처리 정책을 고를 수 있고, Inspector 와 JsonUtility 직렬화를 지원합니다.
    /// </summary>
    /// <remarks>
    /// 정의된 값이 0 이상이고 촘촘한 enum(Flags 제외)은 내부적으로 배열에 저장해 해시 없이 조회합니다.
    /// 그 밖의 enum, 그리고 배열 범위를 벗어난 값(정의되지 않은 값을 캐스팅한 경우 등)은 사전에 저장합니다.
    /// 배열에 저장된 항목은 enum 값 순서로 열거되고, 그 뒤에 사전에 저장된 항목이 이어집니다.
    /// </remarks>
    [Serializable]
    public class UniEnumMap<TEnum, TValue>
        : IEnumerable<KeyValuePair<TEnum, TValue>>,
          ISerializationCallbackReceiver
        where TEnum : struct, Enum
    {
        #region Fields

        //== 배열 경로를 쓸 수 없는 enum 의 저장소. 배열 경로를 쓰는 enum 에서는 범위 밖 값 전용이며 필요할 때 만든다.
        private Dictionary<TEnum, TValue> _entries;

        //== 배열 경로 저장소. EnumIndex 의 인덱스로 바로 접근한다.
        //== 첫 기록 때 만든다. 비어 있는 맵이나 배열 경로를 쓸 수 없는 enum 에서는 null 이며, 조회 경로는 null 을 "없음"으로 본다.
        private TValue[] _denseValues;
        private bool[] _denseHas;
        private int _denseCount;

        //== 열거 중 변경을 감지하기 위한 버전. 모든 변경에서 올린다.
        private int _version;

        //== 직렬화 백킹 (JsonUtility/Inspector round-trip). 정책(MissingPolicy/FallbackValue)은 직렬화하지 않음.
        //== 런타임에만 쓰는 인스턴스에 빈 리스트를 미리 만들지 않도록 OnBeforeSerialize 에서 필요할 때 만든다.
        [SerializeField] private List<UniPair<TEnum, TValue>> _serialized;

        #endregion

        #region Properties

        /// <summary>누락된 키에 대한 처리 정책. 기본값은 ReturnDefault.</summary>
        public MissingKeyPolicy MissingPolicy { get; set; } = MissingKeyPolicy.ReturnDefault;

        /// <summary>MissingPolicy가 ReturnFallback일 때 사용되는 값.</summary>
        public TValue FallbackValue { get; set; } = default;

        /// <summary>현재 매핑된 항목 수.</summary>
        public int Count
        {
            get { return _denseCount + (_entries != null ? _entries.Count : 0); }
        }

        /// <summary>이 enum 타입의 전체 멤버 수.</summary>
        public int TotalEnumCount
        {
            //== 매번 Enum.GetValues 로 배열을 만들지 않도록 한 번 만든 배열의 길이를 쓴다.
            get { return EnumIndex<TEnum>.Values.Length; }
        }

        /// <summary>모든 enum 멤버가 매핑되어 있는지 여부.</summary>
        public bool IsComplete
        {
            get { return Count == TotalEnumCount; }
        }

        #endregion

        #region Constructors

        /// <summary>비어 있는 사전을 생성합니다.</summary>
        public UniEnumMap()
        {
            EnsureStorage();
        }

        /// <summary>기존 사전으로부터 생성합니다.</summary>
        public UniEnumMap(IDictionary<TEnum, TValue> source)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }
            EnsureStorage();
            foreach (KeyValuePair<TEnum, TValue> pair in source)
            {
                SetCore(pair.Key, pair.Value);
            }
        }

        /// <summary>키-값 시퀀스로부터 생성합니다.</summary>
        public UniEnumMap(IEnumerable<KeyValuePair<TEnum, TValue>> source)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }
            EnsureStorage();
            foreach (var pair in source)
            {
                SetCore(pair.Key, pair.Value);
            }
        }

        #endregion

        #region Indexers

        /// <summary>
        /// 키로 값을 조회합니다. 키가 없으면 MissingPolicy에 따라 처리합니다.
        /// </summary>
        public TValue this[TEnum key]
        {
            get
            {
                if (TryGetValue(key, out var value))
                {
                    return value;
                }
                return HandleMissingKey(key);
            }
            set
            {
                SetCore(key, value);
            }
        }

        #endregion

        #region Accessors

        /// <summary>키가 매핑되어 있는지 확인합니다.</summary>
        public bool ContainsKey(TEnum key)
        {
            if (EnumIndex<TEnum>.TryGetIndex(key, out int index))
            {
                return _denseHas != null && _denseHas[index];
            }
            return _entries != null && _entries.ContainsKey(key);
        }

        /// <summary>키-값을 안전하게 조회합니다.</summary>
        public bool TryGetValue(TEnum key, out TValue value)
        {
            if (EnumIndex<TEnum>.TryGetIndex(key, out int index))
            {
                if (_denseHas != null && _denseHas[index])
                {
                    value = _denseValues[index];
                    return true;
                }
                value = default;
                return false;
            }
            if (_entries != null)
            {
                return _entries.TryGetValue(key, out value);
            }
            value = default;
            return false;
        }

        /// <summary>키가 없으면 fallback 값을 반환합니다.</summary>
        public TValue GetOrDefault(TEnum key, TValue fallback = default)
        {
            if (TryGetValue(key, out var value))
            {
                return value;
            }
            return fallback;
        }

        #endregion

        #region Mutators

        /// <summary>키-값을 추가하거나 기존 값을 덮어씁니다.</summary>
        public void Set(TEnum key, TValue value)
        {
            SetCore(key, value);
        }

        /// <summary>키가 없을 때만 추가합니다.</summary>
        public bool TryAdd(TEnum key, TValue value)
        {
            if (EnumIndex<TEnum>.TryGetIndex(key, out int index))
            {
                EnsureDenseArrays();
                if (_denseHas[index])
                {
                    return false;
                }
                _denseValues[index] = value;
                _denseHas[index] = true;
                _denseCount++;
                _version++;
                return true;
            }

            if (_entries == null)
            {
                _entries = new Dictionary<TEnum, TValue>();
            }
            if (_entries.TryAdd(key, value))
            {
                _version++;
                return true;
            }
            return false;
        }

        /// <summary>키를 제거합니다.</summary>
        public bool Remove(TEnum key)
        {
            if (EnumIndex<TEnum>.TryGetIndex(key, out int index))
            {
                if (_denseHas == null || !_denseHas[index])
                {
                    return false;
                }
                //== 참조 타입 값을 붙잡고 있지 않도록 비운다.
                _denseValues[index] = default;
                _denseHas[index] = false;
                _denseCount--;
                _version++;
                return true;
            }

            if (_entries != null && _entries.Remove(key))
            {
                _version++;
                return true;
            }
            return false;
        }

        /// <summary>모든 매핑을 제거합니다.</summary>
        public void Clear()
        {
            //== Dictionary.Clear 와 같이 비어 있으면 아무것도 바꾸지 않는다(열거 중 버전도 그대로).
            if (Count == 0)
            {
                return;
            }
            if (_denseValues != null)
            {
                Array.Clear(_denseValues, 0, _denseValues.Length);
                Array.Clear(_denseHas, 0, _denseHas.Length);
            }
            _denseCount = 0;
            _entries?.Clear();
            _version++;
        }

        #endregion

        #region Enum Completeness

        /// <summary>아직 매핑되지 않은 enum 멤버들을 반환합니다.</summary>
        public IEnumerable<TEnum> GetMissingKeys()
        {
            //== 비제네릭 Array 를 foreach 하면 요소마다 박싱되므로 캐시된 타입 배열을 인덱스로 순회한다.
            TEnum[] values = EnumIndex<TEnum>.Values;
            for (int i = 0; i < values.Length; i++)
            {
                if (!ContainsKey(values[i]))
                {
                    yield return values[i];
                }
            }
        }

        /// <summary>누락된 키들을 동일한 값으로 채웁니다.</summary>
        public void FillMissing(TValue fallbackValue)
        {
            TEnum[] values = EnumIndex<TEnum>.Values;
            for (int i = 0; i < values.Length; i++)
            {
                if (!ContainsKey(values[i]))
                {
                    SetCore(values[i], fallbackValue);
                }
            }
        }

        /// <summary>누락된 키들을 팩토리 함수로 채웁니다.</summary>
        public void FillMissing(Func<TEnum, TValue> factory)
        {
            if (factory == null)
            {
                throw new ArgumentNullException(nameof(factory));
            }
            TEnum[] values = EnumIndex<TEnum>.Values;
            for (int i = 0; i < values.Length; i++)
            {
                TEnum value = values[i];
                if (!ContainsKey(value))
                {
                    SetCore(value, factory(value));
                }
            }
        }

        #endregion

        #region Enumeration

        /// <summary>
        /// 구조체 열거자를 반환합니다. foreach 에서 박싱 없이 순회합니다.
        /// 인터페이스(IEnumerable&lt;KeyValuePair&gt;)로 받아 순회하면 박싱됩니다.
        /// </summary>
        public Enumerator GetEnumerator()
        {
            return new Enumerator(this);
        }

        IEnumerator<KeyValuePair<TEnum, TValue>> IEnumerable<KeyValuePair<TEnum, TValue>>.GetEnumerator()
        {
            return new Enumerator(this);
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return new Enumerator(this);
        }

        /// <summary>
        /// UniEnumMap 의 구조체 열거자. 배열에 저장된 항목을 enum 값 순서로 먼저 돌고, 사전에 저장된 항목을 이어서 돕니다.
        /// 열거 중에 맵이 바뀌면 InvalidOperationException 을 던집니다.
        /// </summary>
        public struct Enumerator : IEnumerator<KeyValuePair<TEnum, TValue>>
        {
            private readonly UniEnumMap<TEnum, TValue> _map;
            private readonly int _version;
            private int _denseIndex;
            private bool _inOverflow;
            private bool _hasOverflow;
            private Dictionary<TEnum, TValue>.Enumerator _overflow;
            private KeyValuePair<TEnum, TValue> _current;

            internal Enumerator(UniEnumMap<TEnum, TValue> map)
            {
                _map = map;
                _version = map._version;
                _denseIndex = -1;
                _inOverflow = false;
                _hasOverflow = false;
                _overflow = default;
                _current = default;
            }

            public KeyValuePair<TEnum, TValue> Current
            {
                get { return _current; }
            }

            object IEnumerator.Current
            {
                get { return _current; }
            }

            public bool MoveNext()
            {
                if (_version != _map._version)
                {
                    throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
                }

                if (!_inOverflow)
                {
                    bool[] has = _map._denseHas;
                    if (has != null)
                    {
                        while (_denseIndex + 1 < has.Length)
                        {
                            _denseIndex++;
                            if (has[_denseIndex])
                            {
                                _current = new KeyValuePair<TEnum, TValue>(
                                    EnumIndex<TEnum>.FromIndex(_denseIndex),
                                    _map._denseValues[_denseIndex]);
                                return true;
                            }
                        }
                    }

                    _inOverflow = true;
                    if (_map._entries != null)
                    {
                        _overflow = _map._entries.GetEnumerator();
                        _hasOverflow = true;
                    }
                }

                if (_hasOverflow && _overflow.MoveNext())
                {
                    _current = _overflow.Current;
                    return true;
                }

                _current = default;
                return false;
            }

            public void Reset()
            {
                if (_version != _map._version)
                {
                    throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
                }

                _denseIndex = -1;
                _inOverflow = false;
                _hasOverflow = false;
                _overflow = default;
                _current = default;
            }

            public void Dispose()
            {
            }
        }

        #endregion

        #region Static Factory Methods

        /// <summary>
        /// 구분자로 나뉜 문자열로부터 사전을 구축합니다.
        /// enum 멤버 순서대로 값이 매핑됩니다.
        /// 데이터가 부족하면 가능한 만큼만 매핑하고 나머지는 누락 상태로 둡니다.
        /// 데이터가 더 많으면 남는 부분은 무시됩니다.
        /// </summary>
        public static UniEnumMap<TEnum, TValue> FromDelimitedString(
            string source,
            Func<string, TValue> parser,
            char delimiter = '^',
            Action<TEnum, string, Exception> onParseError = null)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }
            if (parser == null)
            {
                throw new ArgumentNullException(nameof(parser));
            }
            string[] parts = source.Split(delimiter);
            return FromOrderedValues(parts, parser, onParseError);
        }

        /// <summary>
        /// 기본 타입(int, float, double, long, bool, string, enum)에 대해 파서를 자동 적용합니다.
        /// </summary>
        public static UniEnumMap<TEnum, TValue> FromDelimitedString(
            string source,
            char delimiter = '^',
            Action<TEnum, string, Exception> onParseError = null)
        {
            return FromDelimitedString(source, GetDefaultParser(), delimiter, onParseError);
        }

        /// <summary>
        /// 순서대로 정렬된 값 배열로부터 사전을 구축합니다.
        /// enum 멤버 순서대로 매핑되며, 길이가 달라도 깨지지 않습니다.
        /// </summary>
        public static UniEnumMap<TEnum, TValue> FromOrderedValues(
            IList<string> rawValues,
            Func<string, TValue> parser,
            Action<TEnum, string, Exception> onParseError = null)
        {
            if (rawValues == null)
            {
                throw new ArgumentNullException(nameof(rawValues));
            }
            if (parser == null)
            {
                throw new ArgumentNullException(nameof(parser));
            }

            var result = new UniEnumMap<TEnum, TValue>();
            //== 읽기만 하므로 캐시된 배열을 그대로 쓴다.
            TEnum[] enumValues = EnumIndex<TEnum>.Values;

            //== 매칭 가능한 만큼만 처리 — 둘 중 짧은 쪽 기준
            int matchCount = Math.Min(enumValues.Length, rawValues.Count);

            for (int i = 0; i < matchCount; i++)
            {
                TEnum key = enumValues[i];
                string raw = rawValues[i];

                try
                {
                    TValue value = parser(raw);
                    result.Set(key, value);
                }
                catch (Exception ex)
                {
                    onParseError?.Invoke(key, raw, ex);
                    //== 해당 enum 키는 누락 상태로 남음
                }
            }

            return result;
        }

        /// <summary>
        /// 키-값 쌍 컬렉션으로부터 사전을 구축합니다.
        /// 알 수 없는 키(현재 enum에 정의되지 않은 키)는 무시됩니다.
        /// </summary>
        public static UniEnumMap<TEnum, TValue> FromKeyValuePairs(
            IEnumerable<KeyValuePair<string, string>> pairs,
            Func<string, TValue> parser,
            Action<TEnum, string, Exception> onParseError = null)
        {
            if (pairs == null)
            {
                throw new ArgumentNullException(nameof(pairs));
            }
            if (parser == null)
            {
                throw new ArgumentNullException(nameof(parser));
            }

            var result = new UniEnumMap<TEnum, TValue>();

            foreach (var pair in pairs)
            {
                if (!Enum.TryParse<TEnum>(pair.Key, out var enumKey))
                {
                    //== 알 수 없는 enum 키 — 라이브에서 enum 멤버가 제거된 경우 등
                    continue;
                }

                try
                {
                    TValue value = parser(pair.Value);
                    result.Set(enumKey, value);
                }
                catch (Exception ex)
                {
                    onParseError?.Invoke(enumKey, pair.Value, ex);
                }
            }

            return result;
        }

        /// <summary>
        /// TValue 타입에 맞는 기본 파서를 반환합니다.
        /// 지원 타입: enum, string, int, long, float, double, bool.
        /// </summary>
        public static Func<string, TValue> GetDefaultParser()
        {
            Type type = typeof(TValue);

            if (type.IsEnum)
            {
                return s => (TValue)Enum.Parse(type, s, ignoreCase: true);
            }
            if (type == typeof(string))
            {
                return s => (TValue)(object)s;
            }
            if (type == typeof(int))
            {
                return s => (TValue)(object)int.Parse(s, CultureInfo.InvariantCulture);
            }
            if (type == typeof(long))
            {
                return s => (TValue)(object)long.Parse(s, CultureInfo.InvariantCulture);
            }
            if (type == typeof(float))
            {
                return s => (TValue)(object)float.Parse(s, CultureInfo.InvariantCulture);
            }
            if (type == typeof(double))
            {
                return s => (TValue)(object)double.Parse(s, CultureInfo.InvariantCulture);
            }
            if (type == typeof(bool))
            {
                return s => (TValue)(object)bool.Parse(s);
            }

            throw new InvalidOperationException(
                $"No default parser available for type '{type.Name}'. " +
                $"Please provide a custom parser via FromDelimitedString(source, parser, ...).");
        }

        #endregion

        #region Serialization Callbacks

        /// <summary>
        /// 직렬화 직전 호출. 매핑을 직렬화 백킹 리스트로 복사합니다.
        /// 백킹 리스트에 이미 있는 UniPair 인스턴스는 값만 덮어써 재사용하고, 모자랄 때만 새로 만듭니다.
        /// </summary>
        public void OnBeforeSerialize()
        {
            if (_serialized == null)
            {
                _serialized = new List<UniPair<TEnum, TValue>>();
            }
            int count = Count;
            if (_serialized.Capacity < count)
            {
                _serialized.Capacity = count;
            }
            int index = 0;
            foreach (KeyValuePair<TEnum, TValue> kvp in this)
            {
                UniPairListUtility.Write(_serialized, index, kvp.Key, kvp.Value);
                index++;
            }
            UniPairListUtility.TrimTo(_serialized, index);
        }

        /// <summary>
        /// 역직렬화 직후 호출. 백킹 리스트로부터 매핑을 재구성합니다.
        /// JsonUtility 는 생성자를 호출하지 않으므로 저장소가 없을 수 있어 방어적으로 생성합니다.
        /// </summary>
        public void OnAfterDeserialize()
        {
            EnsureStorage();
            Clear();
            if (_serialized == null)
            {
                return;
            }
            for (int i = 0; i < _serialized.Count; i++)
            {
                var pair = _serialized[i];
                if (pair == null)
                {
                    continue;
                }
                //== 인덱서와 같은 의미: 중복 키는 마지막 값 우선
                SetCore(pair.key, pair.value);
            }
        }

        #endregion

        #region Private Helpers

        //== 저장소를 준비한다. 생성자와 역직렬화(생성자가 호출되지 않는 경로 포함)에서 부른다.
        //== 배열 경로를 쓰는 enum 은 배열을 첫 기록 때 EnsureDenseArrays 로 만들므로 여기서는 사전만 준비한다.
        private void EnsureStorage()
        {
            if (EnumIndex<TEnum>.DenseLength > 0)
            {
                return;
            }

            if (_entries == null)
            {
                _entries = new Dictionary<TEnum, TValue>();
            }
        }

        //== 배열 경로 저장소를 처음 기록할 때 만든다. TryGetIndex 가 true 를 돌려준 뒤에만 부른다.
        private void EnsureDenseArrays()
        {
            if (_denseValues == null)
            {
                int denseLength = EnumIndex<TEnum>.DenseLength;
                _denseValues = new TValue[denseLength];
                _denseHas = new bool[denseLength];
                _denseCount = 0;
            }
        }

        //== 추가하거나 덮어쓴다(인덱서 set 과 같은 의미).
        private void SetCore(TEnum key, TValue value)
        {
            if (EnumIndex<TEnum>.TryGetIndex(key, out int index))
            {
                EnsureDenseArrays();
                _denseValues[index] = value;
                if (!_denseHas[index])
                {
                    _denseHas[index] = true;
                    _denseCount++;
                }
                _version++;
                return;
            }

            if (_entries == null)
            {
                _entries = new Dictionary<TEnum, TValue>();
            }
            _entries[key] = value;
            _version++;
        }

        private TValue HandleMissingKey(TEnum key)
        {
            switch (MissingPolicy)
            {
                case MissingKeyPolicy.ReturnDefault:
                    {
                        return default;
                    }
                case MissingKeyPolicy.ReturnFallback:
                    {
                        return FallbackValue;
                    }
                case MissingKeyPolicy.Throw:
                    {
                        throw new KeyNotFoundException(
                            $"Enum key '{key}' is not mapped in UniEnumMap<{typeof(TEnum).Name}, {typeof(TValue).Name}>.");
                    }
                default:
                    {
                        return default;
                    }
            }
        }

        #endregion
    }
}