using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Cocoa.Lib.Localization
{
    //== 현지화 UI 컴포넌트가 함께 쓰는 TMP 글자·드롭다운 도우미.
    internal static class TmpUiUtility
    {
        //== 폰트를 먼저 바꾼 뒤 머티리얼을 바꿉니다. TMP 는 폰트를 바꾸면 머티리얼을 그 폰트의 기본값으로 되돌립니다. 같으면 쓰지 않습니다. material 이 null 이면 머티리얼은 그대로 둡니다.
        public static void ApplyFont(TMP_Text label, TMP_FontAsset font, Material material)
        {
            if (label.font != font)
            {
                label.font = font;
            }

            if (material != null && label.fontSharedMaterial != material)
            {
                label.fontSharedMaterial = material;
            }
        }

        //== 드롭다운 항목 글자를 texts 의 앞 count 개로 맞춥니다. 있는 OptionData 는 글자만 바꾸고(이미지 유지), 모자라면 더하고 남으면 뺍니다.
        //== null 글자는 기존 글자를 유지합니다(새로 만드는 칸은 빈 글자).
        public static void SetOptionTexts(List<TMP_Dropdown.OptionData> options, IReadOnlyList<string> texts, int count)
        {
            for (int i = 0; i < count; i++)
            {
                string text = texts[i];
                if (i >= options.Count)
                {
                    options.Add(new TMP_Dropdown.OptionData(text ?? string.Empty));
                    continue;
                }

                TMP_Dropdown.OptionData option = options[i];
                if (option == null)
                {
                    options[i] = new TMP_Dropdown.OptionData(text ?? string.Empty);
                }
                else if (text != null && !string.Equals(option.text, text, StringComparison.Ordinal))
                {
                    option.text = text;
                }
            }

            if (options.Count > count)
            {
                options.RemoveRange(count, options.Count - count);
            }
        }
    }
}
