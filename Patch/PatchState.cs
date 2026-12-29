using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    /// <summary>마지막으로 받아들인 매니페스트의 요약입니다(state.json).</summary>
    [Serializable]
    public sealed class PatchStateData
    {
        /// <summary>채널별 마지막 sequence.</summary>
        public List<PatchChannelSequence> sequences = new List<PatchChannelSequence>();

        /// <summary>이전 형식의 킬 스위치(채널 구분 없음). 지금은 채널별 값(PatchChannelSequence.killSwitch)을 쓰고, 채널 값이 없는 이전 state 를 읽을 때만 씁니다.</summary>
        public PatchKillSwitchData killSwitch = new PatchKillSwitchData();

        /// <summary>받아들인 시각(UTC).</summary>
        public string acceptedAt;

        /// <summary>
        /// 종류별 슬롯 하한: 그 종류의 슬롯을 마지막으로 올렸거나(Commit) 다시 찍은(Restamp) 매니페스트의 sequence. 부팅 재검증은 이보다 옛 슬롯을 거부합니다.
        /// 확인(Check)만 하고 적용하지 못한 경우(앱 종료, 다운로드 실패)에는 올리지 않아 기존 슬롯이 계속 쓰입니다.
        /// </summary>
        public List<PatchKindSequence> slotFloors = new List<PatchKindSequence>();
    }

    /// <summary>종류 하나의 슬롯 하한.</summary>
    [Serializable]
    public sealed class PatchKindSequence
    {
        public string kind;
        public long sequence = -1;
    }

    /// <summary>채널 하나의 마지막 sequence.</summary>
    [Serializable]
    public sealed class PatchChannelSequence
    {
        public string channel;
        public long sequence = -1;

        /// <summary>
        /// 그 sequence 로 받아들인 매니페스트 바이트의 SHA-256. 같은 sequence 를 다시 받을 때 바이트가 같은지 봅니다(채널마다 따로).
        /// 비어 있으면(옛 state, 사본 소실) 비교할 수 없어 같은 sequence 를 받아들입니다 — 로컬 파일 변조는 범위 밖입니다.
        /// </summary>
        public string manifestSha256;

        /// <summary>이 채널에서 마지막으로 받아들인 매니페스트의 킬 스위치. 채널을 오가도 부팅 때는 부팅 채널의 값만 씁니다.</summary>
        public PatchKillSwitchData killSwitch = new PatchKillSwitchData();

        /// <summary>killSwitch 를 기록했는지(이전 형식 state 와 구분, JsonUtility 는 빠진 필드도 빈 객체로 채움).</summary>
        public bool hasKillSwitch;
    }

    /// <summary>
    /// sequence 와 킬 스위치를 디스크에 남기는 저장소입니다. 앱을 다시 켜도 옛 매니페스트를 받지 않고, 오프라인으로 켜도 마지막 킬 스위치가 그대로 걸립니다.
    /// </summary>
    /// <remarks>
    /// 파일이 깨졌거나 없으면 빈 상태(sequence -1)로 시작합니다. 사용자가 앱 데이터를 지우면 sequence 도 사라지므로, 그때는 만료 시각이 옛 매니페스트를 막는 마지막 장치입니다.
    /// </remarks>
    public sealed class PatchStateStore
    {
        #region Constants

        public const string FileName = "state.json";

        /// <summary>
        /// 마지막으로 받아들인 매니페스트 원본과 서명을 한 파일로 묶은 것(PatchFiles.Pack)의 이름 앞부분. 채널마다 latest-{채널}.pack 으로 따로 둡니다
        /// (채널 이름이 파일 이름으로 쓸 수 없는 글자면 latest.pack). 부팅 때 그 채널의 킬 스위치·인라인 원격 설정을 서명으로 다시 확인해 만듭니다.
        /// 채널을 바꿔 확인했다가 돌아와도 원래 채널의 사본이 남습니다.
        /// </summary>
        public const string LatestPackFileName = "latest.pack";
        public const string LatestPackPrefix = "latest-";

        #endregion

        #region Fields

        private readonly string _root;
        private readonly string _path;
        private PatchStateData _data;

        #endregion

        #region Constructors

        public PatchStateStore(string root)
        {
            _root = root;
            _path = Path.Combine(root, FileName);
        }

        #endregion

        #region Public API

        /// <summary>지금 상태. 처음 읽을 때 디스크에서 읽습니다.</summary>
        public PatchStateData Data
        {
            get
            {
                if (_data == null)
                {
                    byte[] bytes = AtomicFile.ReadAllBytesOrNull(_path);
                    _data = bytes != null ? PatchManifestValidator.TryParse<PatchStateData>(PatchManifestValidator.DecodeUtf8(bytes)) : null;
                    _data = _data ?? new PatchStateData();
                    _data.sequences = _data.sequences ?? new List<PatchChannelSequence>();
                    _data.killSwitch = _data.killSwitch ?? new PatchKillSwitchData();
                    _data.slotFloors = _data.slotFloors ?? new List<PatchKindSequence>();
                }

                return _data;
            }
        }

        /// <summary>채널의 마지막 sequence. 없으면 -1.</summary>
        public long GetSequence(string channel)
        {
            List<PatchChannelSequence> list = Data.sequences;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && string.Equals(list[i].channel, channel ?? string.Empty, StringComparison.Ordinal))
                {
                    return list[i].sequence;
                }
            }

            return -1;
        }

        /// <summary>종류의 슬롯 하한. 없으면 -1.</summary>
        public long GetSlotFloor(string kind)
        {
            List<PatchKindSequence> list = Data.slotFloors;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && string.Equals(list[i].kind, kind, StringComparison.Ordinal))
                {
                    return list[i].sequence;
                }
            }

            return -1;
        }

        /// <summary>종류의 슬롯을 올리거나 다시 찍은 뒤 하한을 올립니다(줄이지 않음).</summary>
        public bool RaiseSlotFloor(string kind, long sequence)
        {
            List<PatchKindSequence> list = Data.slotFloors;
            PatchKindSequence entry = null;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && string.Equals(list[i].kind, kind, StringComparison.Ordinal))
                {
                    entry = list[i];
                    break;
                }
            }

            if (entry == null)
            {
                entry = new PatchKindSequence { kind = kind };
                list.Add(entry);
            }

            if (entry.sequence >= sequence)
            {
                return true;
            }

            entry.sequence = sequence;
            return AtomicFile.TryWriteAllBytes(_path, Encoding.UTF8.GetBytes(JsonUtility.ToJson(Data)));
        }

        /// <summary>채널의 마지막으로 받아들인 매니페스트 바이트 SHA-256. 모르면 null.</summary>
        public string GetManifestSha256(string channel)
        {
            List<PatchChannelSequence> list = Data.sequences;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && string.Equals(list[i].channel, channel ?? string.Empty, StringComparison.Ordinal))
                {
                    return string.IsNullOrEmpty(list[i].manifestSha256) ? null : list[i].manifestSha256;
                }
            }

            return null;
        }

        /// <summary>채널의 마지막 킬 스위치(서명 없는 state 값). 채널 기록이 없으면 빈 값, 이전 형식 state 면 채널 구분 없는 값.</summary>
        public PatchKillSwitchData GetKillSwitch(string channel)
        {
            List<PatchChannelSequence> list = Data.sequences;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && string.Equals(list[i].channel, channel ?? string.Empty, StringComparison.Ordinal))
                {
                    if (list[i].hasKillSwitch)
                    {
                        return list[i].killSwitch ?? new PatchKillSwitchData();
                    }

                    //== 이전 형식: 채널별 값이 없으면 채널 구분 없는 마지막 값을 씁니다(끄기만 더하는 방향이라 안전).
                    return Data.killSwitch ?? new PatchKillSwitchData();
                }
            }

            return new PatchKillSwitchData();
        }

        /// <summary>다음에 읽을 때 디스크에서 다시 읽습니다(같은 캐시 루트를 다른 클라이언트가 바꿨을 수 있을 때).</summary>
        public void Reload()
        {
            _data = null;
        }

        /// <summary>검증된 매니페스트를 받아들였음을 기록합니다. sequence 는 줄이지 않습니다.</summary>
        public bool Accept(PatchManifest manifest, DateTime utcNow)
        {
            return Accept(manifest, utcNow, null);
        }

        /// <summary>검증된 매니페스트와 그 바이트의 SHA-256 을 기록합니다. sequence 는 줄이지 않고, 해시는 sequence 가 바뀌거나 같을 때 이번 것으로 둡니다.</summary>
        public bool Accept(PatchManifest manifest, DateTime utcNow, string manifestSha256)
        {
            PatchStateData data = Data;
            PatchChannelSequence entry = null;
            for (int i = 0; i < data.sequences.Count; i++)
            {
                if (data.sequences[i] != null && string.Equals(data.sequences[i].channel, manifest.channel ?? string.Empty, StringComparison.Ordinal))
                {
                    entry = data.sequences[i];
                    break;
                }
            }

            if (entry == null)
            {
                entry = new PatchChannelSequence { channel = manifest.channel ?? string.Empty };
                data.sequences.Add(entry);
            }

            if (manifest.sequence >= entry.sequence && !string.IsNullOrEmpty(manifestSha256))
            {
                entry.manifestSha256 = manifestSha256;
            }

            if (manifest.sequence >= entry.sequence)
            {
                entry.killSwitch = manifest.killSwitch ?? new PatchKillSwitchData();
                entry.hasKillSwitch = true;
            }

            entry.sequence = Math.Max(entry.sequence, manifest.sequence);
            data.acceptedAt = PatchVersion.FormatUtc(utcNow);
            return AtomicFile.TryWriteAllBytes(_path, Encoding.UTF8.GetBytes(JsonUtility.ToJson(data)));
        }

        /// <summary>채널의 latest 묶음 파일 경로(latest-{채널}.pack, 채널 이름을 파일 이름으로 쓸 수 없으면 latest.pack).</summary>
        public string GetLatestPath(string channel)
        {
            string name = PatchManifestValidator.IsSafeId(channel) ? LatestPackPrefix + channel + ".pack" : LatestPackFileName;
            return Path.Combine(_root, name);
        }

        /// <summary>받아들인 매니페스트 원본과 서명을 그 채널의 묶음 파일로 남깁니다(한 번에 바꾸므로 중간에 꺼져도 짝이 어긋나지 않음).</summary>
        public bool SaveLatest(string channel, byte[] manifest, byte[] signature)
        {
            return AtomicFile.TryWriteAllBytes(GetLatestPath(channel), PatchFiles.Pack(manifest, signature));
        }

        /// <summary>PatchBootOptions.Channel 의 마지막으로 받아들인 매니페스트를 PatchBootOptions 기준으로 다시 확인해 돌려줍니다. 없거나 확인에 실패하면 null.</summary>
        public PatchManifest ReadVerifiedLatest()
        {
            if (!PatchFiles.TryUnpack(AtomicFile.ReadAllBytesOrNull(GetLatestPath(PatchBootOptions.Channel)), out byte[] manifest, out byte[] signature))
            {
                return null;
            }

            PatchStoredCheck check = PatchStoredCheck.FromBootOptions(_root, null);
            PatchValidationResult result = PatchManifestValidator.VerifyStored(manifest, signature, PatchBootOptions.ResolveKeys(), check);
            return result.IsOk ? result.Manifest : null;
        }

        #endregion
    }
}
