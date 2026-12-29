using System;
using System.Text;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    //== 캐시·매니페스트 JSON 읽기·쓰기 도우미입니다. 읽기는 실패하면 예외 대신 null 을 돌려줍니다(깨진 파일은 없는 것으로 봄).
    internal static class PatchJson
    {
        //== BOM 이 붙은 UTF-8 도 받습니다. 서명은 BOM 을 포함한 원본 바이트 전체에 대한 것입니다.
        public static string DecodeUtf8(byte[] bytes)
        {
            int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        }

        public static T TryParse<T>(string json) where T : class
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            try
            {
                return JsonUtility.FromJson<T>(json);
            }
            catch (Exception)
            {
                return null;
            }
        }

        //== UTF-8 바이트(null 이면 null)를 읽습니다.
        public static T TryParse<T>(byte[] utf8) where T : class
        {
            return utf8 != null ? TryParse<T>(DecodeUtf8(utf8)) : null;
        }

        //== 파일을 읽어(남은 임시 파일 복구 포함) 파싱합니다. 없거나 깨졌으면 null.
        public static T ReadFile<T>(string path) where T : class
        {
            return TryParse<T>(AtomicFile.ReadAllBytesOrNull(path));
        }

        //== 값을 JSON 으로 끊김에 안전하게 씁니다. 실패하면 false.
        public static bool WriteFile(string path, object value)
        {
            return AtomicFile.TryWriteAllBytes(path, Encoding.UTF8.GetBytes(JsonUtility.ToJson(value)));
        }
    }
}
