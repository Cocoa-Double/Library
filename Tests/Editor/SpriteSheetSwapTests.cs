using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 재생을 끊지 않는 시트 교체(SwapSheet)와 경과 시간 접기를 확인합니다. 이어 그리기, 이벤트 중복 없음, 없는 이름의 트랙만 끊김, 마지막 프레임의 이름 찾기.
    /// </summary>
    /// <remarks>시트는 메모리에만 만들고(스프라이트 없이 이름만) 에셋 파일을 쓰지 않습니다.</remarks>
    public sealed class SpriteSheetSwapTests
    {
        #region Fields

        private readonly List<Object> _created = new List<Object>();

        #endregion

        #region Setup

        [TearDown]
        public void TearDown()
        {
            foreach (Object created in _created)
            {
                if (created != null)
                {
                    Object.DestroyImmediate(created);
                }
            }

            _created.Clear();
        }

        #endregion

        #region Tests - SwapSheet

        [Test]
        public void SwapSheet_ContinuesAtSameTime_WithoutRepeatingEvents()
        {
            SpriteSheetAsset baseSheet = CreateSheet("base", 10f, 10);
            SpriteSheetAsset skinSheet = CreateSheet("skin", 10f, 10);
            SpriteAnimationState state = new SpriteAnimationState(baseSheet);
            List<string> events = new List<string>();
            int interrupts = 0;
            SpriteAnimHandle handle = state.Play("idle", true);
            handle.OnAnyEvent(e => events.Add(e.Name)).OnInterrupt(() => interrupts++);

            //== 시작 Update(시간 흐르지 않음) 뒤 0.1 초씩 23 번 = 2.3 초. 칸이 0.1 초라 ev0 + 23 개.
            state.Update(0f);
            for (int i = 0; i < 23; i++)
            {
                state.Update(0.1f);
            }

            int frameBefore = state.GetFrameIndex(0);
            int countBefore = events.Count;
            Assert.AreEqual(0, state.SwapSheet(skinSheet));
            Assert.AreEqual(2.3f, state.GetTime(0), 1e-4f);
            Assert.AreEqual(frameBefore, state.GetFrameIndex(0));
            Assert.AreSame(skinSheet.Frames[frameBefore], state.GetFrame(0));
            Assert.IsTrue(handle.IsActive);

            //== 다음 칸 시작(2.4 초) 전에는 이벤트가 없고, 지나면 그 칸 이벤트 하나만 옵니다.
            state.Update(0.05f);
            Assert.AreEqual(countBefore, events.Count);
            state.Update(0.06f);
            Assert.AreEqual(countBefore + 1, events.Count);
            Assert.AreEqual("ev4", events[events.Count - 1]);
            Assert.AreEqual(0, interrupts);
        }

        [Test]
        public void SwapSheet_MissingClip_InterruptsOnlyThatTrack()
        {
            SpriteSheetAsset baseSheet = CreateSheet("base", 10f, 4);
            baseSheet.Clips.Add(MakeClip("wave", "idle_0", "idle_1"));
            baseSheet.MarkDirty();
            SpriteSheetAsset skinSheet = CreateSheet("skin", 10f, 4);
            SpriteAnimationState state = new SpriteAnimationState(baseSheet);
            int idleInterrupts = 0;
            int waveInterrupts = 0;
            state.Play("idle", true).OnInterrupt(() => idleInterrupts++);
            state.Play("wave", true, 1).OnInterrupt(() => waveInterrupts++);
            state.Update(0f);
            state.Update(0.15f);

            Assert.AreEqual(1, state.SwapSheet(skinSheet));
            Assert.AreEqual(0, idleInterrupts);
            Assert.AreEqual(1, waveInterrupts);
            Assert.AreEqual("idle", state.GetCurrentAnimationName(0));
            Assert.AreEqual(-1, state.GetFrameIndex(1));
        }

        [Test]
        public void SwapSheet_HeldLastFrame_FindsSameFrameName()
        {
            SpriteSheetAsset baseSheet = CreateSheet("base", 10f, 4);
            SpriteSheetAsset skinSheet = CreateSheet("skin", 10f, 4);

            //== 스킨 시트의 프레임 순서를 뒤집어 번호가 아니라 이름으로 찾는지 봅니다.
            skinSheet.Frames.Reverse();
            skinSheet.MarkDirty();
            SpriteAnimationState state = new SpriteAnimationState(baseSheet);
            state.Play("idle", false);
            state.Update(0f);
            state.Update(5f);
            Assert.AreEqual("idle_3", state.GetFrame(0).name);

            state.SwapSheet(skinSheet);
            Assert.AreEqual("idle_3", state.GetFrame(0).name);
            Assert.AreSame(skinSheet, state.Sheet);
        }

        [Test]
        public void SwapSheet_DuringLoopQueueDelay_KeepsTransitionTime()
        {
            //== idle 은 1 초 반복. 0.6 초에 wave 를 delay 0.5 로 큐에 넣으면 1.5 초에 넘어갑니다. 1.2 초(바퀴는 끝났고 delay 대기 중)에 바꿔도 그대로여야 합니다.
            SpriteSheetAsset baseSheet = CreateSheet("base", 10f, 10);
            baseSheet.Clips.Add(MakeClip("wave", "idle_0", "idle_1"));
            baseSheet.MarkDirty();
            SpriteSheetAsset skinSheet = CreateSheet("skin", 10f, 10);
            skinSheet.Clips.Add(MakeClip("wave", "idle_0", "idle_1"));
            skinSheet.MarkDirty();
            SpriteAnimationState state = new SpriteAnimationState(baseSheet);
            state.Play("idle", true);
            state.Update(0f);
            state.Update(0.6f);
            state.Queue("wave", false, 0, 0.5f);
            state.Update(0.6f);
            Assert.AreEqual("idle", state.GetCurrentAnimationName(0));

            Assert.AreEqual(0, state.SwapSheet(skinSheet));
            state.Update(0.28f);
            Assert.AreEqual("idle", state.GetCurrentAnimationName(0));
            state.Update(0.04f);
            Assert.AreEqual("wave", state.GetCurrentAnimationName(0), "넘어갈 시각이 한 바퀴 밀리면 아직 idle 입니다.");
        }

        [Test]
        public void MoveLoopStop_KeepsBoundaryCycle()
        {
            Assert.AreEqual(1.5d, SpriteAnimationState.MoveLoopStop(1.5d, 1d, 0.5d, 1d, 0.5d, 1.2d), 1e-9d);
            Assert.AreEqual(1.3d, SpriteAnimationState.MoveLoopStop(1.5d, 1d, 0.5d, 0.8d, 0.5d, 1.0d), 1e-9d);
            Assert.AreEqual(1.4d, SpriteAnimationState.MoveLoopStop(1.5d, 1d, 0.5d, 0.8d, 0.5d, 1.4d), 1e-9d, "지난 시각이면 지금 시각");
        }

        [Test]
        public void SwapSheet_InsideEventCallback_IsDeferredUntilUpdateEnds()
        {
            //== 칸 수가 다른 시트로 콜백 안에서 바꿔도, 진행 중인 구간은 이전 시간표로 마치고 Update 가 끝난 뒤 바뀝니다(예전에는 칸 번호가 어긋나 예외).
            SpriteSheetAsset baseSheet = CreateSheet("base", 10f, 10);
            SpriteSheetAsset skinSheet = CreateSheet("skin", 10f, 3);
            SpriteAnimationState state = new SpriteAnimationState(baseSheet);
            int deferred = 0;
            state.Play("idle", true).OnEvent("ev2", () => deferred = state.SwapSheet(skinSheet));
            state.Update(0f);
            Assert.DoesNotThrow(() => state.Update(0.75f));
            Assert.AreEqual(-1, deferred);
            Assert.AreSame(skinSheet, state.Sheet);
            Assert.AreEqual("idle", state.GetCurrentAnimationName(0));
            Assert.Less(state.GetFrameIndex(0), 3);
        }

        [Test]
        public void SwapSheet_Deferred_KeepsOldSheetUntilAppliedAndNotifiesOnce()
        {
            //== 미루는 동안 Sheet 는 이전 시트이고, Update 끝에 바뀔 때 SheetSwapped 가 한 번 옵니다(애니메이터가 Sheet 를 맞추는 경로).
            SpriteSheetAsset baseSheet = CreateSheet("base", 10f, 4);
            SpriteSheetAsset skinSheet = CreateSheet("skin", 10f, 4);
            SpriteAnimationState state = new SpriteAnimationState(baseSheet);
            int notified = 0;
            SpriteSheetAsset notifiedSheet = null;
            state.SheetSwapped += sheet =>
            {
                notified++;
                notifiedSheet = sheet;
            };

            SpriteSheetAsset seenInCallback = null;
            bool pendingInCallback = false;
            state.Play("idle", true).OnEvent("ev2", () =>
            {
                state.SwapSheet(skinSheet);
                seenInCallback = state.Sheet;
                pendingInCallback = state.HasPendingSwap;
            });
            state.Update(0f);
            state.Update(0.25f);
            Assert.AreSame(baseSheet, seenInCallback);
            Assert.IsTrue(pendingInCallback);
            Assert.IsFalse(state.HasPendingSwap);
            Assert.AreSame(skinSheet, state.Sheet);
            Assert.AreEqual(1, notified);
            Assert.AreSame(skinSheet, notifiedSheet);
            Assert.AreEqual("idle", state.GetCurrentAnimationName(0));
        }

        [Test]
        public void SheetAssignSameValue_CancelsDeferredSwap()
        {
            //== 같은 콜백에서 지금 시트를 다시 대입하면 미룬 교체만 취소되고 재생은 이어집니다.
            SpriteSheetAsset baseSheet = CreateSheet("base", 10f, 4);
            SpriteSheetAsset skinSheet = CreateSheet("skin", 10f, 4);
            SpriteAnimationState state = new SpriteAnimationState(baseSheet);
            int notified = 0;
            state.SheetSwapped += sheet => notified++;
            state.Play("idle", true).OnEvent("ev2", () =>
            {
                state.SwapSheet(skinSheet);
                state.Sheet = baseSheet;
            });
            state.Update(0f);
            state.Update(0.25f);
            Assert.IsFalse(state.HasPendingSwap);
            Assert.AreSame(baseSheet, state.Sheet);
            Assert.AreEqual(0, notified);
            Assert.AreEqual("idle", state.GetCurrentAnimationName(0));
        }

        [Test]
        public void FoldSwapTime_KeepsCyclesAndFoldsPhase()
        {
            Assert.AreEqual(2.3d, SpriteAnimationState.FoldSwapTime(2.3d, 1d, 1d, true), 1e-9d);
            Assert.AreEqual(1.9d, SpriteAnimationState.FoldSwapTime(2.3d, 1d, 0.8d, true), 1e-9d);
            Assert.AreEqual(2.7d, SpriteAnimationState.FoldSwapTime(2.3d, 1d, 1.2d, true), 1e-9d);
            Assert.AreEqual(0.8d, SpriteAnimationState.FoldSwapTime(0.9d, 1d, 0.8d, false), 1e-9d);
            Assert.AreEqual(0.5d, SpriteAnimationState.FoldSwapTime(0.5d, 1d, 0.8d, false), 1e-9d);
            Assert.AreEqual(0d, SpriteAnimationState.FoldSwapTime(double.NaN, 1d, 0.8d, true));
        }

        #endregion

        #region Helpers

        //== idle(반복) 하나와 프레임 idle_0.. 을 가진 시트. 칸마다 이벤트 ev{i} 가 붙습니다.
        private SpriteSheetAsset CreateSheet(string name, float fps, int frameCount)
        {
            SpriteSheetAsset sheet = ScriptableObject.CreateInstance<SpriteSheetAsset>();
            sheet.name = name;
            _created.Add(sheet);
            SpriteClip clip = new SpriteClip { name = "idle", fps = fps, loop = true };
            for (int i = 0; i < frameCount; i++)
            {
                sheet.Frames.Add(new SpriteFrame { name = "idle_" + i });
                SpriteClipFrame clipFrame = new SpriteClipFrame { frame = "idle_" + i };
                clipFrame.events.Add(new SpriteEventKey { name = "ev" + i });
                clip.frames.Add(clipFrame);
            }

            sheet.Clips.Add(clip);
            sheet.MarkDirty();
            return sheet;
        }

        private static SpriteClip MakeClip(string name, params string[] frames)
        {
            SpriteClip clip = new SpriteClip { name = name, fps = 10f, loop = true };
            foreach (string frame in frames)
            {
                clip.frames.Add(new SpriteClipFrame { frame = frame });
            }

            return clip;
        }

        #endregion
    }
}
