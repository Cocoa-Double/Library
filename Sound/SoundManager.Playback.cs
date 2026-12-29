using System;
using System.Collections.Generic;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Sound
{
    public partial class SoundManager
    {
        #region Private Helpers - Playback

        private void PlayInternal(string id, SoundChannel channel, AudioClip clip, float volume, bool loop, float fadeIn)
        {
            if (channel == SoundChannel.BGM)
            {
                PlayBgm(id, clip, volume, loop, fadeIn);
            }
            else
            {
                PlayPooled(id, channel, clip, volume, loop, fadeIn);
            }
        }

        private void PlayBgm(string id, AudioClip clip, float volume, bool loop, float fadeIn)
        {
            //== 같은 곡을 다시 요청하면 처음부터 다시 틀지 않고 볼륨과 반복 설정만 갱신합니다. 씬마다 같은 BGM 을 요청하는 흐름에서 곡이 끊기지 않게 하기 위해서입니다.
            if (_bgm != null && !_bgm.IsStopping && _bgm.ClipId == id && _bgmSource.clip == clip)
            {
                _bgm.BaseVolume = Mathf.Clamp01(volume);
                _bgmSource.loop = loop;
                ApplyVolume(_bgm);
                return;
            }

            if (_bgm != null)
            {
                Finish(_bgm);
            }

            _bgm = RentSound(_bgmSource, SoundChannel.BGM, id, volume);
            StartPlayback(_bgm, clip, loop, fadeIn);
        }

        private void PlayPooled(string id, SoundChannel channel, AudioClip clip, float volume, bool loop, float fadeIn)
        {
            AudioSource source = AcquireSource();
            if (source == null)
            {
                return;
            }

            ActiveSound sound = RentSound(source, channel, id, volume);
            _activeSounds.Add(sound);
            StartPlayback(sound, clip, loop, fadeIn);
        }

        private void StartPlayback(ActiveSound sound, AudioClip clip, bool loop, float fadeIn)
        {
            AudioSource source = sound.Source;
            source.clip = clip;
            source.loop = loop;

            sound.FadeFactor = fadeIn > 0f ? 0f : 1f;
            ApplyVolume(sound);
            source.Play();

            SafeEvent.Raise(SafeEvent.GetCachedInvocationList(_soundStarted, ref _soundStartedList), sound.ClipId, sound.Channel, LogTag, nameof(SoundStarted));

            if (fadeIn > 0f)
            {
                StartFade(sound, 1f, fadeIn, false);
            }
        }

        private void Stop(ActiveSound sound, float fadeOut)
        {
            if (fadeOut > 0f)
            {
                //== 이미 페이드 아웃 중이면 진행 중인 것을 유지해 정지 시점이 뒤로 밀리지 않게 합니다.
                if (!sound.IsStopping)
                {
                    sound.IsStopping = true;
                    StartFade(sound, 0f, fadeOut, true);
                }

                return;
            }

            Finish(sound);
        }

        //== 재생을 끝내고 정지 이벤트를 보낸 뒤 소스를 반납합니다. 정지 경로는 모두 여기로 모입니다.
        private void Finish(ActiveSound sound)
        {
            CancelFade(sound);
            sound.Source.Stop();
            sound.Source.clip = null;

            string clipId = sound.ClipId;
            SoundChannel channel = sound.Channel;

            if (sound == _bgm)
            {
                _bgm = null;
            }
            else
            {
                _activeSounds.Remove(sound);
                _idleSources.Push(sound.Source);
            }

            sound.Reset();
            _soundPool.Push(sound);

            SafeEvent.Raise(SafeEvent.GetCachedInvocationList(_soundStopped, ref _soundStoppedList), clipId, channel, LogTag, nameof(SoundStopped));
        }

        private AudioSource AcquireSource()
        {
            if (_idleSources.Count > 0)
            {
                return _idleSources.Pop();
            }

            if (_createdSourceCount < _maxSourceCount)
            {
                return CreatePooledSource();
            }

            if (_activeSounds.Count == 0)
            {
                return null;
            }

            //== 상한에 닿으면 가장 오래된 단발성 소리를 끊고 자리를 넘깁니다. 반복 재생은 끊으면 다시 시작되지 않으므로 단발성이 없을 때만 회수합니다.
            int victim = 0;
            for (int i = 0; i < _activeSounds.Count; i++)
            {
                if (!_activeSounds[i].Source.loop)
                {
                    victim = i;
                    break;
                }
            }

            Finish(_activeSounds[victim]);
            return _idleSources.Pop();
        }

        private AudioSource CreatePooledSource()
        {
            _createdSourceCount++;

            GameObject host = new GameObject($"Sound Source {_createdSourceCount}");
            host.transform.SetParent(transform, false);

            AudioSource source = host.AddComponent<AudioSource>();
            source.playOnAwake = false;
            return source;
        }

        private ActiveSound RentSound(AudioSource source, SoundChannel channel, string id, float volume)
        {
            ActiveSound sound = _soundPool.Count > 0 ? _soundPool.Pop() : new ActiveSound(this);
            sound.Reset();
            sound.Source = source;
            sound.Channel = channel;
            sound.ClipId = id;
            sound.BaseVolume = Mathf.Clamp01(volume);
            return sound;
        }

        #endregion

        #region Private Helpers - Volume

        private void ApplyVolume(ActiveSound sound)
        {
            SoundState state = _states[(int)sound.Channel];
            sound.Source.mute = state.IsMuted;
            sound.Source.volume = sound.BaseVolume * state.Volume * sound.FadeFactor;
        }

        private void ApplyChannel(SoundChannel channel)
        {
            if (_bgm != null && _bgm.Channel == channel)
            {
                ApplyVolume(_bgm);
            }

            for (int i = 0; i < _activeSounds.Count; i++)
            {
                if (_activeSounds[i].Channel == channel)
                {
                    ApplyVolume(_activeSounds[i]);
                }
            }
        }

        private void ApplyMaster()
        {
            //== Master 음소거를 각 소스의 mute 로 풀면 채널 음소거와 엉키므로 AudioListener 볼륨 하나로 처리합니다.
            SoundState master = _states[(int)SoundChannel.Master];
            AudioListener.volume = master.IsMuted ? 0f : master.Volume;
        }

        #endregion

        #region Private Helpers - Fade

        private void StartFade(ActiveSound sound, float to, float duration, bool finishOnComplete)
        {
            CancelFade(sound);

            float from = sound.FadeFactor;
            Scheduler scheduler = Scheduler.Default;
            if (scheduler == null)
            {
                //== 종료 중이라 스케줄러가 없으면 페이드를 생략하고 결과만 적용합니다.
                CompleteFade(sound, to, finishOnComplete);
                return;
            }

            int count = Mathf.Max(2, Mathf.CeilToInt(duration * _fadeTickRate));

            //== 콜백은 ActiveSound 가 들고 있는 것을 재사용하고, 이번 페이드의 값은 ActiveSound 에 적어 둡니다.
            sound.FadeFrom = from;
            sound.FadeTo = to;
            sound.FadeCount = count;
            sound.FinishOnFadeComplete = finishOnComplete;

            //== 일시정지 메뉴처럼 timeScale 을 0 으로 둔 상태에서도 페이드가 멈추지 않도록 실제 시간으로 진행합니다.
            sound.FadeHandle = scheduler.RegisterOverDurationFor(
                this,
                duration,
                count,
                sound.FadeTickHandler,
                sound.FadeCompleteHandler,
                true);
        }

        private void TickFade(ActiveSound sound, Scheduler.TickInfo info)
        {
            sound.FadeFactor = Mathf.Lerp(sound.FadeFrom, sound.FadeTo, (info.IterationIndex + 1f) / sound.FadeCount);
            ApplyVolume(sound);
        }

        private void CompleteFade(ActiveSound sound, float to, bool finishOnComplete)
        {
            sound.FadeHandle = ScheduleHandle.None;
            sound.FadeFactor = to;
            ApplyVolume(sound);

            if (finishOnComplete)
            {
                Finish(sound);
            }
        }

        private static void CancelFade(ActiveSound sound)
        {
            //== 빈 핸들이나 이미 끝난 핸들에 호출해도 안전합니다.
            sound.FadeHandle.Unregister();
            sound.FadeHandle = ScheduleHandle.None;
        }

        #endregion

        #region Private Helpers - Misc

        private string GetDirectClipId(AudioClip clip)
        {
            if (!_directClipIds.TryGetValue(clip, out string id))
            {
                if (_directClipIds.Count >= _directClipIdSweepThreshold)
                {
                    SweepDestroyedClipIds();
                }

                id = DirectClipIdPrefix + clip.name;
                _directClipIds.Add(clip, id);
            }

            return id;
        }

        //== 언로드되어 파괴된 클립 항목을 걷어냅니다. 새 클립을 넣을 때 임계값에 닿았을 때만 부르고, 남은 수의 두 배를 다음 임계값으로 잡아 상환 비용을 상수로 유지합니다.
        private void SweepDestroyedClipIds()
        {
            _destroyedClipBuffer.Clear();
            foreach (KeyValuePair<AudioClip, string> pair in _directClipIds)
            {
                //== Unity 의 == 로 파괴 여부를 봅니다. 파괴된 객체도 키로는 그대로 찾을 수 있어 Remove 가 됩니다.
                if (pair.Key == null)
                {
                    _destroyedClipBuffer.Add(pair.Key);
                }
            }

            for (int i = 0; i < _destroyedClipBuffer.Count; i++)
            {
                _directClipIds.Remove(_destroyedClipBuffer[i]);
            }

            _destroyedClipBuffer.Clear();
            _directClipIdSweepThreshold = Mathf.Max(MinDirectClipIdSweepThreshold, _directClipIds.Count * 2);
        }

        private void EnsureInitialized()
        {
            if (!_isInitialized)
            {
                Initialize(null);
            }
        }

        private void OnAppPauseChanged(bool isPaused)
        {
            if (isPaused)
            {
                FlushSettings();
            }
        }

        private void FlushSettings()
        {
            if (_settingsStorage == null)
            {
                return;
            }

            try
            {
                _settingsStorage.Flush();
            }
            catch (Exception exception)
            {
                Log.Error($"[SoundManager] 설정 저장 중 예외가 발생했습니다.\n{exception}");
            }
        }

        #endregion
    }
}
