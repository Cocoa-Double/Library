using System.Collections.Generic;

namespace Cocoa.Lib.Assets
{
    /// <summary>브리지 로더가 기억하는 참조 하나. 로드한 키(또는 라벨), 그 참조로 등록한 데이터, 참조를 받았을 때의 AssetLoader 세대입니다.</summary>
    internal readonly struct AssetBridgeRecord<TData>
    {
        public readonly string Key;
        public readonly TData Data;
        public readonly int Generation;

        public AssetBridgeRecord(string key, TData data, int generation)
        {
            Key = key;
            Data = data;
            Generation = generation;
        }
    }

    /// <summary>
    /// AssetLoader 로 로드한 에셋을 다른 시스템에 등록하는 브리지(FactoryLoader, AddressableSoundLoader)의 장부입니다.
    /// 브리지가 직접 로드한 키와 라벨, 로드 중인 키와 라벨, 브리지 자체의 ReleaseAll 세대를 함께 관리합니다.
    /// </summary>
    /// <remarks>
    /// 중복 로드는 거부하므로 키마다 기록은 하나이고 횟수는 세지 않습니다. 로드 중 표시는 완료 전에 같은 요청이 또 와서 둘 다 중복 검사를 통과해 참조가 새는 것을 막습니다.
    /// <see cref="Epoch"/> 는 <see cref="DrainAll"/> 마다 1 오릅니다. 로드 시작 때 값을 기억했다가 <see cref="IsStale"/> 로 비교해, 브리지를 비운 뒤에 끝난 로드를 등록하지 않습니다.
    /// 로그는 남기지 않습니다. 경고 문구는 브리지마다 다르므로 호출한 쪽이 남깁니다. 메인 스레드에서만 씁니다.
    /// </remarks>
    internal sealed class AssetBridgeLedger<TKeyData, TLabelData>
    {
        #region Fields

        private readonly Dictionary<string, AssetBridgeRecord<TKeyData>> _recordByKey = new Dictionary<string, AssetBridgeRecord<TKeyData>>();
        private readonly Dictionary<string, AssetBridgeRecord<TLabelData>> _recordByLabel = new Dictionary<string, AssetBridgeRecord<TLabelData>>();
        private readonly HashSet<string> _pendingKeys = new HashSet<string>();
        private readonly HashSet<string> _pendingLabels = new HashSet<string>();
        private int _epoch;

        #endregion

        #region Properties

        public int KeyCount
        {
            get { return _recordByKey.Count; }
        }

        public int LabelCount
        {
            get { return _recordByLabel.Count; }
        }

        /// <summary>브리지의 ReleaseAll(<see cref="DrainAll"/>) 횟수. AssetLoader 의 세대와는 별개입니다.</summary>
        public int Epoch
        {
            get { return _epoch; }
        }

        #endregion

        #region Public API - Pending

        /// <summary>로드 시작 때 기억한 epoch 이후 DrainAll 이 불렸는지.</summary>
        public bool IsStale(int epoch)
        {
            return epoch != _epoch;
        }

        /// <summary>이미 로드했거나 로드 중인 키인지.</summary>
        public bool IsKeyBusy(string key)
        {
            return _recordByKey.ContainsKey(key) || _pendingKeys.Contains(key);
        }

        /// <summary>이미 로드했거나 로드 중인 라벨인지.</summary>
        public bool IsLabelBusy(string label)
        {
            return _recordByLabel.ContainsKey(label) || _pendingLabels.Contains(label);
        }

        public void BeginKey(string key)
        {
            _pendingKeys.Add(key);
        }

        public void EndKey(string key)
        {
            _pendingKeys.Remove(key);
        }

        public void BeginKeys(List<string> keys)
        {
            _pendingKeys.UnionWith(keys);
        }

        public void EndKeys(List<string> keys)
        {
            _pendingKeys.ExceptWith(keys);
        }

        public void BeginLabel(string label)
        {
            _pendingLabels.Add(label);
        }

        public void EndLabel(string label)
        {
            _pendingLabels.Remove(label);
        }

        #endregion

        #region Public API - Records

        public void AddKey(string key, TKeyData data, int generation)
        {
            _recordByKey.Add(key, new AssetBridgeRecord<TKeyData>(key, data, generation));
        }

        public void AddLabel(string label, TLabelData data, int generation)
        {
            _recordByLabel.Add(label, new AssetBridgeRecord<TLabelData>(label, data, generation));
        }

        /// <summary>기록을 꺼내 지웁니다. 비었거나 없는 키면 false.</summary>
        public bool TryRemoveKey(string key, out AssetBridgeRecord<TKeyData> record)
        {
            if (string.IsNullOrEmpty(key))
            {
                record = default;
                return false;
            }

            return _recordByKey.Remove(key, out record);
        }

        /// <summary>기록을 꺼내 지웁니다. 비었거나 없는 라벨이면 false.</summary>
        public bool TryRemoveLabel(string label, out AssetBridgeRecord<TLabelData> record)
        {
            if (string.IsNullOrEmpty(label))
            {
                record = default;
                return false;
            }

            return _recordByLabel.Remove(label, out record);
        }

        public bool HasKey(string key)
        {
            return !string.IsNullOrEmpty(key) && _recordByKey.ContainsKey(key);
        }

        public bool HasLabel(string label)
        {
            return !string.IsNullOrEmpty(label) && _recordByLabel.ContainsKey(label);
        }

        /// <summary>기록된 키를 result 에 채웁니다. 기존 내용은 지웁니다.</summary>
        public int CopyKeys(List<string> result)
        {
            result.Clear();
            result.AddRange(_recordByKey.Keys);
            return result.Count;
        }

        /// <summary>기록된 라벨을 result 에 채웁니다. 기존 내용은 지웁니다.</summary>
        public int CopyLabels(List<string> result)
        {
            result.Clear();
            result.AddRange(_recordByLabel.Keys);
            return result.Count;
        }

        /// <summary>
        /// Epoch 를 올리고 모든 기록을 복사본으로 꺼낸 뒤 비웁니다. 로드 중 표시는 그 로드가 끝날 때 스스로 지우므로 건드리지 않습니다.
        /// 원본을 먼저 비우므로, 꺼낸 기록을 해제하는 도중 구독자가 같은 브리지로 다시 로드해도 순회가 깨지지 않습니다.
        /// </summary>
        public void DrainAll(out AssetBridgeRecord<TKeyData>[] keys, out AssetBridgeRecord<TLabelData>[] labels)
        {
            _epoch++;
            keys = Drain(_recordByKey);
            labels = Drain(_recordByLabel);
        }

        #endregion

        #region Private Helpers

        private static AssetBridgeRecord<TData>[] Drain<TData>(Dictionary<string, AssetBridgeRecord<TData>> source)
        {
            AssetBridgeRecord<TData>[] copy = new AssetBridgeRecord<TData>[source.Count];
            source.Values.CopyTo(copy, 0);
            source.Clear();
            return copy;
        }

        #endregion
    }
}
