using System.Collections.Generic;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 시트가 바뀐 뒤 그 시트에 기대는 결과(그 시트를 대상으로 하는 타임라인, 그 시트를 원본으로 쓰는 변형 에셋)를 차례로 다시 굽습니다.
    /// 다시 구운 결과 시트도 같은 줄에 넣어 이어지는 결과까지 맞춥니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 순서: 시트 하나를 꺼내면 먼저 그 시트를 대상으로 하는 타임라인을, 다음으로 그 시트를 원본으로 쓰는 변형 에셋을 굽습니다.
    /// 그래서 원본을 다시 가져오면 "시트 → 타임라인 결과 → 변형(스킨 시트)" 순서로 맞춰지고, 스킨 시트에는 타임라인 결과까지 색을 바꿔 담깁니다.
    /// 타임라인을 손으로 구우면(SpriteTimelineBaker.Bake) 그 시트의 변형 에셋만 이어서 굽습니다. 변형 에셋이 결과 시트를 바꾸면 그 결과 시트도 줄 끝에 들어갑니다.
    /// </para>
    /// <para>
    /// 굽는 도중 다시 불리면(타임라인·변형 굽기가 끝에서 부름) 줄에만 넣고 바깥 호출이 처리합니다. 이미 줄에 있는 시트는 새로 넣지 않고 타임라인 표시만 합칩니다.
    /// 순환 설정에도 멈추도록 한 연쇄에서 같은 시트를 꺼내는 횟수에 한도(MaxVisitsPerSheet)가 있습니다.
    /// 각 단계는 "한 번이라도 구웠고 지금 낡은" 것만 굽고, 실패는 첫 호출의 보고서 경고와 로그에 남깁니다.
    /// </para>
    /// </remarks>
    public static class SpriteSheetRebakeChain
    {
        #region Nested Types

        private sealed class Item
        {
            public SpriteSheetAsset Sheet;
            public bool Timelines;
        }

        #endregion

        #region Constants

        /// <summary>
        /// 변형 에셋의 원본 시트를 "그 시트를 만든 변형의 원본" 으로 거슬러 올라가는 최대 단계(SpriteSheetVariantBaker.Validate 의 순환 검사).
        /// 변형의 변형이 이만큼 깊게 이어질 일은 없고, 넘으면 순환이 아닌 것으로 보고 검사를 멈춥니다(연쇄 다시 굽기는 MaxVisitsPerSheet 가 따로 막음).
        /// </summary>
        internal const int MaxVariantSourceDepth = 16;

        /// <summary>
        /// 한 번의 연쇄에서 같은 시트를 꺼내 처리하는 최대 횟수. 다른 결과를 재료로 쓰는 경우 순서에 따라 한두 번 더 낡을 수 있어 여유를 두고, 넘으면 순환 설정으로 보고 멈춥니다.
        /// </summary>
        internal const int MaxVisitsPerSheet = 4;

        #endregion

        #region Static Fields

        private static readonly List<Item> Pending = new List<Item>();
        private static readonly Dictionary<SpriteSheetAsset, int> Visits = new Dictionary<SpriteSheetAsset, int>();
        private static bool _isRunning;
        private static SpriteSheetBaker.Report _rootReport;

        #endregion

        #region Properties

        /// <summary>연쇄 다시 굽기가 진행 중인지.</summary>
        public static bool IsRunning
        {
            get { return _isRunning; }
        }

        #endregion

        #region Public API

        /// <summary>
        /// 시트가 바뀐 뒤 부릅니다. timelines 가 false 면 이 시트의 타임라인 쌍은 건너뛰고 변형 에셋만 봅니다(타임라인을 손으로 구운 직후처럼 타임라인 쪽은 이미 맞을 때).
        /// 같은 시트가 이미 줄에 있으면 새로 넣지 않고 timelines 만 합칩니다(OR).
        /// </summary>
        public static void RebakeAfter(SpriteSheetAsset sheet, SpriteSheetBaker.Report report, bool timelines)
        {
            if (sheet == null)
            {
                return;
            }

            Enqueue(sheet, timelines);
            if (_isRunning)
            {
                return;
            }

            _isRunning = true;
            _rootReport = report;
            try
            {
                while (Pending.Count > 0)
                {
                    Item item = Pending[0];
                    Pending.RemoveAt(0);
                    if (item.Sheet == null)
                    {
                        continue;
                    }

                    Visits.TryGetValue(item.Sheet, out int visits);
                    if (visits >= MaxVisitsPerSheet)
                    {
                        string message = $"시트 '{item.Sheet.name}' 의 다시 굽기가 한 번에 {MaxVisitsPerSheet} 번을 넘어 멈췄습니다. 서로를 원본·재료로 쓰는 순환 설정이 있는지 확인하세요.";
                        Debug.LogWarning("[SpriteSheet] " + message, item.Sheet);
                        _rootReport?.Warnings.Add(message);
                        continue;
                    }

                    Visits[item.Sheet] = visits + 1;
                    if (item.Timelines)
                    {
                        SpriteTimelineBaker.RebakeTimelinesFor(item.Sheet, _rootReport);
                    }

                    SpriteSheetVariantBaker.RebakeVariantsFor(item.Sheet, _rootReport);
                }
            }
            finally
            {
                Pending.Clear();
                Visits.Clear();
                _isRunning = false;
                _rootReport = null;
            }
        }

        #endregion

        #region Private Helpers

        //== 줄에 같은 시트가 있으면 타임라인 표시만 합칩니다. 꺼낸 뒤 다시 바뀐 시트는 줄 끝에 새로 들어갑니다.
        private static void Enqueue(SpriteSheetAsset sheet, bool timelines)
        {
            foreach (Item item in Pending)
            {
                if (item.Sheet == sheet)
                {
                    item.Timelines |= timelines;
                    return;
                }
            }

            Pending.Add(new Item { Sheet = sheet, Timelines = timelines });
        }

        #endregion
    }
}
