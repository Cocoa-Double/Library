using System.Collections.Generic;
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
    public sealed class SpriteAnimationNameDrawer : StringPickerDrawer<SpriteSheetAsset>
    {
        #region Properties

        protected override string AttributeName
        {
            get { return "[SpriteAnimationName]"; }
        }

        protected override string MissingSourceTooltip
        {
            get { return "시트를 먼저 지정하세요."; }
        }

        protected override string PickTooltip
        {
            get { return "시트의 애니메이션에서 고르기"; }
        }

        #endregion

        #region StringPickerDrawer

        protected override SpriteSheetAsset FindSource(SerializedProperty property)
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

        protected override bool Contains(SpriteSheetAsset source, string value)
        {
            return source.HasClip(value);
        }

        protected override void CollectOptions(SpriteSheetAsset source, List<(string value, string label)> options)
        {
            foreach (string name in SpriteEditorGui.GetClipNames(source))
            {
                options.Add((name, name));
            }
        }

        protected override void DecorateLabel(SerializedProperty property, SpriteSheetAsset source, string value, bool isKnown, GUIContent content)
        {
            if (!isKnown)
            {
                content.tooltip = $"'{value}' 은 시트 '{source.name}' 에 없습니다.";
            }
        }

        #endregion
    }
}
