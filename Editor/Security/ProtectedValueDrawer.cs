using System;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Security;

namespace Cocoa.Lib.Editor.Security
{
    /// <summary>
    /// Protected 값 타입을 인스펙터에서 원래 값으로 보여 주고 편집하게 합니다. 직렬화된 키와 마스크 값을 직접 다룹니다.
    /// </summary>
    /// <remarks>
    /// 값을 바꾸면 새 키를 뽑아 다시 마스크하고 미끼도 같은 값으로 맞춥니다. 그래서 플레이 중에 바꿔도 변조로 감지되지 않습니다.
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
        #region Static Fields

        //== 에디터에서 키를 뽑는 용도라 System.Random 으로 충분합니다.
        private static readonly System.Random _random = new System.Random();

        #endregion

        #region Unity Messages

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            SerializedProperty key = property.FindPropertyRelative("_key");
            SerializedProperty masked = property.FindPropertyRelative("_masked");
            SerializedProperty decoy = property.FindPropertyRelative("_decoy");
            if (key == null || masked == null || decoy == null)
            {
                EditorGUI.LabelField(position, label.text, "Protected 필드를 찾지 못했습니다.");
                return;
            }

            EditorGUI.BeginProperty(position, label, property);

            //== fieldInfo.FieldType 은 배열이나 List 요소일 때 컬렉션 타입이므로, 요소 자체의 타입 이름인 property.type 으로 고릅니다.
            switch (property.type)
            {
                case nameof(ProtectedInt):
                    DrawInt(position, label, key, masked, decoy);
                    break;
                case nameof(ProtectedLong):
                    DrawLong(position, label, key, masked, decoy);
                    break;
                case nameof(ProtectedFloat):
                    DrawFloat(position, label, key, masked, decoy);
                    break;
                case nameof(ProtectedDouble):
                    DrawDouble(position, label, key, masked, decoy);
                    break;
                case nameof(ProtectedBool):
                    DrawBool(position, label, key, masked, decoy);
                    break;
                case nameof(ProtectedString):
                    DrawString(position, label, key, masked, decoy, property.FindPropertyRelative("_hasValue"));
                    break;
                default:
                    EditorGUI.LabelField(position, label.text, $"지원하지 않는 타입: {property.type}");
                    break;
            }

            EditorGUI.EndProperty();
        }

        #endregion

        #region Private Helpers - Draw

        private static void DrawInt(Rect position, GUIContent label, SerializedProperty key, SerializedProperty masked, SerializedProperty decoy)
        {
            int value = masked.intValue ^ key.intValue;

            EditorGUI.BeginChangeCheck();
            value = EditorGUI.IntField(position, label, value);
            if (EditorGUI.EndChangeCheck())
            {
                int newKey = NextInt();
                key.intValue = newKey;
                masked.intValue = value ^ newKey;
                decoy.intValue = value;
            }
        }

        private static void DrawLong(Rect position, GUIContent label, SerializedProperty key, SerializedProperty masked, SerializedProperty decoy)
        {
            long value = masked.longValue ^ key.longValue;

            EditorGUI.BeginChangeCheck();
            value = EditorGUI.LongField(position, label, value);
            if (EditorGUI.EndChangeCheck())
            {
                long newKey = NextLong();
                key.longValue = newKey;
                masked.longValue = value ^ newKey;
                decoy.longValue = value;
            }
        }

        private static void DrawFloat(Rect position, GUIContent label, SerializedProperty key, SerializedProperty masked, SerializedProperty decoy)
        {
            float value = BitConverter.Int32BitsToSingle(masked.intValue ^ key.intValue);

            EditorGUI.BeginChangeCheck();
            value = EditorGUI.FloatField(position, label, value);
            if (EditorGUI.EndChangeCheck())
            {
                int newKey = NextInt();
                key.intValue = newKey;
                masked.intValue = BitConverter.SingleToInt32Bits(value) ^ newKey;
                decoy.floatValue = value;
            }
        }

        private static void DrawDouble(Rect position, GUIContent label, SerializedProperty key, SerializedProperty masked, SerializedProperty decoy)
        {
            double value = BitConverter.Int64BitsToDouble(masked.longValue ^ key.longValue);

            EditorGUI.BeginChangeCheck();
            value = EditorGUI.DoubleField(position, label, value);
            if (EditorGUI.EndChangeCheck())
            {
                long newKey = NextLong();
                key.longValue = newKey;
                masked.longValue = BitConverter.DoubleToInt64Bits(value) ^ newKey;
                decoy.doubleValue = value;
            }
        }

        private static void DrawBool(Rect position, GUIContent label, SerializedProperty key, SerializedProperty masked, SerializedProperty decoy)
        {
            //== ProtectedBool 은 가장 낮은 비트에만 값을 싣습니다.
            bool value = ((masked.intValue ^ key.intValue) & 1) != 0;

            EditorGUI.BeginChangeCheck();
            value = EditorGUI.Toggle(position, label, value);
            if (EditorGUI.EndChangeCheck())
            {
                int newKey = NextInt();
                key.intValue = newKey;
                masked.intValue = ((NextInt() & ~1) | (value ? 1 : 0)) ^ newKey;
                decoy.boolValue = value;
            }
        }

        private static void DrawString(Rect position, GUIContent label, SerializedProperty key, SerializedProperty masked, SerializedProperty decoy, SerializedProperty hasValue)
        {
            long currentKey = key.longValue;
            StringBuilder builder = new StringBuilder(masked.arraySize);
            for (int i = 0; i < masked.arraySize; i++)
            {
                builder.Append((char)((masked.GetArrayElementAtIndex(i).intValue ^ CharKey(currentKey, i)) & 0xFFFF));
            }

            EditorGUI.BeginChangeCheck();
            string value = EditorGUI.TextField(position, label, builder.ToString());
            if (EditorGUI.EndChangeCheck())
            {
                long newKey = NextLong();
                key.longValue = newKey;
                masked.arraySize = value.Length;
                for (int i = 0; i < value.Length; i++)
                {
                    masked.GetArrayElementAtIndex(i).intValue = value[i] ^ CharKey(newKey, i);
                }

                decoy.stringValue = value;

                //== 인스펙터에서 입력한 값은 빈 문자열이라도 null 이 아닙니다.
                if (hasValue != null)
                {
                    hasValue.boolValue = true;
                }
            }
        }

        #endregion

        #region Private Helpers - Key

        private static int NextInt()
        {
            int key;
            do
            {
                key = _random.Next(int.MinValue, int.MaxValue);
            }
            while (key == 0);

            return key;
        }

        private static long NextLong()
        {
            byte[] bytes = new byte[sizeof(long)];
            long key;
            do
            {
                _random.NextBytes(bytes);
                key = BitConverter.ToInt64(bytes, 0);
            }
            while (key == 0);

            return key;
        }

        //== ProtectedString 의 문자별 키와 같은 규칙이어야 합니다.
        private static int CharKey(long key, int index)
        {
            return unchecked((int)(key >> ((index & 1) * 32)) ^ (index * (int)0x9E3779B9));
        }

        #endregion
    }
}
