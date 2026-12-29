using System;
using UnityEngine.AddressableAssets;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

using Object = UnityEngine.Object;

namespace Cocoa.Lib.Assets
{
    public partial class AssetLoader/*.Release*/
    {
        #region Public API - Release

        /// <summary>
        /// 참조를 1 줄입니다. 0 이 되면 핸들을 반납하고 캐시에서 뺍니다.
        /// </summary>
        /// <returns>캐시에 있어 참조를 줄였으면 true. 없는 키면 false 입니다.</returns>
        public bool Release<T>(string key) where T : Object
        {
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            return Release(AssetCacheKey.ForAsset<T>(key));
        }

        /// <summary>라벨 단위 참조를 1 줄입니다.</summary>
        public bool ReleaseByLabel<T>(string label) where T : Object
        {
            if (string.IsNullOrEmpty(label))
            {
                return false;
            }

            return Release(AssetCacheKey.ForLabel<T>(label));
        }

        /// <summary>
        /// 캐시 키로 참조를 1 줄입니다. 타입을 컴파일 타임에 모르는 쪽에서 씁니다.
        /// </summary>
        public bool Release(AssetCacheKey key)
        {
            if (key.IsEmpty)
            {
                return false;
            }

            if (!_entryByKey.TryGetValue(key, out AssetEntry entry))
            {
                //== 대부분 Release 를 두 번 부른 경우입니다. 그대로 두면 다른 곳이 들고 있는 참조를 줄이게 되므로 알립니다.
                Log.Warning($"[AssetLoader] 캐시에 없는 '{key}' 를 해제하려 했습니다. Release 가 중복 호출됐는지 확인하세요.");
                return false;
            }

            return ReleaseEntry(entry);
        }

        /// <summary>
        /// 세대를 확인하고 참조를 1 줄입니다. generation 이 현재 <see cref="Generation"/> 과 다르면 그 참조는 ReleaseAll 로 이미 정리된 것이므로 아무것도 하지 않습니다.
        /// </summary>
        /// <param name="key">캐시 키.</param>
        /// <param name="generation">참조를 받았을 때의 Generation.</param>
        /// <returns>참조를 줄였으면 true. 세대가 다르거나 캐시에 없으면 false 입니다.</returns>
        public bool Release(AssetCacheKey key, int generation)
        {
            if (generation != _generation)
            {
                return false;
            }

            return Release(key);
        }

        /// <summary>
        /// 참조 카운트를 무시하고 캐시된 모든 핸들을 반납한 뒤 <see cref="Generation"/> 을 1 올립니다. 씬 전환이나 종료 때 일괄 정리용입니다.
        /// </summary>
        /// <remarks>
        /// 로드 중인 항목은 완료되는 즉시 반납되며, 그 로드를 기다리던 요청자는 null 을 받습니다.
        /// 이후 세대 없이 들어오는 Release 는 같은 키로 새로 로드된 항목이 있으면 그 참조를 줄입니다. 이를 막으려면 Release(AssetCacheKey, int) 를 쓰세요.
        /// </remarks>
        public void ReleaseAll()
        {
            _generation++;

            //== 지역 배열로 옮긴 뒤 딕셔너리를 비웁니다. AssetReleased 구독자가 다시 로드하거나 ReleaseAll 을 불러도 순회가 깨지지 않습니다.
            AssetEntry[] entries = new AssetEntry[_entryByKey.Count];
            _entryByKey.Values.CopyTo(entries, 0);
            _entryByKey.Clear();

            for (int i = 0; i < entries.Length; i++)
            {
                AssetEntry entry = entries[i];
                entry.IsRemoved = true;
                entry.RefCount = 0;

                //== 로드 중인 핸들은 완료 처리에서 반납합니다.
                if (entry.State == EntryState.Loaded)
                {
                    ReleaseHandle(entry);
                }
            }

            //== 핸들 반납을 모두 끝낸 뒤 이벤트를 발생시켜, 구독자가 다시 로드해도 정리 중인 상태와 섞이지 않게 합니다.
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].State == EntryState.Loaded)
                {
                    RaiseReleased(entries[i].Key);
                }
            }
        }

        #endregion

        #region Private Helpers - Release

        //== owner 파괴 토큰의 콜백. 파괴 토큰은 보통 메인 스레드에서 취소되지만, 아니라면 메인 스레드로 넘겨서 해제합니다.
        private static void ReleaseEntryOnCancel(object state)
        {
            AssetEntry entry = (AssetEntry)state;
            if (PlayerLoopHelper.IsMainThread)
            {
                entry.Owner.ReleaseEntry(entry);
                return;
            }

            UniTask.Post(() => entry.Owner.ReleaseEntry(entry));
        }

        private bool ReleaseEntry(AssetEntry entry)
        {
            if (entry == null || entry.IsRemoved)
            {
                return false;
            }

            if (entry.RefCount <= 0)
            {
                Log.Warning($"[AssetLoader] '{entry.Key}' 의 참조가 이미 0 입니다. Release 가 중복 호출됐는지 확인하세요.");
                return false;
            }

            entry.RefCount--;
            if (entry.RefCount > 0)
            {
                return true;
            }

            //== 로드 중인 핸들은 바로 반납하지 않고 완료 처리에 맡깁니다. 그 사이 같은 키가 다시 요청되면 이 항목을 그대로 다시 씁니다.
            if (entry.State == EntryState.Loading)
            {
                return true;
            }

            RemoveEntry(entry);
            ReleaseHandle(entry);
            RaiseReleased(entry.Key);
            return true;
        }

        private void RemoveEntry(AssetEntry entry)
        {
            if (entry.IsRemoved)
            {
                return;
            }

            entry.IsRemoved = true;

            //== 같은 키로 다른 항목이 들어와 있을 수 있으므로 자신일 때만 뺍니다.
            if (_entryByKey.TryGetValue(entry.Key, out AssetEntry current) && current == entry)
            {
                _entryByKey.Remove(entry.Key);
            }
        }

        private static void ReleaseHandle(AssetEntry entry)
        {
            if (entry.IsHandleReleased)
            {
                return;
            }

            entry.IsHandleReleased = true;
            entry.Asset = null;

            if (!entry.Handle.IsValid())
            {
                return;
            }

            try
            {
                Addressables.Release(entry.Handle);
            }
            catch (Exception e)
            {
                Log.Error($"[AssetLoader] '{entry.Key}' 핸들 반납 실패: {e.Message}");
            }
        }

        #endregion
    }
}
