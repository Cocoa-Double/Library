using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// [SpriteAnimationName] 이 붙은 string 칸을 그립니다. 입력 칸 옆에 시트의 애니메이션 목록 드롭다운을 붙이고, 시트에 없는 이름은 빨간색으로 보입니다.
    /// </summary>
    /// <remarks>
    /// 시트는 어트리뷰트에 적은 같은 깊이의 필드, 그 다음 같은 오브젝트의 애니메이터 컴포넌트(SpriteSheetAnimator, SpriteSheetGraphic)에서 찾습니다.
    /// </remarks>
    [CustomPropertyDrawer(typeof(SpriteAnimationNameAttribute))]
    public sealed class SpriteAnimationNameDrawer : PropertyDrawer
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
                EditorGUI.LabelField(position, label.text, "[SpriteAnimationName] 는 string 에만 붙일 수 있습니다.");
                return;
            }

            SpriteSheetAsset sheet = FindSheet(property);
            string value = property.stringValue;
            bool isKnown = string.IsNullOrEmpty(value) || sheet == null || sheet.HasClip(value);

            GUIContent content = new GUIContent(label);
            if (!isKnown)
            {
                content.tooltip = $"'{value}' 은 시트 '{sheet.name}' 에 없습니다.";
            }

            EditorGUI.BeginProperty(position, content, property);
            Rect fieldRect = new Rect(position.x, position.y, position.width - ButtonWidth - 2f, position.height);
            Rect buttonRect = new Rect(position.xMax - ButtonWidth, position.y, ButtonWidth, position.height);

            Color previous = GUI.color;
            if (!isKnown)
            {
                GUI.color = new Color(1f, 0.55f, 0.55f);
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

            using (new EditorGUI.DisabledScope(sheet == null))
            {
                if (GUI.Button(buttonRect, new GUIContent("▾", sheet == null ? "시트를 먼저 지정하세요." : "시트의 애니메이션에서 고르기"), EditorStyles.miniButton))
                {
                    //== 입력 칸에 확정하지 않은 글자가 있으면 고른 값을 덮어쓰므로 입력 포커스를 먼저 풉니다.
                    GUIUtility.keyboardControl = 0;
                    ShowMenu(property, sheet, value);
                }
            }

            EditorGUI.EndProperty();
        }

        #endregion

        #region Private Helpers

        private SpriteSheetAsset FindSheet(SerializedProperty property)
        {
            SpriteAnimationNameAttribute target = (SpriteAnimationNameAttribute)attribute;
            if (!string.IsNullOrEmpty(target.SheetField))
            {
                string path = property.propertyPath;
                int lastDot = path.LastIndexOf('.');
                string siblingPath = lastDot < 0 ? target.SheetField : path.Substring(0, lastDot + 1) + target.SheetField;
                SerializedProperty field = property.serializedObject.FindProperty(siblingPath);
                if (field != null && field.propertyType == SerializedPropertyType.ObjectReference && field.objectReferenceValue is SpriteSheetAsset fromField)
                {
                    return fromField;
                }
            }

            //== 애니메이터 자신의 칸이면 같은 직렬화 객체의 _sheet 를 씁니다(아직 적용 전인 값도 반영).
            SerializedProperty sheetField = property.serializedObject.FindProperty("_sheet");
            if (sheetField != null && sheetField.propertyType == SerializedPropertyType.ObjectReference && sheetField.objectReferenceValue is SpriteSheetAsset own)
            {
                return own;
            }

            if (property.serializedObject.targetObject is Component component)
            {
                SpriteAnimatorBase animator = component.GetComponent<SpriteAnimatorBase>();
                if (animator != null)
                {
                    return animator.Sheet;
                }
            }

            return null;
        }

        private static void ShowMenu(SerializedProperty property, SpriteSheetAsset sheet, string current)
        {
            SerializedObject serializedObject = property.serializedObject;
            string propertyPath = property.propertyPath;
            GenericMenu menu = new GenericMenu();
            menu.AddItem(new GUIContent("(없음)"), string.IsNullOrEmpty(current), () => Assign(serializedObject, propertyPath, string.Empty));
            menu.AddSeparator(string.Empty);
            foreach (string name in SpriteEditorGui.GetClipNames(sheet))
            {
                string value = name;
                menu.AddItem(new GUIContent(value.Replace('/', '∕')), value == current, () => Assign(serializedObject, propertyPath, value));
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
