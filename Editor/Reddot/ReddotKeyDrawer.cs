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
    public sealed class ReddotKeyDrawer : PropertyDrawer
    {
        #region Constants

        private const float ButtonWidth = 20f;

        #endregion

        #region Public API

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            return EditorGUIUtility.singleLineHeight;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.String)
            {
                EditorGUI.LabelField(position, label.text, "[ReddotKey] 는 string 에만 붙일 수 있습니다.");
                return;
            }

            //== 목록 자신의 부모 칸이면 그 목록을, 아니면 프로젝트의 목록을 씁니다.
            ReddotRegistry registry = property.serializedObject.targetObject as ReddotRegistry;
            if (registry == null)
            {
                registry = ReddotEditorUtility.FindRegistry();
            }

            string key = property.stringValue;
            bool isKnown = string.IsNullOrEmpty(key) || registry == null || registry.Contains(key);

            GUIContent content = new GUIContent(label);
            if (!string.IsNullOrEmpty(key))
            {
                content.tooltip = BuildTooltip(registry, key, isKnown);
                if (EditorApplication.isPlaying)
                {
                    //== Use Id 를 켠 컴포넌트는 이 칸의 개수가 아니라 모든 ID 를 더한 값이므로 '전체' 로 구분합니다.
                    string prefix = UsesId(property) ? "전체 " : string.Empty;
                    content.text += $" ({prefix}{ReddotManager.GetCount(key)})";
                }
            }

            EditorGUI.BeginProperty(position, content, property);

            Rect fieldRect = new Rect(position.x, position.y, position.width - ButtonWidth - 2f, position.height);
            Rect buttonRect = new Rect(position.xMax - ButtonWidth, position.y, ButtonWidth, position.height);

            Color previous = GUI.color;
            if (!isKnown)
            {
                GUI.color = new Color(1f, 0.55f, 0.55f);
            }

            EditorGUI.BeginChangeCheck();
            string edited = EditorGUI.DelayedTextField(fieldRect, content, key);
            if (EditorGUI.EndChangeCheck())
            {
                property.stringValue = edited.Trim();
            }

            GUI.color = previous;

            using (new EditorGUI.DisabledScope(registry == null))
            {
                if (GUI.Button(buttonRect, new GUIContent("▾", registry == null ? "레드닷 목록 에셋이 없습니다. Create > Cocoa > Lib > Reddot Registry" : "목록에서 고르기"), EditorStyles.miniButton))
                {
                    //== 입력 칸에 아직 확정하지 않은 글자가 있으면 고른 값을 덮어쓰므로 입력 포커스를 먼저 풉니다.
                    GUIUtility.keyboardControl = 0;
                    ShowMenu(property, registry, key);
                }
            }

            EditorGUI.EndProperty();
        }

        #endregion

        #region Private Helpers

        private static void ShowMenu(SerializedProperty property, ReddotRegistry registry, string current)
        {
            SerializedObject serializedObject = property.serializedObject;
            string propertyPath = property.propertyPath;
            List<string> keys = ReddotEditorUtility.CollectKeys(registry);

            GenericMenu menu = new GenericMenu();
            menu.AddItem(new GUIContent("(없음)"), string.IsNullOrEmpty(current), () => Assign(serializedObject, propertyPath, string.Empty));
            menu.AddSeparator(string.Empty);
            foreach (string key in keys)
            {
                //== 부모 칸에만 적힌 키(항목으로 추가하지 않은 키)는 목록에 없는 것으로 보므로 고를 수 없게 합니다.
                if (!registry.Contains(key))
                {
                    continue;
                }

                string description = registry.GetDescription(key);

                //== '/' 는 메뉴에서 하위 메뉴로 바뀌므로 보이는 글자만 비슷한 기호로 바꿉니다.
                string text = (description.Length > 0 ? $"{key}    {description}" : key).Replace('/', '∕');
                string value = key;
                menu.AddItem(new GUIContent(text), key == current, () => Assign(serializedObject, propertyPath, value));
            }

            menu.ShowAsContext();
        }

        //== 메뉴 콜백은 OnGUI 밖에서 불리므로 SerializedObject 를 다시 갱신하고 적용합니다.
        private static void Assign(SerializedObject serializedObject, string propertyPath, string value)
        {
            if (serializedObject == null || serializedObject.targetObject == null)
            {
                return;
            }

            serializedObject.Update();
            SerializedProperty property = serializedObject.FindProperty(propertyPath);
            if (property == null)
            {
                return;
            }

            property.stringValue = value;
            serializedObject.ApplyModifiedProperties();
        }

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
