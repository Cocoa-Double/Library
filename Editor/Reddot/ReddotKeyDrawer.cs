using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Reddot;

namespace Cocoa.Lib.Editor.Reddot
{
    /// <summary>
    /// [ReddotKey] 가 붙은 string 필드를 그립니다. 입력 칸 옆에 레드닷 목록 드롭다운을 붙이고, 설명과 부모 사슬을 툴팁으로 보여 줍니다.
    /// </summary>
    /// <remarks>
    /// 목록에 없는 키는 빨간색으로 보입니다. 플레이 중에는 이름 옆에 현재 개수가 붙습니다. 예: Key (3)
    /// </remarks>
    [CustomPropertyDrawer(typeof(ReddotKeyAttribute))]
    public sealed class ReddotKeyDrawer : StringPickerDrawer<ReddotRegistry>
    {
        #region Properties

        protected override string AttributeName
        {
            get { return "[ReddotKey]"; }
        }

        protected override string MissingSourceTooltip
        {
            get { return "레드닷 목록 에셋이 없습니다. Create > Cocoa > Lib > Reddot Registry"; }
        }

        protected override string PickTooltip
        {
            get { return "목록에서 고르기"; }
        }

        #endregion

        #region StringPickerDrawer

        //== 목록 자신의 부모 칸이면 그 목록을, 아니면 프로젝트의 목록을 씁니다.
        protected override ReddotRegistry FindSource(SerializedProperty property)
        {
            ReddotRegistry registry = property.serializedObject.targetObject as ReddotRegistry;
            return registry != null ? registry : ReddotEditorUtility.FindRegistry();
        }

        protected override bool Contains(ReddotRegistry source, string value)
        {
            return source.Contains(value);
        }

        protected override void CollectOptions(ReddotRegistry source, List<(string value, string label)> options)
        {
            foreach (string key in ReddotEditorUtility.CollectKeys(source))
            {
                //== 부모 칸에만 적힌 키(항목으로 추가하지 않은 키)는 목록에 없는 것으로 보므로 고를 수 없게 합니다.
                if (!source.Contains(key))
                {
                    continue;
                }

                string description = source.GetDescription(key);
                options.Add((key, description.Length > 0 ? $"{key}    {description}" : key));
            }
        }

        protected override void DecorateLabel(SerializedProperty property, ReddotRegistry source, string value, bool isKnown, GUIContent content)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            content.tooltip = BuildTooltip(source, value, isKnown);
            if (EditorApplication.isPlaying)
            {
                //== Use Id 를 켠 컴포넌트는 이 칸의 개수가 아니라 모든 ID 를 더한 값이므로 '전체' 로 구분합니다.
                string prefix = UsesId(property) ? "전체 " : string.Empty;
                content.text += $" ({prefix}{ReddotManager.GetCount(value)})";
            }
        }

        #endregion

        #region Private Helpers

        //== 같은 깊이의 _useId 필드가 켜져 있는지. ReddotBadge·ReddotAction 의 키 칸에서 씁니다.
        private static bool UsesId(SerializedProperty property)
        {
            string path = property.propertyPath;
            int lastDot = path.LastIndexOf('.');
            string siblingPath = lastDot < 0 ? "_useId" : path.Substring(0, lastDot + 1) + "_useId";
            SerializedProperty useId = property.serializedObject.FindProperty(siblingPath);
            return useId != null && useId.propertyType == SerializedPropertyType.Boolean && useId.boolValue;
        }

        private static string BuildTooltip(ReddotRegistry registry, string key, bool isKnown)
        {
            if (registry == null)
            {
                return "레드닷 목록 에셋이 없습니다.";
            }

            if (!isKnown)
            {
                return $"'{key}' 는 레드닷 목록에 없습니다. 부모로 올라가지 않습니다.";
            }

            string description = registry.GetDescription(key);
            string chain = registry.DescribeChain(key);
            return description.Length > 0 ? $"{description}\n{chain}" : chain;
        }

        #endregion
    }
}
