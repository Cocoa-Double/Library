using System;
using System.Collections.Generic;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// 스프라이트 시트 한 벌입니다. 합쳐진 텍스처의 프레임 목록과, 그 프레임으로 만든 애니메이션 목록을 가집니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 시트 굽기 창에서 원본 폴더를 골라 만들면 프레임 목록과 텍스처가 채워집니다. 애니메이션은 프레임 이름으로 프레임을 찾으므로,
    /// 원본 이미지를 추가하거나 빼고 다시 구워도 이름이 같은 프레임은 그대로 이어집니다.
    /// </para>
    /// <para>
    /// 재생할 때는 애니메이션을 시간표(칸마다 시작 시각과 이벤트)로 한 번 변환해 두고 씁니다. 에디터에서 내용을 바꾸면 자동으로 다시 만들고,
    /// 코드로 내용을 바꿨다면 MarkDirty 를 부르세요. 바뀐 내용은 다음 Play 부터 반영되며, 이미 재생 중인 애니메이션은 이전 시간표로 끝까지 재생합니다.
    /// </para>
    /// </remarks>
    [CreateAssetMenu(fileName = "SpriteSheet", menuName = "Cocoa/Lib/Sprite Sheet", order = 210)]
    public sealed class SpriteSheetAsset : ScriptableObject
    {
        #region Constants

        //== 칸 길이가 0 이면 시간표가 멈추므로 최소 길이를 둡니다(프레임 단위).
        private const float MinFrameDuration = 0.01f;

        #endregion

        #region Serialized Fields

        [Tooltip("애니메이션의 FPS 가 0 이하일 때 쓸 기본 FPS.")]
        [SerializeField] private float _defaultFps = 12f;

        [SerializeField] private List<SpriteFrame> _frames = new List<SpriteFrame>();

        [SerializeField] private List<SpriteClip> _clips = new List<SpriteClip>();

        [Tooltip("구운 텍스처. 프레임이 많으면 여러 장입니다.")]
        [SerializeField] private List<Texture2D> _pages = new List<Texture2D>();

        [SerializeField] private SpriteSheetBakeSettings _bakeSettings = new SpriteSheetBakeSettings();

        //== 마지막으로 구웠을 때의 원본 파일과 설정 요약. 원본이 바뀌었는지 판단하는 데 씁니다.
        [SerializeField] private string _bakedSignature;

        #endregion

        #region Fields

        private Dictionary<string, int> _frameIndexByName;
        private Dictionary<string, CompiledClip> _compiledByName;

        //== 재생 경로(HasClip, GetCompiled)에서 이름으로 애니메이션을 찾는 캐시. 찾은 뒤 이름을 다시 확인하고, 없으면 목록을 훑어 채웁니다.
        private Dictionary<string, SpriteClip> _clipByName;

        //== 애니메이션마다 붙은 이벤트 이름 모음. HasEvent 가 처음 물을 때 만듭니다.
        private Dictionary<SpriteClip, HashSet<string>> _eventNamesByClip;

        #endregion

        #region Properties

        /// <summary>애니메이션의 FPS 가 0 이하일 때 쓸 기본 FPS.</summary>
        public float DefaultFps
        {
            get { return _defaultFps > 0f ? _defaultFps : 12f; }
            set { _defaultFps = value; MarkDirty(); }
        }

        /// <summary>프레임 목록. 시트 굽기 창이 채웁니다.</summary>
        public List<SpriteFrame> Frames
        {
            get { return _frames; }
        }

        /// <summary>애니메이션 목록.</summary>
        public List<SpriteClip> Clips
        {
            get { return _clips; }
        }

        /// <summary>구운 텍스처 목록.</summary>
        public List<Texture2D> Pages
        {
            get { return _pages; }
        }

        /// <summary>시트를 구울 때의 설정. 에디터 굽기 도구가 씁니다.</summary>
        public SpriteSheetBakeSettings BakeSettings
        {
            get
            {
                if (_bakeSettings == null)
                {
                    _bakeSettings = new SpriteSheetBakeSettings();
                }

                return _bakeSettings;
            }
        }

        /// <summary>마지막으로 구웠을 때의 원본 요약. 에디터 굽기 도구가 씁니다.</summary>
        public string BakedSignature
        {
            get { return _bakedSignature; }
            set { _bakedSignature = value; }
        }

        #endregion

        #region Unity Messages

        private void OnEnable()
        {
            MarkDirty();
        }

        private void OnValidate()
        {
            MarkDirty();
        }

        #endregion

        #region Public API

        /// <summary>프레임이나 애니메이션을 코드로 바꿨을 때 불러 시간표를 다시 만들게 합니다.</summary>
        public void MarkDirty()
        {
            _frameIndexByName = null;
            _compiledByName = null;
            _clipByName = null;
            _eventNamesByClip = null;
        }

        /// <summary>
        /// 모든 애니메이션의 재생용 시간표와 프레임 이름 색인을 미리 만듭니다. 처음 Play 하거나 SwapSheet 로 갈아입는 순간의 할당·계산 스파이크를 피하고 싶을 때
        /// 로딩 중에 부르세요. 이미 만들어 둔 것은 다시 만들지 않습니다.
        /// </summary>
        public void Prewarm()
        {
            EnsureFrameIndex();
            for (int i = 0; i < _clips.Count; i++)
            {
                SpriteClip clip = _clips[i];
                if (clip != null && !string.IsNullOrEmpty(clip.name))
                {
                    GetCompiled(clip.name);
                }
            }
        }

        /// <summary>이름이 같은 프레임의 번호. 없으면 -1.</summary>
        public int FindFrameIndex(string frameName)
        {
            EnsureFrameIndex();
            return frameName != null && _frameIndexByName.TryGetValue(frameName, out int index) ? index : -1;
        }

        /// <summary>번호의 프레임. 범위를 벗어나면 null.</summary>
        public SpriteFrame GetFrame(int index)
        {
            return index >= 0 && index < _frames.Count ? _frames[index] : null;
        }

        /// <summary>이름이 같은 애니메이션. 없으면 null.</summary>
        public SpriteClip FindClip(string clipName)
        {
            if (string.IsNullOrEmpty(clipName))
            {
                return null;
            }

            for (int i = 0; i < _clips.Count; i++)
            {
                SpriteClip clip = _clips[i];
                if (clip != null && string.Equals(clip.name, clipName, StringComparison.Ordinal))
                {
                    return clip;
                }
            }

            return null;
        }

        /// <summary>애니메이션이 있는지. 이름으로 찾은 결과를 모아 두므로, 코드로 애니메이션을 목록에서 빼거나 같은 이름을 앞쪽에 넣었다면 MarkDirty 를 부르세요.</summary>
        public bool HasClip(string clipName)
        {
            return FindClipCached(clipName) != null;
        }

        /// <summary>애니메이션 한 바퀴의 길이(초). 없으면 0.</summary>
        public float GetClipDuration(string clipName)
        {
            CompiledClip compiled = GetCompiled(clipName);
            return compiled != null ? (float)compiled.Duration : 0f;
        }

        /// <summary>애니메이션에 이 이름의 이벤트가 있는지. 이벤트 이름은 처음 물을 때 모아 두므로, 코드로 이벤트를 바꿨다면 MarkDirty 를 부르세요.</summary>
        public bool HasEvent(string clipName, string eventName)
        {
            SpriteClip clip = FindClipCached(clipName);
            if (clip == null || clip.frames == null || eventName == null)
            {
                return false;
            }

            if (_eventNamesByClip == null)
            {
                _eventNamesByClip = new Dictionary<SpriteClip, HashSet<string>>();
            }

            if (!_eventNamesByClip.TryGetValue(clip, out HashSet<string> names))
            {
                names = CollectEventNames(clip);
                _eventNamesByClip.Add(clip, names);
            }

            return names.Contains(eventName);
        }

        /// <summary>
        /// 애니메이션을 재생용 시간표로 바꾼 것. 애니메이션이 없거나 프레임이 하나도 없으면 null.
        /// 시트에 없는 이름의 칸은 아무것도 그리지 않는 칸(-1)이 됩니다.
        /// </summary>
        public CompiledClip GetCompiled(string clipName)
        {
            if (string.IsNullOrEmpty(clipName))
            {
                return null;
            }

            if (_compiledByName == null)
            {
                _compiledByName = new Dictionary<string, CompiledClip>(StringComparer.Ordinal);
            }

            if (_compiledByName.TryGetValue(clipName, out CompiledClip compiled))
            {
                return compiled;
            }

            SpriteClip clip = FindClipCached(clipName);
            compiled = clip != null ? Compile(clip) : null;
            _compiledByName[clipName] = compiled;
            return compiled;
        }

        #endregion

        #region Private Helpers

        //== FindClip 과 같은 결과를 캐시로 빠르게 찾습니다. 캐시에서 찾은 애니메이션은 이름이 그대로인지 확인하고,
        //== 캐시에 없거나 이름이 바뀌었으면 목록을 훑어 다시 채웁니다. 그래서 MarkDirty 없이 추가하거나 이름을 바꿔도 결과가 맞습니다.
        //== 목록에서 빼거나 같은 이름의 애니메이션을 앞쪽에 넣었을 때는 MarkDirty 가 있어야 FindClip 과 같은 결과가 됩니다.
        private SpriteClip FindClipCached(string clipName)
        {
            if (string.IsNullOrEmpty(clipName))
            {
                return null;
            }

            if (_clipByName == null)
            {
                _clipByName = new Dictionary<string, SpriteClip>(StringComparer.Ordinal);
            }
            else if (_clipByName.TryGetValue(clipName, out SpriteClip cached) && cached != null && string.Equals(cached.name, clipName, StringComparison.Ordinal))
            {
                return cached;
            }

            SpriteClip clip = FindClip(clipName);
            if (clip != null)
            {
                _clipByName[clipName] = clip;
            }
            else
            {
                _clipByName.Remove(clipName);
            }

            return clip;
        }

        private static HashSet<string> CollectEventNames(SpriteClip clip)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < clip.frames.Count; i++)
            {
                SpriteClipFrame frame = clip.frames[i];
                if (frame?.events == null)
                {
                    continue;
                }

                for (int e = 0; e < frame.events.Count; e++)
                {
                    SpriteEventKey key = frame.events[e];
                    //== 이름 없는 이벤트는 발생하지 않으므로 모으지 않습니다.
                    if (key != null && key.name != null)
                    {
                        names.Add(key.name);
                    }
                }
            }

            return names;
        }

        private void EnsureFrameIndex()
        {
            if (_frameIndexByName != null)
            {
                return;
            }

            _frameIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < _frames.Count; i++)
            {
                SpriteFrame frame = _frames[i];
                if (frame != null && !string.IsNullOrEmpty(frame.name) && !_frameIndexByName.ContainsKey(frame.name))
                {
                    _frameIndexByName.Add(frame.name, i);
                }
            }
        }

        private CompiledClip Compile(SpriteClip clip)
        {
            if (clip.frames == null || clip.frames.Count == 0)
            {
                return null;
            }

            //== 왕복이면 0,1,2,3 다음에 2,1 을 붙여 한 바퀴로 만듭니다. 양 끝 칸은 두 번 보이지 않습니다.
            List<int> order = new List<int>(clip.frames.Count * 2);
            for (int i = 0; i < clip.frames.Count; i++)
            {
                order.Add(i);
            }

            if (clip.pingPong)
            {
                for (int i = clip.frames.Count - 2; i >= 1; i--)
                {
                    order.Add(i);
                }
            }

            double fps = clip.fps > 0f ? clip.fps : DefaultFps;
            int count = order.Count;
            int[] sheetFrames = new int[count];
            int[] clipFrames = new int[count];
            double[] starts = new double[count];
            SpriteEventKey[][] events = new SpriteEventKey[count][];

            double time = 0d;
            for (int step = 0; step < count; step++)
            {
                SpriteClipFrame source = clip.frames[order[step]];
                int sheetFrame = source != null ? FindFrameIndex(source.frame) : -1;
                if (sheetFrame < 0)
                {
                    WarnMissingFrame(clip, source);
                }

                sheetFrames[step] = sheetFrame;
                clipFrames[step] = order[step];
                starts[step] = time;
                events[step] = source != null && source.events != null && source.events.Count > 0 ? source.events.ToArray() : null;

                //== 인스펙터의 + 로 새로 추가한 칸은 초기값이 실행되지 않아 0 이 될 수 있으므로 0 이하(와 NaN)는 1 로 봅니다.
                float duration = source != null && source.duration > 0f && !float.IsInfinity(source.duration) ? Mathf.Max(MinFrameDuration, source.duration) : 1f;
                time += duration / fps;
            }

            return new CompiledClip(clip.name, time, sheetFrames, clipFrames, starts, events);
        }

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private void WarnMissingFrame(SpriteClip clip, SpriteClipFrame source)
        {
            string frameName = source != null ? source.frame : "(비어 있음)";
            Log.Warning($"[SpriteSheet] '{name}' 의 애니메이션 '{clip.name}' 이 시트에 없는 프레임 '{frameName}' 을 씁니다. 그 칸은 비어 보입니다.", LogColor.Yellow);
        }

        #endregion
    }

    /// <summary>
    /// 재생용으로 바꾼 애니메이션 시간표입니다. 칸마다 그릴 시트 프레임, 시작 시각, 이벤트를 가집니다. 직접 만들지 않습니다.
    /// </summary>
    public sealed class CompiledClip
    {
        #region Fields

        private readonly string _name;
        private readonly double _duration;
        private readonly int[] _sheetFrames;
        private readonly int[] _clipFrames;
        private readonly double[] _starts;
        private readonly SpriteEventKey[][] _events;

        #endregion

        #region Properties

        /// <summary>애니메이션 이름.</summary>
        public string Name
        {
            get { return _name; }
        }

        /// <summary>한 바퀴의 길이(초).</summary>
        public double Duration
        {
            get { return _duration; }
        }

        /// <summary>칸 수. 왕복이면 되돌아오는 칸까지 셉니다.</summary>
        public int StepCount
        {
            get { return _starts.Length; }
        }

        #endregion

        #region Constructors

        internal CompiledClip(string name, double duration, int[] sheetFrames, int[] clipFrames, double[] starts, SpriteEventKey[][] events)
        {
            _name = name;
            _duration = duration;
            _sheetFrames = sheetFrames;
            _clipFrames = clipFrames;
            _starts = starts;
            _events = events;
        }

        #endregion

        #region Public API

        /// <summary>칸의 시작 시각(초).</summary>
        public double GetStart(int step)
        {
            return _starts[step];
        }

        /// <summary>칸이 그릴 시트 프레임 번호. 시트에 없는 프레임이면 -1.</summary>
        public int GetSheetFrame(int step)
        {
            return _sheetFrames[step];
        }

        /// <summary>칸이 가리키는 애니메이션 프레임 번호(SpriteClip.frames 의 번호).</summary>
        public int GetClipFrame(int step)
        {
            return _clipFrames[step];
        }

        /// <summary>칸에 붙은 이벤트. 없으면 null.</summary>
        public SpriteEventKey[] GetEvents(int step)
        {
            return _events[step];
        }

        /// <summary>한 바퀴 안의 시각(0 이상 Duration 미만)에 보이는 칸.</summary>
        public int FindStep(double phase)
        {
            //== 시작 시각이 phase 이하인 마지막 칸을 이진 탐색으로 찾습니다.
            int low = 0;
            int high = _starts.Length - 1;
            while (low < high)
            {
                int mid = (low + high + 1) >> 1;
                if (_starts[mid] <= phase)
                {
                    low = mid;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return low;
        }

        #endregion
    }
}
