using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== Aseprite·TexturePacker JSON 을 Document 로 읽기.
    public static partial class SpriteSheetImporter
    {
        #region Private Helpers - Read

        private static Document Read(string text)
        {
            if (!(EditorJson.Parse(text) is EditorJson.JsonObject root))
            {
                throw new FormatException("JSON 최상위가 객체가 아닙니다.");
            }

            Document document = new Document();
            object frames = root.Get("frames");
            if (frames is List<object> array)
            {
                foreach (object item in array)
                {
                    if (item is EditorJson.JsonObject entry)
                    {
                        document.Frames.Add(ReadFrame(entry.GetString("filename"), entry));
                    }
                }
            }
            else if (frames is EditorJson.JsonObject hash)
            {
                foreach (KeyValuePair<string, object> pair in hash)
                {
                    if (pair.Value is EditorJson.JsonObject entry)
                    {
                        document.Frames.Add(ReadFrame(pair.Key, entry));
                    }
                }
            }

            EditorJson.JsonObject meta = root.GetObject("meta");
            if (meta != null)
            {
                document.ImagePath = meta.GetString("image");
                EditorJson.JsonObject size = meta.GetObject("size");
                if (size != null)
                {
                    document.Size = new Vector2Int((int)size.GetNumber("w"), (int)size.GetNumber("h"));
                }

                ReadTags(meta, document);
                ReadSlices(meta, document);
                List<object> related = meta.GetArray("related_multi_packs");
                if (related != null)
                {
                    foreach (object item in related)
                    {
                        if (item is string relatedName && relatedName.Length > 0)
                        {
                            document.RelatedPacks.Add(relatedName);
                        }
                    }
                }
            }

            return document;
        }

        private static Frame ReadFrame(string name, EditorJson.JsonObject entry)
        {
            Frame frame = new Frame { Name = CleanName(name) };
            frame.Rect = ReadRect(entry.GetObject("frame"));
            frame.Rotated = entry.GetBool("rotated");
            EditorJson.JsonObject sourceSize = entry.GetObject("sourceSize");
            frame.Source = sourceSize != null
                ? new Vector2Int((int)sourceSize.GetNumber("w"), (int)sourceSize.GetNumber("h"))
                : new Vector2Int(frame.Rect.width, frame.Rect.height);
            //== spriteSourceSize 가 있으면 잘라 낸 영역으로 씁니다(Aseprite 는 trimmed 가 false 여도 넣습니다). 없으면 원래 이미지 전체입니다.
            EditorJson.JsonObject spriteSourceSize = entry.GetObject("spriteSourceSize");
            frame.Trim = spriteSourceSize != null ? ReadRect(spriteSourceSize) : new RectInt(0, 0, frame.Source.x, frame.Source.y);

            //== TexturePacker 의 PixiJS 형식은 pivot 대신 anchor 로 씁니다.
            EditorJson.JsonObject pivot = entry.GetObject("pivot") ?? entry.GetObject("anchor");
            if (pivot != null)
            {
                frame.Pivot = new Vector2((float)pivot.GetNumber("x", 0.5), (float)pivot.GetNumber("y", 0.5));
            }

            if (entry.Has("duration"))
            {
                frame.DurationMs = (int)entry.GetNumber("duration");
            }

            return frame;
        }

        private static void ReadTags(EditorJson.JsonObject meta, Document document)
        {
            List<object> tags = meta.GetArray("frameTags");
            if (tags == null)
            {
                return;
            }

            foreach (object item in tags)
            {
                if (!(item is EditorJson.JsonObject entry) || string.IsNullOrEmpty(entry.GetString("name")))
                {
                    continue;
                }

                document.Tags.Add(new Tag
                {
                    Name = entry.GetString("name"),
                    From = (int)entry.GetNumber("from"),
                    To = (int)entry.GetNumber("to"),
                    Direction = entry.GetString("direction"),
                    HasRepeat = entry.Has("repeat") && entry.Get("repeat") != null && !"0".Equals(entry.Get("repeat")?.ToString()),
                });
            }
        }

        private static void ReadSlices(EditorJson.JsonObject meta, Document document)
        {
            List<object> slices = meta.GetArray("slices");
            if (slices == null)
            {
                return;
            }

            foreach (object item in slices)
            {
                if (!(item is EditorJson.JsonObject entry) || string.IsNullOrEmpty(entry.GetString("name")))
                {
                    continue;
                }

                Slice slice = new Slice { Name = entry.GetString("name") };
                List<object> keys = entry.GetArray("keys");
                if (keys != null)
                {
                    foreach (object keyItem in keys)
                    {
                        if (!(keyItem is EditorJson.JsonObject keyEntry))
                        {
                            continue;
                        }

                        SliceKey key = new SliceKey
                        {
                            Frame = (int)keyEntry.GetNumber("frame"),
                            Bounds = ReadRect(keyEntry.GetObject("bounds")),
                        };

                        EditorJson.JsonObject pivot = keyEntry.GetObject("pivot");
                        if (pivot != null)
                        {
                            key.Pivot = new Vector2((float)pivot.GetNumber("x"), (float)pivot.GetNumber("y"));
                        }

                        slice.Keys.Add(key);
                    }
                }

                document.Slices.Add(slice);
            }
        }

        private static RectInt ReadRect(EditorJson.JsonObject rect)
        {
            return rect == null
                ? new RectInt()
                : new RectInt((int)rect.GetNumber("x"), (int)rect.GetNumber("y"), (int)rect.GetNumber("w"), (int)rect.GetNumber("h"));
        }

        //== "hero 0.aseprite", "run/run_01.png" 처럼 붙은 확장자를 뗍니다. 폴더 경로는 남깁니다.
        private static string CleanName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return "frame";
            }

            string extension = Path.GetExtension(name);
            return ImageExtensions.Contains(extension) ? name.Substring(0, name.Length - extension.Length) : name;
        }

        //== meta.image 는 내보낸 환경 기준 경로라 JSON 기준 상대 경로, 프로젝트 경로, JSON 옆의 같은 파일 이름, JSON 이름과 같은 PNG 순서로 찾습니다.
        private static string FindTexturePath(string jsonPath, string imagePath)
        {
            string jsonDirectory = Path.GetDirectoryName(jsonPath)?.Replace('\\', '/');
            List<string> candidates = new List<string>();
            if (!string.IsNullOrEmpty(imagePath))
            {
                string image = imagePath.Replace('\\', '/');
                candidates.Add(EditorAssetPaths.Resolve($"{jsonDirectory}/{image}"));
                if (image.StartsWith("Assets/", StringComparison.Ordinal) || image.StartsWith("Packages/", StringComparison.Ordinal))
                {
                    candidates.Add(image);
                }

                candidates.Add($"{jsonDirectory}/{Path.GetFileName(image)}");
            }

            candidates.Add($"{jsonDirectory}/{Path.GetFileNameWithoutExtension(jsonPath)}.png");
            foreach (string candidate in candidates)
            {
                if (AssetDatabase.LoadAssetAtPath<Texture2D>(candidate) != null)
                {
                    return candidate;
                }
            }

            return null;
        }

        #endregion
    }
}
