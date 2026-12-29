using System;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Security;

namespace Cocoa.Lib.Editor.Security
{
    /// <summary>
    /// Protected 값 타입을 인스펙터에서 원래 값으로 보여 주고 편집하게 합니다.
    /// </summary>
    /// <remarks>
    /// 값은 TryGetTampered 로 읽어(변조 신고 없이) 보여 주고, 바꾸면 런타임 생성자로 새 값을 만들어 SerializedProperty.boxedValue 로 통째로 씁니다.
    /// 마스크 규칙을 여기서 다시 구현하지 않으므로 런타임 인코딩이 바뀌어도 인스펙터가 쓴 값이 변조로 감지되지 않습니다.
    /// 키가 매번 달라지므로 여러 오브젝트를 함께 선택하면 값이 같아도 혼합 표시가 나오고, 프리팹 인스턴스에서 바꾼 값은 항상 override 로 표시됩니다.
    /// </remarks>
    [CustomPropertyDrawer(typeof(ProtectedInt))]
    [CustomPropertyDrawer(typeof(ProtectedLong))]
    [CustomPropertyDrawer(typeof(ProtectedFloat))]
    [CustomPropertyDrawer(typeof(ProtectedDouble))]
    [CustomPropertyDrawer(typeof(ProtectedBool))]
    [CustomPropertyDrawer(typeof(ProtectedString))]
    public sealed class ProtectedValueDrawer : PropertyDrawer
    {
        #region Unity Messages

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            EditorGUI.BeginProperty(position, label, property);

            object edited = DrawField(position, label, property.boxedValue);
            if (edited != null)
            {
                property.boxedValue = edited;
            }

            EditorGUI.EndProperty();
        }

        #endregion

        #region Private Helpers

        //== 바뀌었으면 새 Protected 값을, 아니면 null 을 돌려줍니다.
        private static object DrawField(Rect position, GUIContent label, object boxed)
        {
            switch (boxed)
            {
                case ProtectedInt protectedInt:
                    protectedInt.TryGetTampered(out int intValue, out _);
                    return Edit(intValue, value => EditorGUI.IntField(position, label, value), value => new ProtectedInt(value));
                case ProtectedLong protectedLong:
                    protectedLong.TryGetTampered(out long longValue, out _);
                    return Edit(longValue, value => EditorGUI.LongField(position, label, value), value => new ProtectedLong(value));
                case ProtectedFloat protectedFloat:
                    protectedFloat.TryGetTampered(out float floatValue, out _);
                    return Edit(floatValue, value => EditorGUI.FloatField(position, label, value), value => new ProtectedFloat(value));
                case ProtectedDouble protectedDouble:
                    protectedDouble.TryGetTampered(out double doubleValue, out _);
                    return Edit(doubleValue, value => EditorGUI.DoubleField(position, label, value), value => new ProtectedDouble(value));
                case ProtectedBool protectedBool:
                    protectedBool.TryGetTampered(out bool boolValue, out _);
                    return Edit(boolValue, value => EditorGUI.Toggle(position, label, value), value => new ProtectedBool(value));
                case ProtectedString protectedString:
                    //== 인스펙터에서 입력한 값은 빈 문자열이라도 null 이 아닙니다.
                    protectedString.TryGetTampered(out string stringValue, out _);
                    return Edit(stringValue ?? string.Empty, value => EditorGUI.TextField(position, label, value), value => new ProtectedString(value ?? string.Empty));
                default:
                    EditorGUI.LabelField(position, label.text, $"지원하지 않는 타입: {boxed?.GetType().Name ?? "null"}");
                    return null;
            }
        }

        private static object Edit<T>(T current, Func<T, T> drawField, Func<T, object> create)
        {
            EditorGUI.BeginChangeCheck();
            T edited = drawField(current);
            return EditorGUI.EndChangeCheck() ? create(edited) : null;
        }

        #endregion
    }
}
