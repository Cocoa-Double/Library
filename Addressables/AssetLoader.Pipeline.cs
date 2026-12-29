using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

using Object = UnityEngine.Object;

namespace Cocoa.Lib.Assets
{
    public partial class AssetLoader/*.Pipeline*/
    {
        #region Private Helpers - Acquire

        private static void ValidateKey(string key, string paramName)
        {
            if (string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("키가 비어 있습니다.", paramName);
            }
        }

        //== 항목을 얻고 참조를 1 늘립니다. 없으면 로드 중 상태로 새로 만듭니다.
        private AssetEntry AcquireEntry(AssetCacheKey key, out bool created)
        {
            if (_entryByKey.TryGetValue(key, out AssetEntry entry))
            {
                entry.RefCount++;
                created = false;
                return entry;
            }

            entry = new AssetEntry
            {
                Owner = this,
                Key = key,
                State = EntryState.Loading,
                RefCount = 1,
                Generation = _generation
            };
            _entryByKey.Add(key, entry);
            created = true;
            return entry;
        }

        //== LoadAsync 의 캐시 히트가 아닌 경로입니다. 로드 중인 항목을 기다리거나 새로 로드합니다.
        private async UniTask<T> LoadWaitingAsync<T>(string key, CancellationToken cancellationToken)
            where T : Object
        {
            AssetEntry entry = await AcquireLoadedAsync<T>(key, cancellationToken);
            return entry != null ? entry.Asset as T : null;
        }

        //== 단일 에셋을 로드해 참조를 잡은 항목을 돌려줍니다. 실패하면 참조 없이 null 입니다.
        private async UniTask<AssetEntry> AcquireLoadedAsync<T>(string key, CancellationToken cancellationToken)
            where T : Object
        {
            ValidateKey(key, nameof(key));
            cancellationToken.ThrowIfCancellationRequested();

            AssetEntry entry = AcquireEntry(AssetCacheKey.ForAsset<T>(key), out bool created);
            if (created)
            {
                //== 로드 자체에는 요청자의 토큰을 넘기지 않습니다. 첫 요청자가 취소해도 같은 키를 기다리는 다른 요청자는 계속 받아야 합니다.
                entry.LoadCompletion = new UniTaskCompletionSource();
                RunLoadAsync<T>(entry).Forget();
            }

            return await WaitEntryAsync(entry, cancellationToken) ? entry : null;
        }

        //== LoadMultipleAsync 용. 예외 대신 null 을 돌려줘 WhenAll 이 모든 작업을 끝까지 기다리게 합니다.
        private async UniTask<AssetEntry> AcquireLoadedOrNullAsync<T>(string key, CancellationToken cancellationToken)
            where T : Object
        {
            try
            {
                return await AcquireLoadedAsync<T>(key, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                //== 취소 여부는 LoadMultipleAsync 가 WhenAll 뒤에 한 번에 확인하고, 그때 성공한 항목까지 정리합니다.
                return null;
            }
            catch (Exception e)
            {
                Log.Error($"[AssetLoader] '{key}' 로드 요청이 실패했습니다: {e.Message}");
                return null;
            }
        }

        //== 로드 완료를 기다립니다. 성공해서 참조가 유효하면 true, 실패했거나 ReleaseAll 로 무효가 됐으면 false 입니다.
        private async UniTask<bool> WaitEntryAsync(AssetEntry entry, CancellationToken cancellationToken)
        {
            if (entry.State == EntryState.Loading)
            {
                try
                {
                    //== 취소되면 이 요청자만 빠지고 공유 로드는 계속됩니다.
                    await entry.LoadCompletion.Task.AttachExternalCancellation(cancellationToken);
                }
                catch
                {
                    //== 토큰이 다른 스레드에서 취소되면 이 catch 도 그 스레드에서 실행됩니다.
                    //== 캐시는 메인 스레드 전용이므로 메인 스레드로 돌아온 뒤 참조를 돌려주고, 예외도 메인 스레드에서 전달합니다.
                    await UniTask.SwitchToMainThread();
                    ReleaseEntry(entry);
                    throw;
                }
            }

            return entry.State == EntryState.Loaded && !entry.IsRemoved;
        }

        private async UniTask<(GameObject Instance, AssetEntry Entry)> InstantiateCoreAsync(
            string key,
            Transform parent,
            bool usePose,
            Vector3 position,
            Quaternion rotation,
            CancellationToken cancellationToken)
        {
            AssetEntry entry = await AcquireLoadedAsync<GameObject>(key, cancellationToken);
            if (entry == null)
            {
                return (null, null);
            }

            //== 로드는 끝났어도 그 사이 취소됐다면 인스턴스를 만들지 않습니다.
            if (cancellationToken.IsCancellationRequested)
            {
                ReleaseEntry(entry);
                throw new OperationCanceledException(cancellationToken);
            }

            //== 로드를 기다리는 동안 부모가 파괴됐으면 SetParent 에서 예외가 납니다. 참조 연산자가 아닌 Unity 의 == 로 파괴 여부를 봅니다.
            if (!ReferenceEquals(parent, null) && parent == null)
            {
                Log.Warning($"[AssetLoader] '{key}' 를 로드하는 동안 부모가 파괴되어 인스턴스를 만들지 않습니다.");
                ReleaseEntry(entry);
                return (null, null);
            }

            GameObject prefab = entry.Asset as GameObject;
            try
            {
                GameObject instance = usePose
                    ? Object.Instantiate(prefab, position, rotation, parent)
                    : Object.Instantiate(prefab, parent);
                return (instance, entry);
            }
            catch
            {
                ReleaseEntry(entry);
                throw;
            }
        }

        #endregion

        #region Private Helpers - Load

        private async UniTaskVoid RunLoadAsync<T>(AssetEntry entry) where T : Object
        {
            object result = null;
            Exception error = null;

            try
            {
                AsyncOperationHandle<T> handle = Addressables.LoadAssetAsync<T>(entry.Key.Address);
                entry.Handle = handle;
                result = await handle.ToUniTask();
            }
            catch (Exception e)
            {
                error = e;
            }

            try
            {
                CompleteLoad(entry, result, error);
            }
            finally
            {
                //== 상태를 정한 뒤에 알립니다. 기다리던 요청자는 깨어나자마자 State 를 읽습니다.
                entry.LoadCompletion.TrySetResult();
            }
        }

        private async UniTaskVoid RunLabelLoadAsync<T>(AssetEntry entry) where T : Object
        {
            object result = null;
            Exception error = null;

            try
            {
                AsyncOperationHandle<IList<T>> handle = Addressables.LoadAssetsAsync<T>((object)entry.Key.Address, null, true);
                entry.Handle = handle;
                IList<T> list = await handle.ToUniTask();

                //== 캐시와 공유하는 목록이라 읽기 전용으로 내보냅니다. Addressables 는 보통 List 를 돌려주므로 복사 없이 그대로 씁니다.
                if (list != null)
                {
                    result = list as IReadOnlyList<T> ?? new List<T>(list);
                }
            }
            catch (Exception e)
            {
                error = e;
            }

            try
            {
                CompleteLoad(entry, result, error);
            }
            finally
            {
                entry.LoadCompletion.TrySetResult();
            }
        }

        private void CompleteLoad(AssetEntry entry, object result, Exception error)
        {
            bool succeeded = error == null
                && result != null
                && entry.Handle.IsValid()
                && entry.Handle.Status == AsyncOperationStatus.Succeeded;

            if (!succeeded)
            {
                entry.State = EntryState.Failed;

                //== 상태는 핸들을 반납하기 전에 읽어야 합니다. 반납 후에는 핸들이 무효가 됩니다.
                Exception exception = error ?? new InvalidOperationException(
                    $"로드 실패: {entry.Key} (Status: {(entry.Handle.IsValid() ? entry.Handle.Status.ToString() : "Invalid")})");

                //== 실패한 핸들도 반납해야 합니다. 남겨 두면 의존 번들과 실패한 작업이 메모리에 남습니다.
                ReleaseHandle(entry);
                RemoveEntry(entry);

                //== 실패 로그는 여기서 한 번만 남깁니다. 상위 계층(ResourceHandler, AssetGroupManager, 브리지)은 같은 실패를 다시 기록하지 않습니다.
                Log.Error($"[AssetLoader] '{entry.Key}' 로드 실패: {exception.Message}");
                RaiseLoadFailed(entry.Key, exception);
                return;
            }

            entry.Asset = result;
            entry.LoadedAt = DateTime.UtcNow;
            entry.State = EntryState.Loaded;

            //== 로드 중에 ReleaseAll 이 불렸습니다. 캐시에서는 이미 빠졌으므로 핸들만 반납합니다.
            if (entry.IsRemoved)
            {
                ReleaseHandle(entry);
                return;
            }

            //== 로드 중에 모든 요청자가 취소하거나 Release 했습니다. 미뤄 둔 반납을 여기서 합니다.
            if (entry.RefCount <= 0)
            {
                RemoveEntry(entry);
                ReleaseHandle(entry);
                return;
            }

            RaiseLoaded(entry.Key, result);
        }

        #endregion
    }
}
