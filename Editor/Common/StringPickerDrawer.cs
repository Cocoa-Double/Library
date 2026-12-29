using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Cocoa.Lib.Editor
{
    /// <summary>
    /// string 칸 옆에 "▾" 버튼을 붙여 알려진 이름 목록에서 고르게 하는 PropertyDrawer 의 바탕입니다.
    /// 목록에 없는 값은 빨간색으로 보이고, 메뉴 첫 줄은 "(없음)" 입니다.
    /// </summary>
    /// <typeparam name="TSource">이름 목록을 가진 에셋(레드닷 목록, 스프라이트 시트 등). 찾지 못하면 null 이고, 그때는 모든 값을 알려진 것으로 보고 버튼을 끕니다.</typeparam>
    /// <remarks>
    /// <code>
    /// protected override string AttributeName => "[MyKey]";
    /// protected override MyRegistry FindSource(SerializedProperty property) => MyRegistry.Find();
    /// protected override bool Contains(MyRegistry source, string value) => source.Has(value);
    /// protected override void CollectOptions(MyRegistry source, List&lt;(string value, string label)&gt; options) { ... }
    /// </code>
    /// </remarks>
    public abstract class StringPickerDrawer<TSource> : PropertyDrawer where TSource : Object
    {
        #region Constants

        private const float ButtonWidth = 20f;

        private static readonly Color UnknownTint = new Color(1f, 0.55f, 0.55f);

        #endregion

        #region Abstract Members

        /// <summary>string 이 아닌 칸에 붙었을 때 안내에 쓰는 어트리뷰트 이름. 예: "[ReddotKey]"</summary>
        protected abstract string AttributeName { get; }

        /// <summary>버튼을 끌 때(대상이 없을 때) 보일 툴팁.</summary>
        protected abstract string MissingSourceTooltip { get; }

        /// <summary>버튼 툴팁.</summary>
        protected abstract string PickTooltip { get; }

        /// <summary>이 칸에 쓸 이름 목록 대상을 찾습니다. 없으면 null.</summary>
        protected abstract TSource FindSource(SerializedProperty property);

        /// <summary>value 가 목록에 있는지.</summary>
        protected abstract bool Contains(TSource source, string value);

        /// <summary>메뉴에 넣을 (값, 보일 글) 을 순서대로 채웁니다. 보일 글의 '/' 는 하위 메뉴가 되지 않게 바탕에서 바꿉니다.</summary>
        protected abstract void CollectOptions(TSource source, List<(string value, string label)> options);

        #endregion

        #region Virtual Members

        /// <summary>칸 이름표를 꾸밉니다(툴팁, 뒤에 붙는 글 등). 기본은 아무것도 하지 않습니다.</summary>
        protected virtual void DecorateLabel(SerializedProperty property, TSource source, string value, bool isKnown, GUIContent content)
        {
        }

        #endregion

        #region Unity Messages

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            return EditorGUIUtility.singleLineHeight;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.String)
            {
                EditorGUI.LabelField(position, label.text, $"{AttributeName} 는 string 에만 붙일 수 있습니다.");
                return;
            }

            TSource source = FindSource(property);
            string value = property.stringValue;
            bool isKnown = string.IsNullOrEmpty(value) || source == null || Contains(source, value);

            GUIContent content = new GUIContent(label);
            DecorateLabel(property, source, value, isKnown, content);

            EditorGUI.BeginProperty(position, content, property);
            Rect fieldRect = new Rect(position.x, position.y, position.width - ButtonWidth - 2f, position.height);
            Rect buttonRect = new Rect(position.xMax - ButtonWidth, position.y, ButtonWidth, position.height);

            Color previous = GUI.color;
            if (!isKnown)
            {
                GUI.color = UnknownTint;
            }

            bool previousMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            string edited = EditorGUI.DelayedTextField(fieldRect, content, value);
            if (EditorGUI.EndChangeCheck())
            {
                property.stringValue = edited.Trim();
            }

            EditorGUI.showMixedValue = previousMixed;
            GUI.color = previous;

            using (new EditorGUI.DisabledScope(source == null))
            {
                if (GUI.Button(buttonRect, new GUIContent("▾", source == null ? MissingSourceTooltip : PickTooltip), EditorStyles.miniButton))
                {
                    //== 입력 칸에 확정하지 않은 글자가 있으면 고른 값을 덮어쓰므로 입력 포커스를 먼저 풉니다.
                    GUIUtility.keyboardControl = 0;
                    ShowMenu(property, source, value);
                }
            }

            EditorGUI.EndProperty();
        }

        #endregion

        #region Private Helpers

        private void ShowMenu(SerializedProperty property, TSource source, string current)
        {
            SerializedObject serializedObject = property.serializedObject;
            string propertyPath = property.propertyPath;
            List<(string value, string label)> options = new List<(string value, string label)>();
            CollectOptions(source, options);

            GenericMenu menu = new GenericMenu();
            menu.AddItem(new GUIContent("(없음)"), string.IsNullOrEmpty(current), () => Assign(serializedObject, propertyPath, string.Empty));
            menu.AddSeparator(string.Empty);
            foreach ((string value, string label) option in options)
            {
                string value = option.value;

                //== '/' 는 메뉴에서 하위 메뉴로 바뀌므로 보이는 글자만 비슷한 기호로 바꿉니다.
                menu.AddItem(new GUIContent(option.label.Replace('/', '∕')), value == current, () => Assign(serializedObject, propertyPath, value));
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

        #endregion
    }
}
