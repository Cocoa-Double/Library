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
    /// <summary>
    /// Aseprite, TexturePacker 에서 내보낸 JSON 과 텍스처로 스프라이트 시트를 만듭니다. Hash, Array 두 형식을 모두 읽습니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 텍스처는 다시 패킹하지 않고 JSON 의 좌표 그대로 스프라이트를 만듭니다. 잘라 낸(trimmed) 프레임은 원래 크기 기준 피벗을 유지합니다.
    /// 회전해서 패킹한(rotated) 프레임은 지원하지 않으니 내보낼 때 회전을 끄세요.
    /// </para>
    /// <para>
    /// Aseprite 의 태그는 애니메이션이 됩니다. 프레임별 길이(ms)를 그대로 옮기고, 방향(forward, reverse, pingpong)과 반복 횟수(repeat 가 있으면 반복 끔)를 반영합니다.
    /// 슬라이스는 기준점이 되며, 이름이 "pivot" 인 슬라이스가 있으면 그 피벗(없으면 가운데)을 프레임 피벗으로 씁니다.
    /// 태그가 없으면(TexturePacker 포함) 이름 끝의 숫자를 뺀 앞부분이 같은 프레임끼리 애니메이션으로 묶습니다(run_01, run_02 → run).
    /// </para>
    /// <para>
    /// 다시 가져오면 이름이 같은 프레임의 다른 기준점과 스프라이트 참조를 유지합니다. 태그로 만든 애니메이션은 칸 순서와 길이를 새로 쓰되 같은 위치 칸의 이벤트는 남깁니다.
    /// 이름 묶음으로 만든 애니메이션은 이미 같은 이름이 있으면 건드리지 않습니다. Aseprite 에서 지운 슬라이스의 기준점은 직접 만든 기준점과 구분할 수 없어 남습니다.
    /// 가져오기가 만든 애니메이션 이름은 굽기 설정의 importedClips 에 남기고, 다음 가져오기에서 JSON 에서 사라진 이름의 애니메이션을 지웁니다(타임라인이 소유한 것과 직접 만든 것은 남김).
    /// 기록이 없는 예전 시트는 처음 다시 가져올 때 칸의 프레임이 모두 사라진 애니메이션만 한 번 정리합니다.
    /// </para>
    /// <para>
    /// Aseprite 의 태그와 슬라이스는 프레임 번호로 가리키므로, 내보낼 때 Split Layers, Split Tags, Ignore Empty 를 켜면 번호가 어긋납니다. 끄고 내보내세요.
    /// 슬라이스 피벗은 그 픽셀의 위쪽 모서리를 가리킵니다. TexturePacker Multipack(meta.related_multi_packs)은 함께 내보낸 JSON 을 따라가 모든 장을 가져옵니다(여러 원본 굽기 경로).
    /// </para>
    /// </remarks>
    public static partial class SpriteSheetImporter
    {
        #region Nested Types

        internal sealed class Frame
        {
            public string Name;
            public RectInt Rect;
            public bool Rotated;
            public RectInt Trim;
            public Vector2Int Source;
            public Vector2? Pivot;
            public int DurationMs = -1;

            //== 이 프레임이 든 텍스처. 여러 원본·Multipack 가져오기(ReadJsonSource)만 채웁니다.
            public Texture2D Texture;
        }

        internal sealed class Tag
        {
            public string Name;
            public int From;
            public int To;
            public string Direction;
            public bool HasRepeat;
        }

        internal sealed class SliceKey
        {
            public int Frame;
            public RectInt Bounds;
            public Vector2? Pivot;
        }

        internal sealed class Slice
        {
            public string Name;
            public readonly List<SliceKey> Keys = new List<SliceKey>();
        }

        internal sealed class Document
        {
            public string ImagePath;

            //== TexturePacker Multipack 의 meta.related_multi_packs(함께 내보낸 다른 JSON 이름).
            public readonly List<string> RelatedPacks = new List<string>();
            public Vector2Int Size;
            public readonly List<Frame> Frames = new List<Frame>();
            public readonly List<Tag> Tags = new List<Tag>();
            public readonly List<Slice> Slices = new List<Slice>();
        }

        #endregion

        #region Constants

        private const string PivotSliceName = "pivot";
        //== 이름 끝의 숫자(앞의 구분 기호 포함)만 떼어 애니메이션 묶음 이름을 만듭니다.
        private static readonly Regex TrailingNumber = new Regex(@"[ _\-.]*\d+$");

        private static readonly string[] PlatformNames = { "Standalone", "Android", "iPhone", "WebGL", "Server" };

        //== 프레임 이름 끝에서 뗄 확장자. run.01 처럼 숫자 붙은 이름이 잘리지 않도록 아는 것만 뗍니다.
        private static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".aseprite", ".ase", ".psd", ".jpg", ".jpeg", ".tga", ".gif", ".bmp", ".tif", ".tiff"
        };

        #endregion

        #region Public API

        /// <summary>JSON 옆에 "JSON이름.asset" 시트를 만들고 가져옵니다. 같은 이름이 있으면 번호를 붙입니다.</summary>
        public static SpriteSheetAsset CreateFromJson(string jsonPath)
        {
            if (string.IsNullOrEmpty(jsonPath) || !jsonPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string directory = Path.GetDirectoryName(jsonPath)?.Replace('\\', '/');
            string path = AssetDatabase.GenerateUniqueAssetPath($"{directory}/{Path.GetFileNameWithoutExtension(jsonPath)}.asset");
            SpriteSheetAsset sheet = ScriptableObject.CreateInstance<SpriteSheetAsset>();
            sheet.BakeSettings.importSource = jsonPath;
            AssetDatabase.CreateAsset(sheet, path);

            //== 실패하면 빈 시트를 남기지 않고 지운 뒤 사유를 알립니다.
            SpriteSheetBaker.Report report = Import(sheet);
            if (!report.Success)
            {
                AssetDatabase.DeleteAsset(path);
                EditorUtility.DisplayDialog("가져오기 실패", report.Error, "확인");
                return null;
            }

            return sheet;
        }

        /// <summary>
        /// 시트의 importSource JSON 에서 프레임과 애니메이션을 가져옵니다.
        /// 추가 원본이 있거나 JSON 이 TexturePacker Multipack 이면 여러 원본 굽기(SpriteSheetBaker.BakeSources)로 넘깁니다.
        /// </summary>
        public static SpriteSheetBaker.Report Import(SpriteSheetAsset sheet)
        {
            if (sheet != null && SpriteSheetBaker.ShouldBakeAsSources(sheet))
            {
                return SpriteSheetBaker.BakeSources(sheet);
            }

            SpriteSheetBaker.Report report = new SpriteSheetBaker.Report();
            try
            {
                ImportCore(sheet, report);
            }
            catch (Exception exception)
            {
                report.Success = false;
                report.Error = exception.Message;
                Debug.LogException(exception, sheet);
            }

            //== 이 시트에 결과를 넣는 타임라인과, 이 시트를 원본으로 쓰는 변형 에셋(스킨 시트)을 차례로 다시 굽습니다. 실패해도 가져오기는 성공으로 둡니다.
            if (report.Success)
            {
                SpriteSheetRebakeChain.RebakeAfter(sheet, report, true);
            }

            return report;
        }

        /// <summary>JSON, 텍스처, 설정을 요약한 값. 마지막 가져오기와 다르면 다시 가져와야 합니다.</summary>
        public static string ComputeSignature(SpriteSheetAsset sheet)
        {
            string jsonPath = sheet.BakeSettings.importSource;
            StringBuilder builder = new StringBuilder();
            builder.Append(SpriteSheetBaker.GetSettingsSignature(sheet.BakeSettings));
            builder.Append('|').Append(jsonPath).Append(':').Append(AssetDatabase.GetAssetDependencyHash(jsonPath).ToString());
            foreach (Texture2D page in sheet.Pages)
            {
                if (page != null)
                {
                    string pagePath = AssetDatabase.GetAssetPath(page);
                    builder.Append('|').Append(pagePath).Append(':').Append(AssetDatabase.GetAssetDependencyHash(pagePath).ToString());
                }
            }

            return Hash128.Compute(builder.ToString()).ToString();
        }

        #endregion

        #region Private Helpers - Import

        private static void ImportCore(SpriteSheetAsset sheet, SpriteSheetBaker.Report report)
        {
            string sheetPath = AssetDatabase.GetAssetPath(sheet);
            string jsonPath = sheet.BakeSettings.importSource;
            if (string.IsNullOrEmpty(sheetPath))
            {
                report.Error = "시트가 에셋으로 저장돼 있지 않습니다.";
                return;
            }

            if (string.IsNullOrEmpty(jsonPath) || !File.Exists(FileUtil.GetPhysicalPath(jsonPath)))
            {
                report.Error = $"JSON '{jsonPath}' 이 없습니다.";
                return;
            }

            Document document = Read(File.ReadAllText(FileUtil.GetPhysicalPath(jsonPath)));
            if (document.Frames.Count == 0)
            {
                report.Error = "JSON 에 프레임이 없습니다. Aseprite 나 TexturePacker 의 JSON(Hash 또는 Array) 인지 확인하세요.";
                return;
            }

            //== 텍스처는 JSON 의 meta.image 를 JSON 위치 기준으로 찾습니다.
            string texturePath = FindTexturePath(jsonPath, document.ImagePath);
            Texture2D texture = texturePath != null ? AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath) : null;
            if (texture == null)
            {
                report.Error = $"텍스처 '{document.ImagePath ?? "(meta.image 없음)"}' 를 찾을 수 없습니다. JSON 과 같은 폴더에 넣으세요.";
                return;
            }

            ConfigureTexture(texturePath, document.Size, sheet.BakeSettings);
            texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
            if (document.Size.x > 0 && (texture.width != document.Size.x || texture.height != document.Size.y))
            {
                report.Error = $"텍스처 크기({texture.width}x{texture.height})가 JSON 의 크기({document.Size.x}x{document.Size.y})와 다릅니다. 임포트 최대 크기를 확인하세요.";
                return;
            }

            //== 기록을 쓰기 전에 가져온 예전 시트는 이번에 한 번 빈 애니메이션을 정리합니다.
            //== 정리 대상은 이번 가져오기 전에 이미 모든 칸의 프레임이 없던 애니메이션뿐입니다(이번에 프레임 이름이 바뀌어 비게 된 것은 남김).
            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            List<string> previousImported = settings.importedClips ?? new List<string>();
            bool isLegacySheet = !settings.importedClipsTracked && !string.IsNullOrEmpty(sheet.BakedSignature);
            HashSet<SpriteClip> emptyBefore = isLegacySheet ? CollectEmptyClips(sheet) : null;

            Dictionary<string, Sprite> sprites = WriteSprites(sheet, sheetPath, texture, document, report);
            UpdateFrames(sheet, document, sprites, report);

            //== 이 시트에 결과를 넣는 타임라인 에셋은 가져오기마다 한 번만 찾습니다.
            List<SpriteTimelineAsset> timelineOwners = SpriteTimelineBaker.FindAssetsFor(sheet);
            List<string> imported = UpdateClips(sheet, document, timelineOwners, new HashSet<string>(previousImported, StringComparer.Ordinal), report);
            RemoveVanishedClips(sheet, document, previousImported, imported, timelineOwners, report);
            if (isLegacySheet)
            {
                RemoveLegacyEmptyClips(sheet, document, imported, emptyBefore, timelineOwners, report);
            }

            //== 여러 원본으로 굽던 시트면 그때 구운 이 시트의 텍스처(표시 있는 것만)를 지웁니다. 예전 JSON 시트에는 없습니다.
            SpriteSheetBaker.DeleteOwnPages(sheet);
            sheet.Pages.Clear();
            sheet.Pages.Add(texture);

            //== 이름 기록은 가져오기가 끝까지 성공할 때만 바꿉니다. 요약 값에는 들어가지 않습니다.
            settings.importedClips = imported;
            settings.importedClipsTracked = true;

            //== 한 장 가져오기이므로 Multipack 기록, 원본별 프레임 수, 빈 추가 원본의 기록을 정리합니다(요약 계산이 한 장 규칙을 쓰게).
            SpriteSheetBaker.CleanupSingleSourceRecords(sheet, report);
            sheet.BakedSignature = ComputeSignature(sheet);
            sheet.MarkDirty();
            EditorUtility.SetDirty(sheet);
            AssetDatabase.SaveAssets();

            report.Success = true;
            report.FrameCount = sprites.Count;
            report.UniqueCount = sprites.Count;
            report.PageCount = 1;
        }

        private static Dictionary<string, Sprite> WriteSprites(SpriteSheetAsset sheet, string sheetPath, Texture2D texture, Document document, SpriteSheetBaker.Report report)
        {
            Dictionary<string, Sprite> existing = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            List<Sprite> all = new List<Sprite>();
            foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(sheetPath))
            {
                if (asset is Sprite sprite)
                {
                    all.Add(sprite);
                    if (!existing.ContainsKey(sprite.name))
                    {
                        existing.Add(sprite.name, sprite);
                    }
                }
            }

            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            float pixelsPerUnit = settings.pixelsPerUnit > 0f ? settings.pixelsPerUnit : 100f;
            Dictionary<string, Sprite> result = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            HashSet<Sprite> used = new HashSet<Sprite>();
            int rotatedCount = 0;
            Slice pivotSlice = document.Slices.Find(slice => string.Equals(slice.Name, PivotSliceName, StringComparison.OrdinalIgnoreCase));

            for (int index = 0; index < document.Frames.Count; index++)
            {
                Frame frame = document.Frames[index];
                if (result.ContainsKey(frame.Name))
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
                Vector2 pivotPixel = GetPivotPixel(frame, index, pivotSlice, settings);
                Vector2 trimOrigin = new Vector2(frame.Trim.x, frame.Source.y - frame.Trim.y - frame.Trim.height);
                Vector2 pivot = new Vector2(
                    rect.width > 0f ? (pivotPixel.x - trimOrigin.x) / rect.width : 0.5f,
                    rect.height > 0f ? (pivotPixel.y - trimOrigin.y) / rect.height : 0.5f);

                if (rect.xMin < 0f || rect.yMin < 0f || rect.xMax > texture.width || rect.yMax > texture.height)
                {
                    report.Warnings.Add($"'{frame.Name}' 의 영역이 텍스처 밖이라 건너뜁니다.");
                    continue;
                }

                Sprite created = Sprite.Create(texture, rect, pivot, pixelsPerUnit, 0, SpriteMeshType.FullRect);
                string spriteName = frame.Name.Replace('/', '.');
                created.name = spriteName;
                Sprite sprite;
                if (existing.TryGetValue(spriteName, out Sprite reuse) && !used.Contains(reuse))
                {
                    //== 같은 이름은 내용만 덮어써 다른 곳의 참조가 끊기지 않게 합니다.
                    EditorUtility.CopySerialized(created, reuse);
                    reuse.name = spriteName;
                    EditorUtility.SetDirty(reuse);
                    UnityEngine.Object.DestroyImmediate(created);
                    sprite = reuse;
                }
                else
                {
                    AssetDatabase.AddObjectToAsset(created, sheet);
                    sprite = created;
                }

                used.Add(sprite);
                result.Add(frame.Name, sprite);
            }

            if (rotatedCount > 0)
            {
                report.Warnings.Add($"회전해서 패킹된 프레임 {rotatedCount} 개를 건너뛰었습니다. 내보낼 때 회전(rotation)을 끄세요.");
            }

            foreach (Sprite sprite in all)
            {
                if (!used.Contains(sprite))
                {
                    UnityEngine.Object.DestroyImmediate(sprite, true);
                }
            }

            return result;
        }

        //== 원래 이미지(잘라 내기 전) 기준 피벗 위치(픽셀, 왼쪽 아래 원점).
        private static Vector2 GetPivotPixel(Frame frame, int index, Slice pivotSlice, SpriteSheetBakeSettings settings)
        {
            Vector2 size = frame.Source;
            switch (settings.pivotMode)
            {
                case SpritePivotMode.Center:
                    return size * 0.5f;
                case SpritePivotMode.BottomCenter:
                    return new Vector2(size.x * 0.5f, 0f);
                case SpritePivotMode.Custom:
                    return Vector2.Scale(settings.customPivot, size);
            }

            SliceKey key = pivotSlice != null ? FindKey(pivotSlice, index) : null;
            if (key != null)
            {
                return SlicePoint(key, frame);
            }

            //== JSON 의 피벗은 원래 이미지 기준 비율이며 위쪽이 0 입니다.
            if (frame.Pivot.HasValue)
            {
                return new Vector2(frame.Pivot.Value.x * size.x, (1f - frame.Pivot.Value.y) * size.y);
            }

            return size * 0.5f;
        }

        //== 슬라이스 키의 피벗(없으면 영역 가운데)을 원래 이미지 기준 왼쪽 아래 원점 픽셀 위치로 바꿉니다.
        private static Vector2 SlicePoint(SliceKey key, Frame frame)
        {
            Vector2 local = key.Pivot ?? new Vector2(key.Bounds.width * 0.5f, key.Bounds.height * 0.5f);
            return new Vector2(key.Bounds.x + local.x, frame.Source.y - (key.Bounds.y + local.y));
        }

        //== Aseprite 슬라이스 키는 그 프레임부터 다음 키 전까지 적용됩니다.
        private static SliceKey FindKey(Slice slice, int frameIndex)
        {
            SliceKey found = null;
            foreach (SliceKey key in slice.Keys)
            {
                if (key.Frame <= frameIndex && (found == null || key.Frame >= found.Frame))
                {
                    found = key;
                }
            }

            return found;
        }

        //== 다른 에셋(타임라인)이 넣은 프레임은 다시 만든 프레임 뒤에 그대로 둡니다.
        private static void UpdateFrames(SpriteSheetAsset sheet, Document document, Dictionary<string, Sprite> sprites, SpriteSheetBaker.Report report)
        {
            List<SpriteFrame> external = SpriteSheetBaker.TakeExternalFrames(sheet);
            Dictionary<string, SpriteFrame> previous = new Dictionary<string, SpriteFrame>(StringComparer.Ordinal);
            foreach (SpriteFrame frame in sheet.Frames)
            {
                if (frame != null && !string.IsNullOrEmpty(frame.name) && !previous.ContainsKey(frame.name) && !external.Contains(frame))
                {
                    previous.Add(frame.name, frame);
                }
            }

            Slice pivotSlice = document.Slices.Find(slice => string.Equals(slice.Name, PivotSliceName, StringComparison.OrdinalIgnoreCase));
            List<SpriteFrame> frames = new List<SpriteFrame>();
            HashSet<string> added = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < document.Frames.Count; index++)
            {
                Frame source = document.Frames[index];
                if (!sprites.TryGetValue(source.Name, out Sprite sprite) || !added.Add(source.Name))
                {
                    continue;
                }

                SpriteFrame frame = new SpriteFrame { name = source.Name, sprite = sprite };
                if (previous.TryGetValue(source.Name, out SpriteFrame old))
                {
                    frame.sockets = old.sockets ?? new List<SpriteSocket>();
                    previous.Remove(source.Name);
                }
                else
                {
                    report.Added.Add(source.Name);
                }

                //== 슬라이스를 기준점으로 옮깁니다. 같은 이름의 기준점은 새 값으로 바꾸고, 직접 만든 다른 기준점은 남깁니다.
                Vector2 pivotPixel = GetPivotPixel(source, index, pivotSlice, sheet.BakeSettings);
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

                    Vector2 position = SlicePoint(key, source) - pivotPixel;
                    SpriteSocket socket = frame.FindSocket(slice.Name);
                    if (socket == null)
                    {
                        socket = new SpriteSocket { name = slice.Name };
                        frame.sockets.Add(socket);
                    }

                    socket.position = position;
                }

                frames.Add(frame);
            }

            report.Removed.AddRange(previous.Keys);
            SpriteSheetBaker.AppendExternalFrames(frames, external, report);
            sheet.Frames.Clear();
            sheet.Frames.AddRange(frames);

            //== 이름으로 찾는 캐시를 비워 바로 뒤의 애니메이션 갱신이 새 프레임 목록을 보게 합니다.
            sheet.MarkDirty();
        }

        //== 애니메이션을 만들거나 고치고, 이번에 가져오기가 만든(또는 이어서 맡은) 애니메이션 이름을 돌려줍니다.
        //== 태그: 적용한 태그 이름. 이름 묶음: 새로 만든 묶음과, 이미 있어 건너뛴 묶음 중 전에도 가져오기가 만든 이름.
        private static List<string> UpdateClips(SpriteSheetAsset sheet, Document document, List<SpriteTimelineAsset> timelineOwners, HashSet<string> previousImported, SpriteSheetBaker.Report report)
        {
            List<string> imported = new List<string>();
            HashSet<string> importedSet = new HashSet<string>(StringComparer.Ordinal);
            if (document.Tags.Count > 0)
            {
                foreach (Tag tag in document.Tags)
                {
                    WarnTimelineNameConflict(tag.Name, timelineOwners, report);

                    //== 프레임을 못 만들어 건너뛴 태그도 전에 가져오기가 만든 이름이면 계속 기록합니다.
                    bool isApplied = ApplyTag(sheet, document, tag, timelineOwners, report);
                    if ((isApplied || previousImported.Contains(tag.Name)) && importedSet.Add(tag.Name))
                    {
                        imported.Add(tag.Name);
                    }
                }

                return imported;
            }

            //== 태그가 없으면 이름 끝의 숫자만 뺀 앞부분(폴더 경로 포함)으로 묶습니다. hero/run_01 과 enemy/run_01, attack1_01 과 attack2_01 은 따로 묶입니다.
            //== 이미 같은 이름의 애니메이션이 있으면 건드리지 않습니다.
            Dictionary<string, Frame> frameByName = new Dictionary<string, Frame>(StringComparer.Ordinal);
            foreach (Frame frame in document.Frames)
            {
                if (!frameByName.ContainsKey(frame.Name))
                {
                    frameByName.Add(frame.Name, frame);
                }
            }

            Dictionary<string, List<string>> groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            List<string> order = new List<string>();
            foreach (SpriteFrame frame in sheet.Frames)
            {
                //== 다른 에셋(타임라인)이 넣은 프레임은 묶지 않습니다.
                if (!frameByName.ContainsKey(frame.name))
                {
                    continue;
                }

                string key = TrailingNumber.Replace(frame.name, string.Empty);
                string group = key.Length > 0 ? key.Replace('/', '_') : "new";
                if (!groups.TryGetValue(group, out List<string> names))
                {
                    names = new List<string>();
                    groups.Add(group, names);
                    order.Add(group);
                }

                names.Add(frame.name);
            }

            foreach (string group in order)
            {
                List<string> names = groups[group];
                if (names.Count < 2)
                {
                    continue;
                }

                //== 이미 있는 애니메이션은 건드리지 않습니다. 전에도 가져오기가 만든 이름이면 계속 가져오기의 것으로 둡니다(직접 만든 같은 이름은 맡지 않음).
                if (sheet.FindClip(group) != null)
                {
                    if (previousImported.Contains(group) && importedSet.Add(group))
                    {
                        imported.Add(group);
                    }

                    continue;
                }

                names.Sort(NaturalStringComparer.Instance);

                //== Aseprite 처럼 프레임 길이(ms)가 있으면 태그와 같은 방식으로 FPS 와 칸 길이를 정합니다.
                List<Frame> sources = names.ConvertAll(name => frameByName.TryGetValue(name, out Frame found) ? found : new Frame { Name = name });
                int baseMs = MostCommonDuration(sources);
                SpriteClip clip = new SpriteClip { name = group, fps = baseMs > 0 ? 1000f / baseMs : 0f, loop = true };
                foreach (Frame source in sources)
                {
                    clip.frames.Add(new SpriteClipFrame { frame = source.Name, duration = baseMs > 0 && source.DurationMs > 0 ? (float)source.DurationMs / baseMs : 1f });
                }

                sheet.Clips.Add(clip);
                if (importedSet.Add(group))
                {
                    imported.Add(group);
                }

                report.Warnings.Add($"애니메이션 '{group}' 을 이름 묶음으로 만들었습니다({names.Count} 칸).");
            }

            return imported;
        }

        //== 태그 이름이 이 시트의 타임라인 에셋에 있는 타임라인 이름과 같으면(굽기 전이라 소유가 없어도) 미리 알립니다. 이미 그 에셋의 결과면 ReleaseClipName 이 따로 알립니다.
        private static void WarnTimelineNameConflict(string tagName, List<SpriteTimelineAsset> timelineOwners, SpriteSheetBaker.Report report)
        {
            foreach (SpriteTimelineAsset asset in timelineOwners)
            {
                if (asset == null || asset.OwnsClip(tagName))
                {
                    continue;
                }

                foreach (SpriteTimeline timeline in asset.Timelines)
                {
                    if (timeline != null && timeline.name == tagName)
                    {
                        report.Warnings.Add($"태그 '{tagName}' 가 타임라인 에셋 '{asset.name}' 의 타임라인 이름과 같습니다. 그 타임라인은 굽지 못합니다. 재료 태그 이름에 _base, _body 같은 꼬리말을 붙이세요.");
                        break;
                    }
                }
            }
        }

        //== 전에 가져오기가 만들었고 이번에는 만들지 않은 이름의 애니메이션을 지웁니다. JSON 에 아직 있는 태그(프레임을 못 만들어 건너뛴 것), 타임라인이 소유한 것은 남깁니다.
        private static void RemoveVanishedClips(SpriteSheetAsset sheet, Document document, List<string> previousImported, List<string> imported, List<SpriteTimelineAsset> timelineOwners, SpriteSheetBaker.Report report)
        {
            if (previousImported.Count == 0)
            {
                return;
            }

            HashSet<string> keep = new HashSet<string>(imported, StringComparer.Ordinal);
            foreach (Tag tag in document.Tags)
            {
                keep.Add(tag.Name);
            }

            bool isTagged = document.Tags.Count > 0;
            foreach (string name in previousImported)
            {
                if (string.IsNullOrEmpty(name) || keep.Contains(name) || IsOwnedByTimeline(timelineOwners, name))
                {
                    continue;
                }

                SpriteClip clip = sheet.FindClip(name);
                if (clip == null)
                {
                    continue;
                }

                //== 같은 이름이 여러 개면 어느 것이 가져오기의 것인지 알 수 없어 지우지 않습니다.
                if (CountClips(sheet, name) > 1)
                {
                    report.Warnings.Add($"'{name}' 이 JSON 에서 사라졌지만 같은 이름의 애니메이션이 여러 개라 지우지 않았습니다. 시트 편집 창에서 정리하세요.");
                    continue;
                }

                sheet.Clips.Remove(clip);
                sheet.MarkDirty();
                report.Warnings.Add(isTagged
                    ? $"태그 '{name}' 가 JSON 에서 사라져 애니메이션을 지웠습니다. 씬·코드에서 이 이름을 쓰고 있으면 고치세요."
                    : $"이름 묶음 '{name}' 이 JSON 에서 사라져 애니메이션을 지웠습니다. 씬·코드에서 이 이름을 쓰고 있으면 고치세요.");
            }
        }

        //== 기록이 없는 예전 시트를 처음 다시 가져올 때 한 번: 태그에 없고, 타임라인 소유도 아니고, 칸이 하나 이상인데 모든 칸의 프레임이 시트에 없는 애니메이션을 지웁니다.
        //== 칸이 하나라도 살아 있거나 칸이 없는(새로 만든 빈) 애니메이션은 직접 만든 것일 수 있어 남깁니다.
        private static void RemoveLegacyEmptyClips(SpriteSheetAsset sheet, Document document, List<string> imported, HashSet<SpriteClip> emptyBefore, List<SpriteTimelineAsset> timelineOwners, SpriteSheetBaker.Report report)
        {
            HashSet<string> keep = new HashSet<string>(imported, StringComparer.Ordinal);
            foreach (Tag tag in document.Tags)
            {
                keep.Add(tag.Name);
            }

            for (int i = sheet.Clips.Count - 1; i >= 0; i--)
            {
                SpriteClip clip = sheet.Clips[i];
                if (clip == null || string.IsNullOrEmpty(clip.name) || !emptyBefore.Contains(clip) || keep.Contains(clip.name) || IsOwnedByTimeline(timelineOwners, clip.name) || !HasOnlyMissingFrames(sheet, clip))
                {
                    continue;
                }

                if (CountClips(sheet, clip.name) > 1)
                {
                    report.Warnings.Add($"빈 애니메이션 '{clip.name}' 과 같은 이름의 애니메이션이 여러 개라 지우지 않았습니다. 시트 편집 창에서 정리하세요.");
                    continue;
                }

                sheet.Clips.RemoveAt(i);
                report.Warnings.Add($"애니메이션 '{clip.name}' 의 칸이 모두 시트에 없는 프레임이라 지웠습니다(예전 태그로 만든 애니메이션 정리). 씬·코드에서 이 이름을 쓰고 있으면 고치세요.");
            }

            sheet.MarkDirty();
        }

        //== 지금(프레임 목록을 바꾸기 전) 모든 칸의 프레임이 시트에 없는 애니메이션.
        private static HashSet<SpriteClip> CollectEmptyClips(SpriteSheetAsset sheet)
        {
            sheet.MarkDirty();
            HashSet<SpriteClip> empty = new HashSet<SpriteClip>();
            foreach (SpriteClip clip in sheet.Clips)
            {
                if (HasOnlyMissingFrames(sheet, clip))
                {
                    empty.Add(clip);
                }
            }

            return empty;
        }

        private static int CountClips(SpriteSheetAsset sheet, string name)
        {
            int count = 0;
            foreach (SpriteClip clip in sheet.Clips)
            {
                if (clip != null && clip.name == name)
                {
                    count++;
                }
            }

            return count;
        }

        //== 칸이 하나 이상이고 모든 칸의 프레임이 시트에 없는지.
        internal static bool HasOnlyMissingFrames(SpriteSheetAsset sheet, SpriteClip clip)
        {
            if (clip?.frames == null || clip.frames.Count == 0)
            {
                return false;
            }

            foreach (SpriteClipFrame clipFrame in clip.frames)
            {
                if (clipFrame != null && sheet.FindFrameIndex(clipFrame.frame) >= 0)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsOwnedByTimeline(List<SpriteTimelineAsset> timelineOwners, string clipName)
        {
            foreach (SpriteTimelineAsset asset in timelineOwners)
            {
                if (asset != null && asset.OwnsClip(clipName))
                {
                    return true;
                }
            }

            return false;
        }

        //== 태그 하나를 애니메이션으로 옮깁니다. 가장 흔한 프레임 길이를 1 칸으로 보고 FPS 를 정합니다. 프레임을 하나도 못 만들어 건너뛰면 false.
        private static bool ApplyTag(SpriteSheetAsset sheet, Document document, Tag tag, List<SpriteTimelineAsset> timelineOwners, SpriteSheetBaker.Report report)
        {
            int from = Mathf.Clamp(Mathf.Min(tag.From, tag.To), 0, document.Frames.Count - 1);
            int to = Mathf.Clamp(Mathf.Max(tag.From, tag.To), 0, document.Frames.Count - 1);
            List<Frame> frames = document.Frames.GetRange(from, to - from + 1);
            //== 회전이나 크기 0 으로 건너뛴 프레임은 칸에서 뺍니다.
            frames.RemoveAll(frame => sheet.FindFrameIndex(frame.Name) < 0);
            if (frames.Count == 0)
            {
                report.Warnings.Add($"태그 '{tag.Name}' 의 프레임을 하나도 만들지 못해 건너뜁니다.");
                return false;
            }

            string direction = (tag.Direction ?? "forward").ToLowerInvariant();
            if (direction == "reverse" || direction == "pingpong_reverse")
            {
                frames.Reverse();
            }

            int baseMs = MostCommonDuration(frames);
            SpriteClip clip = sheet.FindClip(tag.Name);

            //== 타임라인이 만든 같은 이름의 애니메이션에 태그를 적용할 때는 그 타임라인의 소유를 풀고, 칸 이벤트를 물려받지 않고 새로 만듭니다.
            bool fromTimeline = clip != null && SpriteTimelineBaker.ReleaseClipName(timelineOwners, tag.Name, report);
            if (clip == null)
            {
                clip = new SpriteClip { name = tag.Name, loop = true };
                sheet.Clips.Add(clip);
            }

            clip.fps = baseMs > 0 ? 1000f / baseMs : 0f;
            clip.pingPong = direction.StartsWith("pingpong", StringComparison.Ordinal);

            //== Aseprite 에서 반복 횟수(repeat)를 정하면 반복하지 않는 애니메이션, 없으면 반복 애니메이션으로 봅니다.
            clip.loop = !tag.HasRepeat;

            //== 같은 위치의 칸에 있던 이벤트는 남깁니다.
            List<SpriteClipFrame> previous = !fromTimeline && clip.frames != null ? clip.frames : new List<SpriteClipFrame>();
            List<SpriteClipFrame> rebuilt = new List<SpriteClipFrame>(frames.Count);
            for (int i = 0; i < frames.Count; i++)
            {
                Frame frame = frames[i];
                SpriteClipFrame clipFrame = new SpriteClipFrame
                {
                    frame = frame.Name,
                    duration = baseMs > 0 && frame.DurationMs > 0 ? (float)frame.DurationMs / baseMs : 1f,
                };

                if (i < previous.Count && previous[i]?.events != null)
                {
                    clipFrame.events = previous[i].events;
                }

                rebuilt.Add(clipFrame);
            }

            clip.frames = rebuilt;
            if (previous.Count > frames.Count)
            {
                report.Warnings.Add($"애니메이션 '{tag.Name}' 의 칸이 {previous.Count} 개에서 {frames.Count} 개로 줄어 뒤쪽 칸의 이벤트가 사라졌습니다.");
            }

            return true;
        }

        private static int MostCommonDuration(List<Frame> frames)
        {
            List<int> durations = new List<int>(frames.Count);
            foreach (Frame frame in frames)
            {
                durations.Add(frame.DurationMs);
            }

            return ChooseBaseMs(durations);
        }

        /// <summary>
        /// 칸 길이(ms) 목록에서 1 칸으로 볼 길이를 고릅니다. 0 이하는 빼며, 하나도 없으면 -1.
        /// 가장 흔한 길이(같으면 짧은 쪽)를 쓰되, 가장 짧은 칸이 그 1/100 보다 짧으면(재생 시 칸 길이가 1/100 프레임 아래로 줄지 않아 늘어남) 모든 길이의 최대공약수를 씁니다.
        /// 타임라인 굽기도 같은 규칙을 씁니다.
        /// </summary>
        internal static int ChooseBaseMs(List<int> durations)
        {
            Dictionary<int, int> counts = new Dictionary<int, int>();
            int best = -1;
            int bestCount = 0;
            int min = int.MaxValue;
            int gcd = 0;
            foreach (int duration in durations)
            {
                if (duration <= 0)
                {
                    continue;
                }

                min = Math.Min(min, duration);
                gcd = Gcd(gcd, duration);
                counts.TryGetValue(duration, out int count);
                count++;
                counts[duration] = count;
                if (count > bestCount || (count == bestCount && duration < best))
                {
                    best = duration;
                    bestCount = count;
                }
            }

            if (best > 0 && (long)min * 100 < best)
            {
                best = gcd >= 1 ? gcd : Math.Min(best, min * 100);
            }

            return best;
        }

        private static int Gcd(int a, int b)
        {
            while (b != 0)
            {
                int t = a % b;
                a = b;
                b = t;
            }

            return a;
        }

        private static void ConfigureTexture(string texturePath, Vector2Int size, SpriteSheetBakeSettings settings)
        {
            if (!(AssetImporter.GetAtPath(texturePath) is TextureImporter importer))
            {
                return;
            }

            //== 좌표가 어긋나지 않게 필요한 설정만 맞추고, 압축 등 나머지는 그대로 둡니다.
            bool changed = false;
            if (importer.mipmapEnabled)
            {
                importer.mipmapEnabled = false;
                changed = true;
            }

            if (importer.npotScale != TextureImporterNPOTScale.None)
            {
                importer.npotScale = TextureImporterNPOTScale.None;
                changed = true;
            }

            if (importer.wrapMode != TextureWrapMode.Clamp)
            {
                importer.wrapMode = TextureWrapMode.Clamp;
                changed = true;
            }

            if (importer.filterMode != settings.filterMode)
            {
                importer.filterMode = settings.filterMode;
                changed = true;
            }

            int required = Mathf.NextPowerOfTwo(Mathf.Max(size.x, size.y, 32));
            if (importer.maxTextureSize < required)
            {
                importer.maxTextureSize = required;
                changed = true;
            }

            foreach (string platform in PlatformNames)
            {
                TextureImporterPlatformSettings platformSettings = importer.GetPlatformTextureSettings(platform);
                if (platformSettings.overridden && platformSettings.maxTextureSize < required)
                {
                    platformSettings.maxTextureSize = required;
                    importer.SetPlatformTextureSettings(platformSettings);
                    changed = true;
                }
            }

            if (changed)
            {
                importer.SaveAndReimport();
            }
        }

        #endregion

        #region Private Helpers - Read

        private static Document Read(string text)
        {
            if (!(MiniJson.Parse(text) is MiniJson.JsonObject root))
            {
                throw new FormatException("JSON 최상위가 객체가 아닙니다.");
            }

            Document document = new Document();
            object frames = root.Get("frames");
            if (frames is List<object> array)
            {
                foreach (object item in array)
                {
                    if (item is MiniJson.JsonObject entry)
                    {
                        document.Frames.Add(ReadFrame(entry.GetString("filename"), entry));
                    }
                }
            }
            else if (frames is MiniJson.JsonObject hash)
            {
                foreach (KeyValuePair<string, object> pair in hash)
                {
                    if (pair.Value is MiniJson.JsonObject entry)
                    {
                        document.Frames.Add(ReadFrame(pair.Key, entry));
                    }
                }
            }

            MiniJson.JsonObject meta = root.GetObject("meta");
            if (meta != null)
            {
                document.ImagePath = meta.GetString("image");
                MiniJson.JsonObject size = meta.GetObject("size");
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

        private static Frame ReadFrame(string name, MiniJson.JsonObject entry)
        {
            Frame frame = new Frame { Name = CleanName(name) };
            frame.Rect = ReadRect(entry.GetObject("frame"));
            frame.Rotated = entry.GetBool("rotated");
            MiniJson.JsonObject sourceSize = entry.GetObject("sourceSize");
            frame.Source = sourceSize != null
                ? new Vector2Int((int)sourceSize.GetNumber("w"), (int)sourceSize.GetNumber("h"))
                : new Vector2Int(frame.Rect.width, frame.Rect.height);
            //== spriteSourceSize 가 있으면 잘라 낸 영역으로 씁니다(Aseprite 는 trimmed 가 false 여도 넣습니다). 없으면 원래 이미지 전체입니다.
            MiniJson.JsonObject spriteSourceSize = entry.GetObject("spriteSourceSize");
            frame.Trim = spriteSourceSize != null ? ReadRect(spriteSourceSize) : new RectInt(0, 0, frame.Source.x, frame.Source.y);

            //== TexturePacker 의 PixiJS 형식은 pivot 대신 anchor 로 씁니다.
            MiniJson.JsonObject pivot = entry.GetObject("pivot") ?? entry.GetObject("anchor");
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

        private static void ReadTags(MiniJson.JsonObject meta, Document document)
        {
            List<object> tags = meta.GetArray("frameTags");
            if (tags == null)
            {
                return;
            }

            foreach (object item in tags)
            {
                if (!(item is MiniJson.JsonObject entry) || string.IsNullOrEmpty(entry.GetString("name")))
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

        private static void ReadSlices(MiniJson.JsonObject meta, Document document)
        {
            List<object> slices = meta.GetArray("slices");
            if (slices == null)
            {
                return;
            }

            foreach (object item in slices)
            {
                if (!(item is MiniJson.JsonObject entry) || string.IsNullOrEmpty(entry.GetString("name")))
                {
                    continue;
                }

                Slice slice = new Slice { Name = entry.GetString("name") };
                List<object> keys = entry.GetArray("keys");
                if (keys != null)
                {
                    foreach (object keyItem in keys)
                    {
                        if (!(keyItem is MiniJson.JsonObject keyEntry))
                        {
                            continue;
                        }

                        SliceKey key = new SliceKey
                        {
                            Frame = (int)keyEntry.GetNumber("frame"),
                            Bounds = ReadRect(keyEntry.GetObject("bounds")),
                        };

                        MiniJson.JsonObject pivot = keyEntry.GetObject("pivot");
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

        private static RectInt ReadRect(MiniJson.JsonObject rect)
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
                candidates.Add(NormalizeAssetPath($"{jsonDirectory}/{image}"));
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

        //== "a/b/../c" 같은 상대 경로를 정리합니다.
        private static string NormalizeAssetPath(string path)
        {
            List<string> parts = new List<string>();
            foreach (string part in path.Replace('\\', '/').Split('/'))
            {
                if (part == "..")
                {
                    if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }
                else if (part.Length > 0 && part != ".")
                {
                    parts.Add(part);
                }
            }

            return string.Join("/", parts);
        }

        #endregion
    }
}
