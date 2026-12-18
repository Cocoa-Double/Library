using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 여러 원본 굽기(SpriteSheetBaker.BakeSources)가 JSON 원본을 다룰 때 쓰는 부분입니다. 한 장 가져오기(Import)의 규칙을 그대로 따르되,
    /// 스프라이트와 프레임 목록은 직접 쓰지 않고 계획만 돌려줘 다른 원본과 함께 한 번에 씁니다.
    /// </summary>
    /// <remarks>
    /// TexturePacker Multipack: 첫 JSON 의 meta.related_multi_packs 를 따라가 함께 내보낸 JSON 을 읽고, 프레임을 이어 붙인 하나의 문서로 합칩니다.
    /// 프레임마다 자기 텍스처를 기억하며, 태그와 슬라이스의 프레임 번호는 그 JSON 의 첫 프레임 위치만큼 밀어 각 JSON 기준 번호가 유지됩니다.
    /// 함께 내보낸 JSON 의 related_multi_packs 는 다시 따라가지 않습니다.
    /// </remarks>
    public static partial class SpriteSheetImporter
    {
        #region Nested Types

        /// <summary>JSON 원본 하나(Multipack 이면 함께 내보낸 JSON 포함)를 읽은 결과.</summary>
        internal sealed class JsonSource
        {
            /// <summary>첫 JSON 경로.</summary>
            public string JsonPath;

            /// <summary>함께 가져온 Multipack JSON 경로(첫 JSON 제외).</summary>
            public readonly List<string> RelatedJsons = new List<string>();

            /// <summary>JSON 들을 이어 붙인 문서.</summary>
            public Document Document;

            /// <summary>JSON 마다의 텍스처(첫 JSON 부터).</summary>
            public readonly List<Texture2D> Textures = new List<Texture2D>();

            /// <summary>시트에 넣을 스프라이트 계획(문서 순서).</summary>
            public readonly List<JsonSprite> Sprites = new List<JsonSprite>();
        }

        /// <summary>JSON 프레임 하나로 만들 스프라이트.</summary>
        internal sealed class JsonSprite
        {
            public string FrameName;
            public int Index;
            public Texture2D Texture;
            public Rect Rect;
            public Vector2 Pivot;
        }

        #endregion

        #region Internal API - Sources

        /// <summary>JSON 이 TexturePacker Multipack(meta.related_multi_packs 가 비어 있지 않음)인지. 읽을 수 없으면 false.</summary>
        internal static bool HasRelatedPacks(string jsonPath)
        {
            if (string.IsNullOrEmpty(jsonPath) || !File.Exists(FileUtil.GetPhysicalPath(jsonPath)))
            {
                return false;
            }

            try
            {
                return Read(File.ReadAllText(FileUtil.GetPhysicalPath(jsonPath))).RelatedPacks.Count > 0;
            }
            catch (Exception)
            {
                //== 읽을 수 없는 JSON 은 Multipack 이 아닌 것으로 보고, 한 장 가져오기가 사유를 알립니다.
                return false;
            }
        }

        /// <summary>
        /// JSON 원본을 읽어 하나의 문서와 스프라이트 계획으로 만듭니다. 텍스처 임포트 설정(밉맵 끔, 최대 크기 등)은 한 장 가져오기와 같게 맞춥니다.
        /// 실패하면 report.Error 를 채우고 null.
        /// </summary>
        internal static JsonSource ReadJsonSource(string jsonPath, SpriteSheetBakeSettings settings, SpriteSheetBaker.Report report)
        {
            if (string.IsNullOrEmpty(jsonPath) || !File.Exists(FileUtil.GetPhysicalPath(jsonPath)))
            {
                report.Error = $"JSON '{jsonPath}' 이 없습니다.";
                return null;
            }

            JsonSource source = new JsonSource { JsonPath = jsonPath, Document = new Document() };
            Document first = ReadDocument(jsonPath, report);
            if (first == null)
            {
                return null;
            }

            List<string> paths = new List<string> { jsonPath };
            foreach (string related in SpriteSheetSourceRules.ResolveRelatedPaths(jsonPath, first.RelatedPacks))
            {
                if (!File.Exists(FileUtil.GetPhysicalPath(related)))
                {
                    report.Error = $"Multipack JSON '{related}' 이 없습니다('{Path.GetFileName(jsonPath)}' 의 related_multi_packs). 함께 내보낸 JSON 과 텍스처를 같은 폴더에 넣으세요.";
                    return null;
                }

                source.RelatedJsons.Add(related);
                paths.Add(related);
            }

            for (int i = 0; i < paths.Count; i++)
            {
                Document document = i == 0 ? first : ReadDocument(paths[i], report);
                if (document == null)
                {
                    return null;
                }

                Texture2D texture = LoadDocumentTexture(paths[i], document, settings, report);
                if (texture == null)
                {
                    return null;
                }

                source.Textures.Add(texture);
                Append(source.Document, document, texture);
            }

            source.Document.ImagePath = first.ImagePath;
            source.Document.Size = first.Size;
            PlanSprites(source, settings, report);
            return source;
        }

        /// <summary>JSON 태그 이름(문서 순서). 이름 묶음은 굽는 중에 정해지므로 넣지 않습니다.</summary>
        internal static List<string> GetTagNames(JsonSource source)
        {
            List<string> names = new List<string>();
            foreach (Tag tag in source.Document.Tags)
            {
                if (!names.Contains(tag.Name))
                {
                    names.Add(tag.Name);
                }
            }

            return names;
        }

        /// <summary>
        /// 태그가 없을 때 이름 묶음으로 만들 애니메이션 이름(문서 순서). 한 장 가져오기와 같은 규칙(이름 끝 숫자를 뗀 앞부분이 같은 프레임이 두 장 이상)입니다. 태그가 있으면 빈 목록.
        /// </summary>
        internal static List<string> GetGroupNames(JsonSource source)
        {
            List<string> names = new List<string>();
            if (source.Document.Tags.Count > 0)
            {
                return names;
            }

            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (JsonSprite sprite in source.Sprites)
            {
                string key = TrailingNumber.Replace(sprite.FrameName, string.Empty);
                string group = key.Length > 0 ? key.Replace('/', '_') : "new";
                counts.TryGetValue(group, out int count);
                if (count == 0)
                {
                    names.Add(group);
                }

                counts[group] = count + 1;
            }

            names.RemoveAll(group => counts[group] < 2);
            return names;
        }

        /// <summary>프레임 하나에 슬라이스 기준점을 옮깁니다. 한 장 가져오기와 같은 규칙입니다(같은 이름은 새 값, 직접 만든 기준점은 남김).</summary>
        internal static void ApplySlices(SpriteFrame frame, JsonSource source, int index, SpriteSheetBakeSettings settings)
        {
            Document document = source.Document;
            Frame json = document.Frames[index];
            Slice pivotSlice = document.Slices.Find(slice => string.Equals(slice.Name, PivotSliceName, StringComparison.OrdinalIgnoreCase));
            Vector2 pivotPixel = GetPivotPixel(json, index, pivotSlice, settings);
            foreach (Slice slice in document.Slices)
            {
                if (slice == pivotSlice)
                {
                    continue;
                }

                SliceKey key = FindKey(slice, index);
                if (key == null || key.Bounds.width <= 0 || key.Bounds.height <= 0)
                {
                    continue;
                }

                SpriteSocket socket = frame.FindSocket(slice.Name);
                if (socket == null)
                {
                    socket = new SpriteSocket { name = slice.Name };
                    frame.sockets.Add(socket);
                }

                socket.position = SlicePoint(key, json) - pivotPixel;
            }
        }

        /// <summary>
        /// 태그(없으면 이름 묶음)로 애니메이션을 만들거나 고치고, 이번에 이 원본이 만든(또는 이어서 맡은) 이름을 돌려줍니다. 한 장 가져오기와 같은 규칙입니다.
        /// 프레임 목록을 다 쓴 뒤(sheet.MarkDirty 뒤) 부르세요.
        /// </summary>
        internal static List<string> UpdateSourceClips(SpriteSheetAsset sheet, JsonSource source, List<SpriteTimelineAsset> timelineOwners, HashSet<string> previousImported, SpriteSheetBaker.Report report)
        {
            return UpdateClips(sheet, source.Document, timelineOwners, previousImported, report);
        }

        /// <summary>지금 모든 칸의 프레임이 시트에 없는 애니메이션(예전 시트의 한 번 정리용).</summary>
        internal static HashSet<SpriteClip> CollectEmptyClipsBefore(SpriteSheetAsset sheet)
        {
            return CollectEmptyClips(sheet);
        }

        /// <summary>기록이 없던 예전 JSON 시트를 처음 굽을 때 한 번, 칸이 모두 사라진 애니메이션을 정리합니다. keep 은 이번에 원본들이 만든 이름입니다.</summary>
        internal static void RemoveLegacyEmptyClips(SpriteSheetAsset sheet, JsonSource source, List<string> keep, HashSet<SpriteClip> emptyBefore, List<SpriteTimelineAsset> timelineOwners, SpriteSheetBaker.Report report)
        {
            RemoveLegacyEmptyClips(sheet, source.Document, keep, emptyBefore, timelineOwners, report);
        }

        #endregion

        #region Private Helpers - Sources

        private static Document ReadDocument(string jsonPath, SpriteSheetBaker.Report report)
        {
            Document document;
            try
            {
                document = Read(File.ReadAllText(FileUtil.GetPhysicalPath(jsonPath)));
            }
            catch (FormatException exception)
            {
                report.Error = $"JSON '{jsonPath}' 을 읽을 수 없습니다: {exception.Message}";
                return null;
            }

            if (document.Frames.Count == 0)
            {
                report.Error = $"JSON '{jsonPath}' 에 프레임이 없습니다. Aseprite 나 TexturePacker 의 JSON(Hash 또는 Array) 인지 확인하세요.";
                return null;
            }

            return document;
        }

        //== 한 장 가져오기와 같은 순서로 텍스처를 찾고 임포트 설정을 맞춘 뒤 크기를 확인합니다.
        private static Texture2D LoadDocumentTexture(string jsonPath, Document document, SpriteSheetBakeSettings settings, SpriteSheetBaker.Report report)
        {
            string texturePath = FindTexturePath(jsonPath, document.ImagePath);
            if (texturePath == null || AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath) == null)
            {
                report.Error = $"'{Path.GetFileName(jsonPath)}' 의 텍스처 '{document.ImagePath ?? "(meta.image 없음)"}' 를 찾을 수 없습니다. JSON 과 같은 폴더에 넣으세요.";
                return null;
            }

            if (SpriteSheetBaker.IsGeneratedPage(texturePath))
            {
                report.Error = $"'{texturePath}' 는 시트·타임라인·변형이 구운 텍스처라 JSON 원본의 텍스처로 쓸 수 없습니다.";
                return null;
            }

            ConfigureTexture(texturePath, document.Size, settings);
            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
            if (document.Size.x > 0 && (texture.width != document.Size.x || texture.height != document.Size.y))
            {
                report.Error = $"텍스처 '{texturePath}' 크기({texture.width}x{texture.height})가 JSON 의 크기({document.Size.x}x{document.Size.y})와 다릅니다. 임포트 최대 크기를 확인하세요.";
                return null;
            }

            return texture;
        }

        //== 문서 하나를 합친 문서 끝에 붙입니다. 태그와 슬라이스 키의 프레임 번호는 붙이기 전 프레임 수만큼 밉니다.
        private static void Append(Document merged, Document document, Texture2D texture)
        {
            int offset = merged.Frames.Count;
            foreach (Frame frame in document.Frames)
            {
                frame.Texture = texture;
                merged.Frames.Add(frame);
            }

            foreach (Tag tag in document.Tags)
            {
                merged.Tags.Add(new Tag { Name = tag.Name, From = tag.From + offset, To = tag.To + offset, Direction = tag.Direction, HasRepeat = tag.HasRepeat });
            }

            foreach (Slice slice in document.Slices)
            {
                Slice target = merged.Slices.Find(existing => existing.Name == slice.Name);
                if (target == null)
                {
                    target = new Slice { Name = slice.Name };
                    merged.Slices.Add(target);
                }

                foreach (SliceKey key in slice.Keys)
                {
                    target.Keys.Add(new SliceKey { Frame = key.Frame + offset, Bounds = key.Bounds, Pivot = key.Pivot });
                }
            }
        }

        //== 한 장 가져오기(WriteSprites)와 같은 규칙으로 프레임마다 스프라이트 영역과 피벗을 정합니다. 겹치는 이름, 크기 0, 회전, 텍스처 밖은 경고하고 건너뜁니다.
        private static void PlanSprites(JsonSource source, SpriteSheetBakeSettings settings, SpriteSheetBaker.Report report)
        {
            Document document = source.Document;
            Slice pivotSlice = document.Slices.Find(slice => string.Equals(slice.Name, PivotSliceName, StringComparison.OrdinalIgnoreCase));
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            int rotatedCount = 0;
            for (int index = 0; index < document.Frames.Count; index++)
            {
                Frame frame = document.Frames[index];
                Texture2D texture = frame.Texture;
                if (names.Contains(frame.Name))
                {
                    report.Warnings.Add($"프레임 이름 '{frame.Name}' 이 겹쳐 뒤의 것을 건너뜁니다.");
                    continue;
                }

                if (frame.Rect.width <= 0 || frame.Rect.height <= 0)
                {
                    report.Warnings.Add($"'{frame.Name}' 은 크기가 0 이라 건너뜁니다.");
                    continue;
                }

                if (frame.Rotated)
                {
                    rotatedCount++;
                    continue;
                }

                //== JSON 좌표는 왼쪽 위가 원점이고 Unity 는 왼쪽 아래가 원점이라 y 를 뒤집습니다.
                Rect rect = new Rect(frame.Rect.x, texture.height - frame.Rect.y - frame.Rect.height, frame.Rect.width, frame.Rect.height);
                if (rect.xMin < 0f || rect.yMin < 0f || rect.xMax > texture.width || rect.yMax > texture.height)
                {
                    report.Warnings.Add($"'{frame.Name}' 의 영역이 텍스처 밖이라 건너뜁니다.");
                    continue;
                }

                Vector2 pivotPixel = GetPivotPixel(frame, index, pivotSlice, settings);
                Vector2 trimOrigin = new Vector2(frame.Trim.x, frame.Source.y - frame.Trim.y - frame.Trim.height);
                Vector2 pivot = new Vector2(
                    rect.width > 0f ? (pivotPixel.x - trimOrigin.x) / rect.width : 0.5f,
                    rect.height > 0f ? (pivotPixel.y - trimOrigin.y) / rect.height : 0.5f);

                names.Add(frame.Name);
                source.Sprites.Add(new JsonSprite { FrameName = frame.Name, Index = index, Texture = texture, Rect = rect, Pivot = pivot });
            }

            if (rotatedCount > 0)
            {
                report.Warnings.Add($"회전해서 패킹된 프레임 {rotatedCount} 개를 건너뛰었습니다. 내보낼 때 회전(rotation)을 끄세요.");
            }
        }

        #endregion
    }
}
