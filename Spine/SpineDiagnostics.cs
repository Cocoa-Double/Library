using System.Collections.Generic;

using SpineData = Spine.SkeletonData;
using SpineEventTimeline = Spine.EventTimeline;

namespace Cocoa.Lib.Spine
{
    /// <summary>
    /// SkeletonData 에 어떤 애니메이션과 이벤트가 있는지 조회하는 진단 유틸리티입니다.
    /// 이벤트 이름 오타나 빠진 이벤트 때문에 콜백이 영영 불리지 않는 문제를 미리 잡는 데 씁니다.
    /// </summary>
    /// <remarks>
    /// 이벤트는 "정의된" 것과 "애니메이션에서 발생하는" 것이 다릅니다. 콜백을 걸 때는 애니메이션 이름을 받는 오버로드로 확인하세요.
    /// </remarks>
    public static class SpineDiagnostics
    {
        #region Public API - Animations

        /// <summary>SkeletonData 에 해당 애니메이션이 있는지 확인합니다.</summary>
        public static bool HasAnimation(SpineData data, string animationName)
        {
            return data != null && !string.IsNullOrEmpty(animationName) && data.FindAnimation(animationName) != null;
        }

        /// <summary>SkeletonData 의 모든 애니메이션 이름을 돌려줍니다.</summary>
        public static List<string> GetAnimationNames(SpineData data)
        {
            List<string> result = new List<string>();
            if (data == null)
            {
                return result;
            }

            var animations = data.Animations;
            for (int i = 0; i < animations.Count; i++)
            {
                result.Add(animations.Items[i].Name);
            }

            return result;
        }

        #endregion

        #region Public API - Events

        /// <summary>SkeletonData 전체에 정의된 이벤트 이름을 돌려줍니다.</summary>
        public static List<string> GetEventNames(SpineData data)
        {
            List<string> result = new List<string>();
            if (data == null)
            {
                return result;
            }

            var events = data.Events;
            for (int i = 0; i < events.Count; i++)
            {
                result.Add(events.Items[i].Name);
            }

            return result;
        }

        /// <summary>특정 애니메이션의 타임라인에 실제로 찍혀 있는 이벤트 이름을 중복 없이 돌려줍니다.</summary>
        public static List<string> GetEventNames(SpineData data, string animationName)
        {
            List<string> result = new List<string>();
            CollectEvents(data, animationName, null, result);
            return result;
        }

        /// <summary>특정 애니메이션의 타임라인에 해당 이벤트가 실제로 찍혀 있는지 확인합니다.</summary>
        public static bool HasEvent(SpineData data, string animationName, string eventName)
        {
            return !string.IsNullOrEmpty(eventName) && CollectEvents(data, animationName, eventName, null);
        }

        #endregion

        #region Private Helpers

        //== 애니메이션의 이벤트 타임라인을 훑습니다. target 이 있으면 찾는 즉시 true 를 돌려주고, result 가 있으면 이름을 모읍니다.
        private static bool CollectEvents(SpineData data, string animationName, string target, List<string> result)
        {
            if (data == null || string.IsNullOrEmpty(animationName))
            {
                return false;
            }

            var animation = data.FindAnimation(animationName);
            if (animation == null)
            {
                return false;
            }

            var timelines = animation.Timelines;
            for (int i = 0; i < timelines.Count; i++)
            {
                if (!(timelines.Items[i] is SpineEventTimeline eventTimeline))
                {
                    continue;
                }

                var spineEvents = eventTimeline.Events;
                for (int j = 0; j < spineEvents.Length; j++)
                {
                    string name = spineEvents[j]?.Data?.Name;
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    if (target != null && name == target)
                    {
                        return true;
                    }

                    if (result != null && !result.Contains(name))
                    {
                        result.Add(name);
                    }
                }
            }

            return false;
        }

        #endregion
    }
}
