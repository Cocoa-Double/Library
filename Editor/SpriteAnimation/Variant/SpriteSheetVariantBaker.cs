using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 변형 에셋(SpriteSheetVariantAsset)을 구워 결과 시트를 만듭니다. 원본 시트의 프레임 그림에 색 바꾸기 규칙을 적용하고, 프레임·애니메이션은 이름과 피벗, 기준점, 길이, 이벤트를 그대로 옮깁니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 배치: 원본 텍스처 한 장마다 같은 크기의 결과 텍스처를 한 장 만들고, 프레임은 원본과 같은 자리(같은 사각형)에 씁니다. 그래서 크기와 피벗이 원본과 픽셀 단위로 같습니다.
    /// 원본에서 중복 제거로 한 그림을 여러 프레임이 함께 쓰는데 규칙(프레임 이름 패턴)에 따라 결과가 달라지면, 다른 결과는 끝에 붙는 덧붙임 텍스처에 따로 담습니다.
    /// </para>
    /// <para>
    /// 소유: 결과 프레임의 스프라이트는 이 변형 에셋의 하위 에셋이고, 결과 애니메이션은 소유 목록(이름)으로 확인합니다. 다시 구울 때 이 변형이 넣은 것만 바꾸고,
    /// 결과 시트의 다른 프레임·애니메이션(손으로 더한 것 등)은 그대로 둡니다. 텍스처는 임포터 userData 의 "cocoalib.variant:에셋GUID" 표시가 있어야 이 에셋의 것입니다.
    /// 에셋을 복제하면 GUID 가 달라 물려받은 소유 기록을 버립니다.
    /// </para>
    /// <para>
    /// 결과 텍스처의 임포트 설정(필터, 압축, sRGB, 알파 투명, 플랫폼별 형식)은 원본 텍스처와 같게 맞추며, 굽을 때마다 다시 맞춥니다. 결과 시트에는 원본 시트의 그리기 설정(필터, PPU, 도트)만 옮깁니다(원본 경로는 옮기지 않음).
    /// </para>
    /// <para>
    /// 자동 다시 굽기: 원본 시트가 구워지거나 가져와지면(SpriteSheetRebakeChain) 한 번이라도 구운 변형 에셋 중 낡은 것을 다시 굽습니다.
    /// 원본 시트의 타임라인을 다시 구워도(SpriteTimelineBaker.Bake) 같은 연쇄로 이어서 다시 굽습니다. 결과 시트를 원본으로 쓰는 변형이 또 있으면 그것도 차례로 굽습니다.
    /// 요약에는 원본 텍스처의 의존 해시(파일 내용과 임포트 설정)가 들어가므로 텍스처만 바뀌어도 낡은 것으로 봅니다.
    /// </para>
    /// <para>
    /// 굽기는 Undo 로 되돌리지 않습니다. 성공하면 변형 에셋과 결과 시트의 Undo 기록을 지웁니다.
    /// </para>
    /// </remarks>
    public static class SpriteSheetVariantBaker
    {
        #region Nested Types

        private sealed class BakeException : Exception
        {
            public BakeException(string message) : base(message)
            {
            }
        }

        private sealed class TexturePixels
        {
            public Color32[] Pixels;
            public int Width;
            public int Height;
        }

        //== 원본 텍스처 한 장에 대응하는 결과 텍스처.
        private sealed class PageBuild
        {
            public Texture2D Source;
            public string SourcePath;
            public Color32[] Pixels;
            public int Width;
            public int Height;
        }

        //== 결과 스프라이트 하나가 놓일 자리. 같은 자리·같은 결과를 쓰는 프레임은 스프라이트를 함께 씁니다.
        private sealed class Slot
        {
            public int Page;
            public RectInt Rect;
            public Color32[] Pixels;
            public Vector2 Pivot;
            public float PixelsPerUnit;
            public Vector4 Border;
            public string SpriteName;
            public Sprite Sprite;
        }

        //== 덧붙임 텍스처에 놓을 그림(같은 자리를 다른 결과가 먼저 차지했을 때).
        private sealed class Overflow
        {
            public Slot Slot;
            public int Width;
            public int Height;
        }

        #endregion

        #region Constants

        /// <summary>변형 에셋이 구운 텍스처 임포터의 userData 에 붙는 표시 앞부분. 뒤에 변형 에셋 GUID 가 붙습니다.</summary>
        internal const string PageStampPrefix = "cocoalib.variant:";

        //== 덧붙임 텍스처 한 장의 최대 너비·높이.
        private const int MaxOverflowSize = 4096;

        private static readonly string[] PlatformNames = { "Standalone", "Android", "iPhone", "WebGL", "Server" };

        #endregion

        #region Static Fields

        private static List<SpriteSheetVariantAsset> _allAssets;
        private static int _allAssetGuidCount = -1;
        private static bool _isRebaking;

        #endregion

        #region Public API - Query

        /// <summary>이 시트를 원본으로 쓰는 변형 에셋(경로 순).</summary>
        public static List<SpriteSheetVariantAsset> FindVariantsOf(SpriteSheetAsset source)
        {
            return FindVariantsOf(source, false);
        }

        //== verify 면 캐시를 프로젝트 검색 결과 수와 맞춰 봅니다(같은 갱신 안에서 방금 만든 에셋처럼 후처리기 알림 전인 경우). 자동 다시 굽기처럼 드문 경로만 씁니다.
        private static List<SpriteSheetVariantAsset> FindVariantsOf(SpriteSheetAsset source, bool verify)
        {
            List<SpriteSheetVariantAsset> result = new List<SpriteSheetVariantAsset>();
            if (source == null)
            {
                return result;
            }

            foreach (SpriteSheetVariantAsset variant in GetAllAssets(verify))
            {
                if (variant != null && variant.Source == source)
                {
                    result.Add(variant);
                }
            }

            return result;
        }

        /// <summary>이 시트를 결과 시트로 쓰는 변형 에셋. 없으면 null. 여럿이면 경로 순 첫 번째입니다(굽기는 둘 이상을 막습니다).</summary>
        public static SpriteSheetVariantAsset FindProducer(SpriteSheetAsset output)
        {
            if (output == null)
            {
                return null;
            }

            foreach (SpriteSheetVariantAsset variant in GetAllAssets())
            {
                if (variant != null && variant.Output == output)
                {
                    return variant;
                }
            }

            return null;
        }

        /// <summary>변형 에셋이 구운 텍스처인지(임포터 userData 표시).</summary>
        public static bool IsVariantPage(string texturePath)
        {
            return AssetImporter.GetAtPath(texturePath) is TextureImporter importer
                && importer.userData != null
                && importer.userData.StartsWith(PageStampPrefix, StringComparison.Ordinal);
        }

        /// <summary>설정의 문제. 없으면 null. 원본·결과가 없거나 같거나, 결과 시트가 자기 원본을 가진 시트이거나, 다른 변형의 결과이거나, 원본을 따라가면 결과로 돌아오는 순환이면 굽지 않습니다.</summary>
        public static string Validate(SpriteSheetVariantAsset variant)
        {
            if (variant == null)
            {
                return "변형 에셋이 비어 있습니다.";
            }

            if (string.IsNullOrEmpty(AssetDatabase.GetAssetPath(variant)))
            {
                return "변형 에셋이 에셋으로 저장돼 있지 않습니다.";
            }

            SpriteSheetAsset source = variant.Source;
            SpriteSheetAsset output = variant.Output;
            if (source == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(source)))
            {
                return "원본 시트를 지정하세요.";
            }

            if (output == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(output)))
            {
                return "결과 시트를 지정하세요. '결과 시트 만들기' 로 만들 수 있습니다.";
            }

            if (output == source)
            {
                return "결과 시트가 원본 시트와 같습니다.";
            }

            if (SpriteSheetBaker.GetSourceKind(output) != SpriteSheetSourceKind.None)
            {
                return $"결과 시트 '{output.name}' 는 자기 원본(폴더·JSON·이미지)을 가진 시트라, 다시 구우면 결과가 덮입니다. 빈 시트를 결과로 쓰세요.";
            }

            foreach (SpriteSheetVariantAsset other in GetAllAssets())
            {
                if (other != null && other != variant && other.Output == output)
                {
                    return $"결과 시트 '{output.name}' 를 다른 변형 에셋 '{other.name}' 도 씁니다. 변형마다 결과 시트가 달라야 합니다.";
                }
            }

            //== 원본을 만든 변형을 거슬러 올라가며 결과 시트가 나오면 순환입니다.
            SpriteSheetAsset walk = source;
            for (int depth = 0; depth < SpriteSheetRebakeChain.MaxVariantSourceDepth && walk != null; depth++)
            {
                if (walk == output)
                {
                    return "원본 시트가 이 결과 시트에서 만들어진 시트라 순환합니다.";
                }

                SpriteSheetVariantAsset producer = FindProducer(walk);
                walk = producer != null ? producer.Source : null;
            }

            return null;
        }

        /// <summary>규칙, 원본 프레임·애니메이션, 원본 텍스처 내용을 요약한 값. 마지막 굽기와 다르면 다시 구워야 합니다.</summary>
        public static string ComputeSignature(SpriteSheetVariantAsset variant)
        {
            StringBuilder builder = new StringBuilder("v1");
            builder.Append("|inc:").Append(variant.IncludeTimelineOutputs ? '1' : '0');
            foreach (SpriteColorSwapRule rule in variant.ColorRules)
            {
                builder.Append("|R").Append(rule != null ? JsonUtility.ToJson(rule) : "null");
            }

            SpriteSheetAsset output = variant.Output;
            builder.Append("|out:").Append(output != null ? AssetDatabase.GetAssetPath(output) : "null");
            SpriteSheetAsset source = variant.Source;
            if (source == null)
            {
                builder.Append("|src:null");
                return Hash128.Compute(builder.ToString()).ToString();
            }

            builder.Append("|src:").Append(AssetDatabase.GetAssetPath(source));
            builder.Append('|').Append(source.BakedSignature);
            builder.Append('|').Append(FormatFloat(source.DefaultFps));
            SpriteSheetBakeSettings settings = source.BakeSettings;
            builder.Append("|draw:").Append(settings.filterMode).Append(',').Append(FormatFloat(settings.pixelsPerUnit)).Append(',').Append(settings.pixelArt ? '1' : '0');

            //== 요약은 목록을 직접 훑으므로 시트의 이름 캐시(재생용 시간표 포함)를 비우지 않습니다. 플레이 중 인스펙터가 불러도 재생에 영향이 없습니다.
            List<SpriteTimelineAsset> timelineOwners = variant.IncludeTimelineOutputs ? null : SpriteTimelineBaker.FindAssetsFor(source);
            List<string> texturePaths = new List<string>();
            HashSet<string> excludedFrames = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteFrame frame in CollectFrames(source, timelineOwners, excludedFrames))
            {
                builder.Append("|F").Append(frame.name).Append(':');
                Sprite sprite = frame.sprite;
                if (sprite == null)
                {
                    builder.Append("nosprite");
                }
                else
                {
                    Rect rect = sprite.rect;
                    builder.Append(FormatFloat(rect.x)).Append(',').Append(FormatFloat(rect.y)).Append(',')
                        .Append(FormatFloat(rect.width)).Append(',').Append(FormatFloat(rect.height)).Append(',')
                        .Append(FormatFloat(sprite.pivot.x)).Append(',').Append(FormatFloat(sprite.pivot.y)).Append(',')
                        .Append(FormatFloat(sprite.pixelsPerUnit));
                    string texturePath = sprite.texture != null ? AssetDatabase.GetAssetPath(sprite.texture) : null;
                    builder.Append('@').Append(texturePath ?? "null");
                    if (!string.IsNullOrEmpty(texturePath) && !texturePaths.Contains(texturePath))
                    {
                        texturePaths.Add(texturePath);
                    }
                }

                if (frame.sockets != null)
                {
                    foreach (SpriteSocket socket in frame.sockets)
                    {
                        if (socket != null)
                        {
                            builder.Append(';').Append(socket.name).Append('=').Append(FormatFloat(socket.position.x)).Append(',').Append(FormatFloat(socket.position.y));
                        }
                    }
                }
            }

            foreach (SpriteClip clip in CollectClips(source, timelineOwners, excludedFrames, null))
            {
                builder.Append("|C").Append(JsonUtility.ToJson(clip));
            }

            //== 의존 해시는 파일 내용과 임포트 설정을 함께 반영하므로, 원본 텍스처를 다시 그리기만 해도 낡은 것이 됩니다.
            foreach (string texturePath in texturePaths)
            {
                builder.Append("|X").Append(texturePath).Append(':').Append(AssetDatabase.GetAssetDependencyHash(texturePath).ToString());
            }

            return Hash128.Compute(builder.ToString()).ToString();
        }

        /// <summary>규칙이나 원본이 마지막 굽기 뒤에 바뀌었거나, 결과가 결과 시트에서 사라졌는지. 원본이나 결과가 없으면 false. 에셋을 고치지 않습니다.</summary>
        public static bool IsStale(SpriteSheetVariantAsset variant)
        {
            if (variant == null || variant.Source == null || variant.Output == null)
            {
                return false;
            }

            //== 에셋을 고치지 않고 확인만 합니다. 복제한 에셋(기록이 원본 것)은 기록을 버리기 전까지 언제나 다시 굽기 필요입니다.
            if (IsDuplicatedOwner(variant, AssetDatabase.GetAssetPath(variant))
                || string.IsNullOrEmpty(variant.BakedSignature) || variant.BakedSheet != variant.Output)
            {
                return true;
            }

            if (variant.BakedSignature != ComputeSignature(variant))
            {
                return true;
            }

            SpriteSheetAsset output = variant.Output;
            foreach (string clipName in variant.OwnedClips)
            {
                if (output.FindClip(clipName) == null)
                {
                    return true;
                }
            }

            //== 이름 캐시를 믿지 않고 목록을 직접 훑습니다(다른 곳에서 목록을 고친 뒤 MarkDirty 를 부르지 않았을 수 있음).
            HashSet<string> frameNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteFrame frame in output.Frames)
            {
                if (frame != null && !string.IsNullOrEmpty(frame.name))
                {
                    frameNames.Add(frame.name);
                }
            }

            foreach (string frameName in variant.OwnedFrames)
            {
                if (!frameNames.Contains(frameName))
                {
                    return true;
                }
            }

            foreach (Texture2D page in variant.Pages)
            {
                if (page == null)
                {
                    return true;
                }
            }

            return false;
        }

        #endregion

        #region Public API - Bake

        /// <summary>변형 에셋을 굽습니다. 성공하면 결과 시트에 기대는 것(결과 시트를 대상으로 하는 타임라인, 결과 시트를 원본으로 쓰는 변형)도 이어서 다시 굽습니다.</summary>
        public static SpriteSheetBaker.Report Bake(SpriteSheetVariantAsset variant)
        {
            SpriteSheetBaker.Report report = new SpriteSheetBaker.Report();
            try
            {
                BakeCore(variant, report);
            }
            catch (BakeException exception)
            {
                report.Success = false;
                report.Error = exception.Message;
            }
            catch (Exception exception)
            {
                report.Success = false;
                report.Error = exception.Message;
                Debug.LogException(exception, variant);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (report.Success)
            {
                SpriteSheetRebakeChain.RebakeAfter(variant.Output, report, true);
            }

            return report;
        }

        /// <summary>
        /// 이 시트를 원본으로 쓰는 변형 중 한 번이라도 구웠고 지금 낡은 것을 굽습니다. SpriteSheetRebakeChain 이 부릅니다.
        /// 실패는 로그와 보고서 경고로 남깁니다.
        /// </summary>
        public static void RebakeVariantsFor(SpriteSheetAsset source, SpriteSheetBaker.Report sourceReport)
        {
            if (_isRebaking || source == null)
            {
                return;
            }

            _isRebaking = true;
            try
            {
                foreach (SpriteSheetVariantAsset variant in FindVariantsOf(source, true))
                {
                    //== 복제한 에셋이라 물려받은 기록을 방금 버렸으면 자동으로 굽지 않습니다(원본과 같은 결과 시트면 Validate 가 막음).
                    if (EnsureOwnerGuid(variant, AssetDatabase.GetAssetPath(variant)))
                    {
                        string message = $"변형 에셋 '{variant.name}' 은 복제한 에셋이라 물려받은 굽기 기록을 버렸고, 자동으로 굽지 않았습니다. 결과 시트를 새로 만든 뒤 구우세요.";
                        Debug.LogWarning("[SpriteSheetVariant] " + message, variant);
                        sourceReport?.Warnings.Add(message);
                        continue;
                    }

                    if ((string.IsNullOrEmpty(variant.BakedSignature) && variant.BakedSheet == null) || !IsStale(variant))
                    {
                        continue;
                    }

                    SpriteSheetBaker.Report report = Bake(variant);
                    if (!report.Success)
                    {
                        Debug.LogError($"[SpriteSheetVariant] 원본 시트 '{source.name}' 가 바뀌어 '{variant.name}' 을 다시 굽다 실패했습니다: {report.Error}", variant);
                        sourceReport?.Warnings.Add($"변형 '{variant.name}' 다시 굽기 실패: {report.Error}");
                    }
                    else
                    {
                        Debug.Log($"[SpriteSheetVariant] 원본 시트 '{source.name}' 가 바뀌어 '{variant.name}' 을 다시 구웠습니다. 프레임 {report.FrameCount} 개, 텍스처 {report.PageCount} 장.", variant);
                    }
                }
            }
            finally
            {
                _isRebaking = false;
            }
        }

        /// <summary>
        /// 변형 에셋 옆에 빈 결과 시트("변형이름_Sheet.asset")를 만들어 지정합니다. 이미 있으면 번호를 붙입니다.
        /// </summary>
        public static SpriteSheetAsset CreateOutputSheet(SpriteSheetVariantAsset variant)
        {
            string variantPath = AssetDatabase.GetAssetPath(variant);
            if (string.IsNullOrEmpty(variantPath))
            {
                return null;
            }

            string directory = Path.GetDirectoryName(variantPath)?.Replace('\\', '/');
            string path = AssetDatabase.GenerateUniqueAssetPath($"{directory}/{Path.GetFileNameWithoutExtension(variantPath)}_Sheet.asset");
            SpriteSheetAsset sheet = ScriptableObject.CreateInstance<SpriteSheetAsset>();
            AssetDatabase.CreateAsset(sheet, path);
            Undo.RecordObject(variant, "결과 시트 만들기");
            variant.Output = sheet;
            EditorUtility.SetDirty(variant);
            AssetDatabase.SaveAssets();
            return sheet;
        }

        /// <summary>
        /// 결과 시트를 바꿉니다. 이전 결과 시트에 이 변형이 넣은 것이 있으면 지울지 묻고, 어느 쪽이든 소유 기록은 지웁니다.
        /// </summary>
        public static void ChangeOutput(SpriteSheetVariantAsset variant, SpriteSheetAsset newOutput)
        {
            if (variant == null || variant.Output == newOutput)
            {
                return;
            }

            Undo.RecordObject(variant, "결과 시트 바꾸기");
            string variantPath = AssetDatabase.GetAssetPath(variant);
            EnsureOwnerGuid(variant, variantPath);
            SpriteSheetAsset oldOutput = variant.BakedSheet;
            if (oldOutput != null && (variant.OwnedFrames.Count > 0 || variant.OwnedClips.Count > 0)
                && EditorUtility.DisplayDialog("결과 시트 바꾸기", $"이전 결과 시트 '{oldOutput.name}' 에 이 변형이 넣은 애니메이션 {variant.OwnedClips.Count} 개, 프레임 {variant.OwnedFrames.Count} 개가 있습니다. 지울까요?\n\n남겨 두면 더는 이 변형이 관리하지 않으며, 그 프레임의 스프라이트는 이 변형 에셋의 하위 에셋이라 다음 굽기에서 다른 그림으로 바뀌거나 사라질 수 있습니다(사라지면 빈 프레임으로 남습니다).", "지우기", "남겨 두기"))
            {
                Undo.RecordObject(oldOutput, "결과 시트 바꾸기");
                RemoveOwned(variant, variantPath, oldOutput);
                oldOutput.MarkDirty();
                EditorUtility.SetDirty(oldOutput);
            }

            variant.ClearOwnedOutput();
            variant.Output = newOutput;
            EditorUtility.SetDirty(variant);
        }

        /// <summary>
        /// 원본 시트의 프레임 하나를 읽어 규칙을 적용한 결과를 돌려줍니다(왼쪽 아래 행부터). 인스펙터 미리보기가 씁니다. 읽지 못하면 null.
        /// </summary>
        public static Color32[] PreviewFrame(SpriteSheetVariantAsset variant, SpriteFrame frame, bool applyRules, out int width, out int height, out Vector2 pivot)
        {
            width = 0;
            height = 0;
            pivot = Vector2.zero;
            Sprite sprite = frame?.sprite;
            if (sprite == null || sprite.texture == null)
            {
                return null;
            }

            string path = AssetDatabase.GetAssetPath(sprite.texture);
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            TexturePixels texture = ReadPreviewTexture(path, sprite.texture);
            if (texture == null || !TryGetRect(sprite, texture, out RectInt rect))
            {
                return null;
            }

            Color32[] pixels = Crop(texture, rect);
            width = rect.width;
            height = rect.height;
            pivot = sprite.pivot;
            if (applyRules)
            {
                SpriteColorSwap.Apply(variant.ColorRules, frame.name, pixels, width, height, pivot);
            }

            return pixels;
        }

        /// <summary>원본 시트(타임라인 결과 제외 설정을 따름)에서 쓰인 색과 개수. 색 뽑기 도우미가 씁니다. 키는 0xRRGGBB.</summary>
        public static Dictionary<int, int> CollectPalette(SpriteSheetVariantAsset variant, string frameFilter)
        {
            Dictionary<int, int> counts = new Dictionary<int, int>();
            SpriteSheetAsset source = variant?.Source;
            if (source == null)
            {
                return counts;
            }

            List<SpriteTimelineAsset> timelineOwners = variant.IncludeTimelineOutputs ? null : SpriteTimelineBaker.FindAssetsFor(source);
            Dictionary<Texture2D, TexturePixels> textures = new Dictionary<Texture2D, TexturePixels>();
            HashSet<(Texture2D, int, int, int, int)> seen = new HashSet<(Texture2D, int, int, int, int)>();
            foreach (SpriteFrame frame in CollectFrames(source, timelineOwners))
            {
                Sprite sprite = frame.sprite;
                if (sprite == null || sprite.texture == null || !SpriteColorSwap.MatchesFrame(frameFilter, frame.name))
                {
                    continue;
                }

                //== 텍스처마다 한 번만 경로와 의존 해시를 확인합니다.
                if (!textures.TryGetValue(sprite.texture, out TexturePixels texture))
                {
                    string path = AssetDatabase.GetAssetPath(sprite.texture);
                    texture = string.IsNullOrEmpty(path) ? null : ReadPreviewTexture(path, sprite.texture);
                    textures.Add(sprite.texture, texture);
                }

                if (texture == null || !TryGetRect(sprite, texture, out RectInt rect))
                {
                    continue;
                }

                //== 중복 제거로 같은 자리를 쓰는 프레임은 한 번만 셉니다.
                if (!seen.Add((sprite.texture, rect.x, rect.y, rect.width, rect.height)))
                {
                    continue;
                }

                SpriteColorSwap.CountColors(texture.Pixels, rect.x, rect.y, rect.width, rect.height, texture.Width, counts);
            }

            return counts;
        }

        #endregion

        #region Internal API

        /// <summary>변형 에셋 목록 캐시를 비웁니다. .asset 이 임포트·삭제·이동되면 부릅니다.</summary>
        internal static void InvalidateAssetCache()
        {
            _allAssets = null;
        }

        /// <summary>미리보기·색 뽑기용 텍스처 픽셀 캐시를 비웁니다. 인스펙터가 닫힐 때 불러 큰 텍스처를 메모리에 남기지 않습니다.</summary>
        internal static void ClearPreviewCache()
        {
            PreviewCache.Clear();
        }

        /// <summary>원본에서 옮길 프레임. 이름이 없는 프레임과, 설정에 따라 타임라인 결과 프레임을 뺍니다. timelineOwners 가 null 이면 타임라인 결과도 옮깁니다.</summary>
        internal static List<SpriteFrame> CollectFrames(SpriteSheetAsset source, List<SpriteTimelineAsset> timelineOwners)
        {
            return CollectFrames(source, timelineOwners, null);
        }

        /// <summary>CollectFrames 와 같고, 타임라인 결과라 뺀 프레임 이름을 excluded 에 모읍니다(null 이면 모으지 않음).</summary>
        internal static List<SpriteFrame> CollectFrames(SpriteSheetAsset source, List<SpriteTimelineAsset> timelineOwners, HashSet<string> excluded)
        {
            List<SpriteFrame> frames = new List<SpriteFrame>();
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteFrame frame in source.Frames)
            {
                if (frame == null || string.IsNullOrEmpty(frame.name) || !names.Add(frame.name))
                {
                    continue;
                }

                if (timelineOwners != null && SpriteTimelineBaker.IsTimelineOutputFrame(timelineOwners, frame))
                {
                    excluded?.Add(frame.name);
                    continue;
                }

                frames.Add(frame);
            }

            return frames;
        }

        /// <summary>원본에서 옮길 애니메이션. 이름이 없거나 겹치는 것과, 설정에 따라 타임라인 결과 애니메이션을 뺍니다.</summary>
        internal static List<SpriteClip> CollectClips(SpriteSheetAsset source, List<SpriteTimelineAsset> timelineOwners)
        {
            return CollectClips(source, timelineOwners, null, null);
        }

        /// <summary>
        /// CollectClips 와 같고, 뺀 프레임(excludedFrames, 타임라인 결과 프레임)을 칸에 쓰는 애니메이션도 뺍니다. 옮기면 결과 시트에서 빈 칸이 되기 때문입니다.
        /// 뺄 때마다 warnings 에 이유를 더합니다(null 이면 더하지 않음).
        /// </summary>
        internal static List<SpriteClip> CollectClips(SpriteSheetAsset source, List<SpriteTimelineAsset> timelineOwners, HashSet<string> excludedFrames, List<string> warnings)
        {
            List<SpriteClip> clips = new List<SpriteClip>();
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteClip clip in source.Clips)
            {
                if (clip == null || string.IsNullOrEmpty(clip.name) || !names.Add(clip.name))
                {
                    continue;
                }

                if (timelineOwners != null && SpriteTimelineBaker.IsTimelineOutputClip(timelineOwners, clip.name))
                {
                    continue;
                }

                string excludedFrame = FindExcludedFrame(clip, excludedFrames);
                if (excludedFrame != null)
                {
                    warnings?.Add($"애니메이션 '{clip.name}' 이 타임라인 결과 프레임 '{excludedFrame}' 을 써서 옮기지 않았습니다. 옮기려면 'Include Timeline Outputs' 를 켜세요.");
                    continue;
                }

                clips.Add(clip);
            }

            return clips;
        }

        //== 애니메이션 칸 중 뺀 프레임을 쓰는 첫 이름. 없으면 null.
        private static string FindExcludedFrame(SpriteClip clip, HashSet<string> excludedFrames)
        {
            if (excludedFrames == null || excludedFrames.Count == 0 || clip.frames == null)
            {
                return null;
            }

            foreach (SpriteClipFrame clipFrame in clip.frames)
            {
                if (clipFrame != null && !string.IsNullOrEmpty(clipFrame.frame) && excludedFrames.Contains(clipFrame.frame))
                {
                    return clipFrame.frame;
                }
            }

            return null;
        }

        #endregion

        #region Private Helpers - Bake

        private static void BakeCore(SpriteSheetVariantAsset variant, SpriteSheetBaker.Report report)
        {
            string error = Validate(variant);
            if (error != null)
            {
                throw new BakeException(error);
            }

            string variantPath = AssetDatabase.GetAssetPath(variant);
            EnsureOwnerGuid(variant, variantPath);
            string guid = variant.OwnerGuid;
            SpriteSheetAsset source = variant.Source;
            SpriteSheetAsset output = variant.Output;
            source.MarkDirty();
            output.MarkDirty();

            List<SpriteTimelineAsset> timelineOwners = variant.IncludeTimelineOutputs ? null : SpriteTimelineBaker.FindAssetsFor(source);
            HashSet<string> excludedFrames = new HashSet<string>(StringComparer.Ordinal);
            List<SpriteFrame> frames = CollectFrames(source, timelineOwners, excludedFrames);
            List<SpriteClip> clips = CollectClips(source, timelineOwners, excludedFrames, report.Warnings);

            //== 1. 원본 텍스처마다 결과 텍스처를 만들고, 프레임마다 규칙을 적용해 같은 자리에 씁니다.
            Dictionary<Texture2D, int> pageByTexture = new Dictionary<Texture2D, int>();
            List<PageBuild> builds = new List<PageBuild>();
            Dictionary<string, List<Slot>> slotsByPlace = new Dictionary<string, List<Slot>>(StringComparer.Ordinal);
            List<Slot> slots = new List<Slot>();
            List<Overflow> overflows = new List<Overflow>();
            Dictionary<SpriteFrame, Slot> slotByFrame = new Dictionary<SpriteFrame, Slot>();
            Dictionary<string, TexturePixels> pixelCache = new Dictionary<string, TexturePixels>(StringComparer.Ordinal);
            HashSet<string> spriteNames = new HashSet<string>(StringComparer.Ordinal);
            int changedPixels = 0;

            for (int index = 0; index < frames.Count; index++)
            {
                SpriteFrame frame = frames[index];
                if (index % 16 == 0)
                {
                    EditorUtility.DisplayProgressBar("변형 시트 굽기", $"'{frame.name}' 색 바꾸는 중 {index + 1}/{frames.Count}", (float)index / Mathf.Max(1, frames.Count) * 0.6f);
                }

                Sprite sprite = frame.sprite;
                if (sprite == null || sprite.texture == null)
                {
                    report.Warnings.Add($"프레임 '{frame.name}' 에 스프라이트가 없어 그림 없이 옮깁니다.");
                    continue;
                }

                Texture2D texture = sprite.texture;
                string texturePath = AssetDatabase.GetAssetPath(texture);
                if (string.IsNullOrEmpty(texturePath))
                {
                    throw new BakeException($"프레임 '{frame.name}' 의 텍스처가 프로젝트 에셋이 아니라 읽을 수 없습니다.");
                }

                TexturePixels pixels = GetTexturePixels(pixelCache, texturePath, texture, report);
                if (!TryGetRect(sprite, pixels, out RectInt rect))
                {
                    throw new BakeException($"프레임 '{frame.name}' 의 영역이 텍스처 밖입니다.");
                }

                if (!pageByTexture.TryGetValue(texture, out int page))
                {
                    page = builds.Count;
                    pageByTexture.Add(texture, page);
                    Color32[] copy = new Color32[pixels.Pixels.Length];
                    Array.Copy(pixels.Pixels, copy, copy.Length);
                    builds.Add(new PageBuild { Source = texture, SourcePath = texturePath, Pixels = copy, Width = pixels.Width, Height = pixels.Height });
                }

                Color32[] result = Crop(pixels, rect);
                changedPixels += SpriteColorSwap.Apply(variant.ColorRules, frame.name, result, rect.width, rect.height, sprite.pivot);

                //== 같은 자리를 이미 같은 결과가 차지했으면 그 스프라이트를 함께 쓰고, 다른 결과면 덧붙임 텍스처로 보냅니다.
                string place = page.ToString(CultureInfo.InvariantCulture) + "@" + rect.x + "," + rect.y + "," + rect.width + "," + rect.height;
                Slot slot = null;
                if (slotsByPlace.TryGetValue(place, out List<Slot> candidates))
                {
                    foreach (Slot candidate in candidates)
                    {
                        if (SamePixels(candidate.Pixels, result) && candidate.Pivot == sprite.pivot && Mathf.Approximately(candidate.PixelsPerUnit, sprite.pixelsPerUnit))
                        {
                            slot = candidate;
                            break;
                        }
                    }
                }
                else
                {
                    candidates = new List<Slot>();
                    slotsByPlace.Add(place, candidates);
                }

                if (slot == null)
                {
                    slot = new Slot
                    {
                        Page = page,
                        Rect = rect,
                        Pixels = result,
                        Pivot = sprite.pivot,
                        PixelsPerUnit = sprite.pixelsPerUnit,
                        Border = sprite.border,
                        SpriteName = MakeSpriteName(sprite.name, spriteNames),
                    };

                    if (candidates.Count == 0)
                    {
                        Blit(builds[page].Pixels, builds[page].Width, rect.x, rect.y, result, rect.width, rect.height);
                    }
                    else
                    {
                        overflows.Add(new Overflow { Slot = slot, Width = rect.width, Height = rect.height });
                    }

                    candidates.Add(slot);
                    slots.Add(slot);
                }

                slotByFrame.Add(frame, slot);
            }

            //== 2. 덧붙임 텍스처(필요할 때만)와 텍스처 쓰기
            if (overflows.Count > 0)
            {
                PackOverflows(overflows, builds);
                report.Warnings.Add($"중복 제거로 그림을 함께 쓰던 프레임 {overflows.Count} 개가 규칙 때문에 서로 달라져 덧붙임 텍스처에 따로 담았습니다.");
            }

            EditorUtility.DisplayProgressBar("변형 시트 굽기", "텍스처 쓰는 중", 0.7f);
            List<Texture2D> pages = WritePages(variant, variantPath, guid, builds);

            //== 3. 스프라이트와 결과 시트
            EditorUtility.DisplayProgressBar("변형 시트 굽기", "스프라이트 만드는 중", 0.85f);
            UpdateSprites(variant, variantPath, slots, pages);
            SpriteSheetAsset previousSheet = variant.BakedSheet;
            UpdateOutput(variant, variantPath, source, output, frames, clips, slotByFrame, report);

            variant.Pages.Clear();
            variant.Pages.AddRange(pages);
            variant.BakedSignature = ComputeSignature(variant);
            EditorUtility.SetDirty(variant);
            AssetDatabase.SaveAssets();

            Undo.ClearUndo(variant);
            Undo.ClearUndo(output);
            if (previousSheet != null && previousSheet != output)
            {
                Undo.ClearUndo(previousSheet);
            }

            report.Success = true;
            report.FrameCount = frames.Count;
            report.UniqueCount = slots.Count;
            report.PageCount = pages.Count;
            if (changedPixels == 0 && variant.ColorRules.Count > 0)
            {
                report.Warnings.Add("규칙에 맞는 픽셀이 하나도 없습니다. 색, 프레임 패턴, 영역을 확인하세요.");
            }
        }

        //== 결과 시트에서 이 변형이 넣은 프레임·애니메이션을 빼고, 원본 순서대로 새 결과를 앞에 넣습니다. 다른 것(손으로 더한 것 등)은 뒤에 그대로 둡니다.
        //== 남의 것과 이름이 겹치는 프레임·애니메이션은 덮어쓰지 않고 알립니다.
        private static void UpdateOutput(SpriteSheetVariantAsset variant, string variantPath, SpriteSheetAsset source, SpriteSheetAsset output, List<SpriteFrame> frames, List<SpriteClip> clips,
            Dictionary<SpriteFrame, Slot> slotByFrame, SpriteSheetBaker.Report report)
        {
            List<SpriteFrame> others = new List<SpriteFrame>();
            HashSet<string> otherFrameNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteFrame frame in output.Frames)
            {
                if (frame == null || IsOwnFrame(variant, variantPath, frame))
                {
                    continue;
                }

                others.Add(frame);
                if (!string.IsNullOrEmpty(frame.name))
                {
                    otherFrameNames.Add(frame.name);
                }
            }

            List<SpriteFrame> newFrames = new List<SpriteFrame>(frames.Count + others.Count);
            List<string> ownedFrames = new List<string>(frames.Count);
            foreach (SpriteFrame frame in frames)
            {
                if (otherFrameNames.Contains(frame.name))
                {
                    report.Warnings.Add($"결과 시트에 이 변형이 만들지 않은 프레임 '{frame.name}' 이 있어 덮어쓰지 않습니다.");
                    continue;
                }

                List<SpriteSocket> sockets = new List<SpriteSocket>();
                if (frame.sockets != null)
                {
                    foreach (SpriteSocket socket in frame.sockets)
                    {
                        if (socket != null)
                        {
                            sockets.Add(new SpriteSocket { name = socket.name, position = socket.position });
                        }
                    }
                }

                Sprite sprite = slotByFrame.TryGetValue(frame, out Slot slot) ? slot.Sprite : null;
                newFrames.Add(new SpriteFrame { name = frame.name, sprite = sprite, sockets = sockets });
                ownedFrames.Add(frame.name);
            }

            for (int i = 0; i < others.Count; i++)
            {
                newFrames.Add(others[i]);
            }

            //== 애니메이션: 이 변형 소유(같은 이름이 여럿이면 첫 번째)는 빼고 원본 것을 깊은 복사로 앞에 넣습니다.
            List<SpriteClip> otherClips = new List<SpriteClip>();
            HashSet<string> otherClipNames = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> removedOwn = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpriteClip clip in output.Clips)
            {
                if (clip != null && variant.OwnsClip(clip.name) && removedOwn.Add(clip.name))
                {
                    continue;
                }

                otherClips.Add(clip);
                if (clip != null && !string.IsNullOrEmpty(clip.name))
                {
                    otherClipNames.Add(clip.name);
                }
            }

            List<SpriteClip> newClips = new List<SpriteClip>(clips.Count + otherClips.Count);
            List<string> ownedClips = new List<string>(clips.Count);
            foreach (SpriteClip clip in clips)
            {
                if (otherClipNames.Contains(clip.name))
                {
                    report.Warnings.Add($"결과 시트에 이 변형이 만들지 않은 애니메이션 '{clip.name}' 이 있어 덮어쓰지 않습니다.");
                    continue;
                }

                newClips.Add(JsonUtility.FromJson<SpriteClip>(JsonUtility.ToJson(clip)));
                ownedClips.Add(clip.name);
            }

            for (int i = 0; i < otherClips.Count; i++)
            {
                newClips.Add(otherClips[i]);
            }

            output.Frames.Clear();
            output.Frames.AddRange(newFrames);
            output.Clips.Clear();
            output.Clips.AddRange(newClips);
            output.DefaultFps = source.DefaultFps;

            //== 그리기 설정만 옮깁니다. 원본 경로(폴더·JSON 등)를 옮기면 결과 시트가 자기 원본을 가진 시트가 되어 시트 굽기가 덮어씁니다.
            SpriteSheetBakeSettings from = source.BakeSettings;
            SpriteSheetBakeSettings to = output.BakeSettings;
            to.filterMode = from.filterMode;
            to.pixelsPerUnit = from.pixelsPerUnit;
            to.pixelArt = from.pixelArt;
            to.appliedPixelArt = from.appliedPixelArt;
            to.powerOfTwo = from.powerOfTwo;
            to.padding = from.padding;
            to.extrude = from.extrude;
            to.maxSize = from.maxSize;

            variant.SetOwnedOutput(output, ownedFrames, ownedClips);
            output.MarkDirty();
            EditorUtility.SetDirty(output);
        }

        private static bool IsOwnFrame(SpriteSheetVariantAsset variant, string variantPath, SpriteFrame frame)
        {
            if (frame.sprite != null)
            {
                return AssetDatabase.GetAssetPath(frame.sprite) == variantPath;
            }

            return variant.OwnsFrame(frame.name);
        }

        private static void RemoveOwned(SpriteSheetVariantAsset variant, string variantPath, SpriteSheetAsset sheet)
        {
            sheet.Frames.RemoveAll(frame => frame != null && IsOwnFrame(variant, variantPath, frame));
            foreach (string clipName in variant.OwnedClips)
            {
                int index = sheet.Clips.FindIndex(clip => clip != null && string.Equals(clip.name, clipName, StringComparison.Ordinal));
                if (index >= 0)
                {
                    sheet.Clips.RemoveAt(index);
                }
            }
        }

        #endregion

        #region Private Helpers - Pixels

        //== 원본 텍스처 파일의 픽셀(왼쪽 아래 행부터). 임포트 크기와 다르면 스프라이트 좌표가 어긋나므로 굽지 않습니다.
        private static TexturePixels GetTexturePixels(Dictionary<string, TexturePixels> cache, string path, Texture2D texture, SpriteSheetBaker.Report report)
        {
            if (cache.TryGetValue(path, out TexturePixels found))
            {
                return found;
            }

            Color32[] pixels = SpriteSheetBaker.ReadPixels(path, out int width, out int height, report);
            if (pixels == null)
            {
                throw new BakeException($"텍스처 '{path}' 를 읽을 수 없습니다.");
            }

            if (width != texture.width || height != texture.height)
            {
                throw new BakeException($"텍스처 '{path}' 의 원본 크기({width}x{height})가 임포트된 크기({texture.width}x{texture.height})와 다릅니다. 임포트 최대 크기를 원본보다 크게 하세요.");
            }

            found = new TexturePixels { Pixels = pixels, Width = width, Height = height };
            cache.Add(path, found);
            return found;
        }

        //== 미리보기용. 같은 텍스처를 계속 읽지 않도록 의존 해시가 같으면 지난 결과를 씁니다.
        private static readonly Dictionary<string, KeyValuePair<Hash128, TexturePixels>> PreviewCache = new Dictionary<string, KeyValuePair<Hash128, TexturePixels>>(StringComparer.Ordinal);

        private static TexturePixels ReadPreviewTexture(string path, Texture2D texture)
        {
            Hash128 hash = AssetDatabase.GetAssetDependencyHash(path);
            if (PreviewCache.TryGetValue(path, out KeyValuePair<Hash128, TexturePixels> cached) && cached.Key == hash)
            {
                return cached.Value;
            }

            Color32[] pixels = SpriteSheetBaker.ReadPixels(path, out int width, out int height, new SpriteSheetBaker.Report());
            if (pixels == null || width != texture.width || height != texture.height)
            {
                return null;
            }

            TexturePixels result = new TexturePixels { Pixels = pixels, Width = width, Height = height };
            PreviewCache[path] = new KeyValuePair<Hash128, TexturePixels>(hash, result);
            return result;
        }

        private static bool TryGetRect(Sprite sprite, TexturePixels texture, out RectInt rect)
        {
            Rect source = sprite.rect;
            rect = new RectInt(Mathf.RoundToInt(source.x), Mathf.RoundToInt(source.y), Mathf.Max(1, Mathf.RoundToInt(source.width)), Mathf.Max(1, Mathf.RoundToInt(source.height)));
            return rect.x >= 0 && rect.y >= 0 && rect.xMax <= texture.Width && rect.yMax <= texture.Height;
        }

        private static Color32[] Crop(TexturePixels texture, RectInt rect)
        {
            Color32[] pixels = new Color32[rect.width * rect.height];
            for (int y = 0; y < rect.height; y++)
            {
                Array.Copy(texture.Pixels, (rect.y + y) * texture.Width + rect.x, pixels, y * rect.width, rect.width);
            }

            return pixels;
        }

        private static void Blit(Color32[] page, int pageWidth, int x0, int y0, Color32[] pixels, int width, int height)
        {
            for (int y = 0; y < height; y++)
            {
                Array.Copy(pixels, y * width, page, (y0 + y) * pageWidth + x0, width);
            }
        }

        private static bool SamePixels(Color32[] a, Color32[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                Color32 x = a[i];
                Color32 y = b[i];
                if (x.r != y.r || x.g != y.g || x.b != y.b || x.a != y.a)
                {
                    return false;
                }
            }

            return true;
        }

        //== 덧붙임 그림을 높이 순으로 줄 쌓기(shelf)로 놓습니다. 그림 사이에 1 픽셀 띄웁니다. 한 장에 넘치면 다음 장을 씁니다.
        private static void PackOverflows(List<Overflow> overflows, List<PageBuild> builds)
        {
            overflows.Sort((a, b) => b.Height.CompareTo(a.Height));
            int index = 0;
            while (index < overflows.Count)
            {
                int width = 0;
                long area = 0;
                for (int i = index; i < overflows.Count; i++)
                {
                    width = Mathf.Max(width, overflows[i].Width + 1);
                    area += (long)(overflows[i].Width + 1) * (overflows[i].Height + 1);
                }

                width = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(width, (int)Math.Ceiling(Math.Sqrt(area)))), 64, MaxOverflowSize);
                int x = 0;
                int y = 0;
                int rowHeight = 0;
                int start = index;
                List<RectInt> cells = new List<RectInt>();
                while (index < overflows.Count)
                {
                    Overflow item = overflows[index];
                    if (item.Width > width || item.Height > MaxOverflowSize)
                    {
                        throw new BakeException($"덧붙임 그림 '{item.Slot.SpriteName}' ({item.Width}x{item.Height}) 가 너무 큽니다.");
                    }

                    if (x + item.Width > width)
                    {
                        x = 0;
                        y += rowHeight + 1;
                        rowHeight = 0;
                    }

                    if (y + item.Height > MaxOverflowSize)
                    {
                        break;
                    }

                    cells.Add(new RectInt(x, y, item.Width, item.Height));
                    x += item.Width + 1;
                    rowHeight = Mathf.Max(rowHeight, item.Height);
                    index++;
                }

                int height = Mathf.Clamp(Mathf.NextPowerOfTwo(y + rowHeight), 64, MaxOverflowSize);
                PageBuild page = new PageBuild { Source = builds[overflows[start].Slot.Page].Source, SourcePath = builds[overflows[start].Slot.Page].SourcePath, Width = width, Height = height, Pixels = new Color32[width * height] };
                int pageIndex = builds.Count;
                builds.Add(page);
                for (int i = 0; i < cells.Count; i++)
                {
                    Slot slot = overflows[start + i].Slot;
                    slot.Page = pageIndex;
                    slot.Rect = cells[i];
                    Blit(page.Pixels, width, cells[i].x, cells[i].y, slot.Pixels, cells[i].width, cells[i].height);
                }
            }
        }

        //== 하위 에셋 스프라이트는 이름으로 재사용하므로 이 굽기 안에서 이름이 겹치지 않게 "#번호" 를 붙입니다. 순서가 같으면 다음 굽기도 같은 이름이 나옵니다.
        private static string MakeSpriteName(string spriteName, HashSet<string> taken)
        {
            string name = string.IsNullOrEmpty(spriteName) ? "frame" : spriteName.Replace('/', '.');
            string candidate = name;
            for (int index = 1; !taken.Add(candidate); index++)
            {
                candidate = name + "#" + index.ToString(CultureInfo.InvariantCulture);
            }

            return candidate;
        }

        #endregion

        #region Private Helpers - Assets

        private static List<Texture2D> WritePages(SpriteSheetVariantAsset variant, string variantPath, string guid, List<PageBuild> builds)
        {
            string directory = Path.GetDirectoryName(variantPath)?.Replace('\\', '/');
            string baseName = Path.GetFileNameWithoutExtension(variantPath);
            string stamp = PageStampPrefix + guid;
            List<string> oldPaths = new List<string>();
            foreach (Texture2D old in variant.Pages)
            {
                string oldPath = old != null ? AssetDatabase.GetAssetPath(old) : null;
                oldPaths.Add(!string.IsNullOrEmpty(oldPath) && SpriteTimelineBaker.IsStamped(oldPath, stamp) ? oldPath : null);
            }

            List<string> pagePaths = new List<string>();
            for (int page = 0; page < builds.Count; page++)
            {
                PageBuild build = builds[page];
                Vector2Int size = new Vector2Int(build.Width, build.Height);
                string expected = $"{directory}/{baseName}_{page}.png";
                string pagePath = SpriteTimelineBaker.ResolvePagePath(page < oldPaths.Count ? oldPaths[page] : null, expected, stamp, pagePaths);
                bool isNew = SpriteSheetBaker.WritePage(pagePath, build.Pixels, size);
                ConfigureLikeSource(pagePath, build.SourcePath, size, stamp, isNew);
                pagePaths.Add(pagePath);
            }

            foreach (string oldPath in oldPaths)
            {
                if (!string.IsNullOrEmpty(oldPath) && !pagePaths.Contains(oldPath) && File.Exists(FileUtil.GetPhysicalPath(oldPath)) && SpriteTimelineBaker.IsStamped(oldPath, stamp))
                {
                    AssetDatabase.DeleteAsset(oldPath);
                }
            }

            List<Texture2D> pages = new List<Texture2D>(pagePaths.Count);
            foreach (string pagePath in pagePaths)
            {
                Texture2D page = AssetDatabase.LoadAssetAtPath<Texture2D>(pagePath);
                if (page == null)
                {
                    throw new BakeException($"구운 텍스처 '{pagePath}' 를 불러오지 못했습니다.");
                }

                pages.Add(page);
            }

            return pages;
        }

        //== 결과 텍스처의 임포트 설정을 원본 텍스처와 같게 맞춥니다. 프레임 좌표에 필요한 것(밉맵 끔, 크기 줄이지 않음, 늘이지 않음)은 언제나 강제합니다.
        private static void ConfigureLikeSource(string pagePath, string sourcePath, Vector2Int size, string stamp, bool isNew)
        {
            if (!(AssetImporter.GetAtPath(pagePath) is TextureImporter importer))
            {
                return;
            }

            TextureImporter source = AssetImporter.GetAtPath(sourcePath) as TextureImporter;
            bool changed = isNew;
            if (isNew)
            {
                importer.textureType = TextureImporterType.Default;
            }

            if (source != null)
            {
                changed |= Assign(importer.filterMode, source.filterMode, value => importer.filterMode = value);
                changed |= Assign(importer.textureCompression, source.textureCompression, value => importer.textureCompression = value);
                changed |= Assign(importer.crunchedCompression, source.crunchedCompression, value => importer.crunchedCompression = value);
                changed |= Assign(importer.compressionQuality, source.compressionQuality, value => importer.compressionQuality = value);
                changed |= Assign(importer.sRGBTexture, source.sRGBTexture, value => importer.sRGBTexture = value);
                changed |= Assign(importer.alphaIsTransparency, source.alphaIsTransparency, value => importer.alphaIsTransparency = value);
            }
            else if (isNew)
            {
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.alphaIsTransparency = true;
            }

            changed |= Assign(importer.mipmapEnabled, false, value => importer.mipmapEnabled = value);
            changed |= Assign(importer.wrapMode, TextureWrapMode.Clamp, value => importer.wrapMode = value);
            changed |= Assign(importer.npotScale, TextureImporterNPOTScale.None, value => importer.npotScale = value);
            changed |= Assign(importer.isReadable, false, value => importer.isReadable = value);

            int required = Mathf.NextPowerOfTwo(Mathf.Max(size.x, size.y));
            changed |= Assign(importer.maxTextureSize, Mathf.Max(required, source != null ? source.maxTextureSize : required), value => importer.maxTextureSize = value);

            //== 플랫폼별 덮어쓰기(형식, 압축)도 원본과 같게 하되, 최대 크기는 줄어들지 않게 키웁니다.
            foreach (string platform in PlatformNames)
            {
                TextureImporterPlatformSettings current = importer.GetPlatformTextureSettings(platform);
                TextureImporterPlatformSettings wanted = source != null ? source.GetPlatformTextureSettings(platform) : current;
                if (!wanted.overridden && !current.overridden)
                {
                    continue;
                }

                if (current.overridden != wanted.overridden || current.format != wanted.format || current.textureCompression != wanted.textureCompression
                    || current.compressionQuality != wanted.compressionQuality || current.crunchedCompression != wanted.crunchedCompression || current.maxTextureSize < required)
                {
                    current.overridden = wanted.overridden;
                    current.format = wanted.format;
                    current.textureCompression = wanted.textureCompression;
                    current.compressionQuality = wanted.compressionQuality;
                    current.crunchedCompression = wanted.crunchedCompression;
                    current.maxTextureSize = Mathf.Max(required, wanted.maxTextureSize);
                    importer.SetPlatformTextureSettings(current);
                    changed = true;
                }
            }

            changed |= Assign(importer.userData, stamp, value => importer.userData = value);
            if (changed)
            {
                importer.SaveAndReimport();
            }
        }

        private static bool Assign<T>(T current, T wanted, Action<T> set)
        {
            if (EqualityComparer<T>.Default.Equals(current, wanted))
            {
                return false;
            }

            set(wanted);
            return true;
        }

        //== 하위 에셋 스프라이트를 이름으로 재사용합니다. 내용만 덮어써 다른 곳의 참조가 끊기지 않습니다. 이번에 쓰지 않은 것은 지웁니다.
        private static void UpdateSprites(SpriteSheetVariantAsset variant, string variantPath, List<Slot> slots, List<Texture2D> pages)
        {
            Dictionary<string, Sprite> existing = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            List<Sprite> all = new List<Sprite>();
            foreach (UnityEngine.Object subAsset in AssetDatabase.LoadAllAssetRepresentationsAtPath(variantPath))
            {
                if (!(subAsset is Sprite sprite))
                {
                    continue;
                }

                all.Add(sprite);
                if (!existing.ContainsKey(sprite.name))
                {
                    existing.Add(sprite.name, sprite);
                }
            }

            HashSet<Sprite> used = new HashSet<Sprite>();
            foreach (Slot slot in slots)
            {
                Texture2D texture = pages[slot.Page];
                Rect rect = new Rect(slot.Rect.x, slot.Rect.y, slot.Rect.width, slot.Rect.height);
                Vector2 pivot = new Vector2(slot.Pivot.x / slot.Rect.width, slot.Pivot.y / slot.Rect.height);
                Sprite created = Sprite.Create(texture, rect, pivot, slot.PixelsPerUnit > 0f ? slot.PixelsPerUnit : 100f, 0, SpriteMeshType.FullRect, slot.Border);
                created.name = slot.SpriteName;

                if (existing.TryGetValue(slot.SpriteName, out Sprite reuse) && !used.Contains(reuse))
                {
                    EditorUtility.CopySerialized(created, reuse);
                    reuse.name = slot.SpriteName;
                    EditorUtility.SetDirty(reuse);
                    UnityEngine.Object.DestroyImmediate(created);
                    slot.Sprite = reuse;
                }
                else
                {
                    AssetDatabase.AddObjectToAsset(created, variant);
                    slot.Sprite = created;
                }

                used.Add(slot.Sprite);
            }

            foreach (Sprite sprite in all)
            {
                if (!used.Contains(sprite))
                {
                    UnityEngine.Object.DestroyImmediate(sprite, true);
                }
            }
        }

        //== 기록된 GUID 가 있고 지금 GUID 와 다른지(복제한 에셋). 에셋을 고치지 않습니다.
        private static bool IsDuplicatedOwner(SpriteSheetVariantAsset variant, string variantPath)
        {
            if (string.IsNullOrEmpty(variantPath) || string.IsNullOrEmpty(variant.OwnerGuid))
            {
                return false;
            }

            string guid = AssetDatabase.AssetPathToGUID(variantPath);
            return !string.IsNullOrEmpty(guid) && variant.OwnerGuid != guid;
        }

        //== 에셋을 복제하면 소유 기록과 텍스처 목록이 원본 것을 가리키므로, GUID 가 다르면 물려받은 기록을 버리고 true 를 돌려줍니다.
        private static bool EnsureOwnerGuid(SpriteSheetVariantAsset variant, string variantPath)
        {
            if (string.IsNullOrEmpty(variantPath))
            {
                return false;
            }

            string guid = AssetDatabase.AssetPathToGUID(variantPath);
            if (string.IsNullOrEmpty(guid) || variant.OwnerGuid == guid)
            {
                return false;
            }

            bool cleared = !string.IsNullOrEmpty(variant.OwnerGuid);
            if (cleared)
            {
                variant.ClearOwnedOutput();
                variant.Pages.Clear();
            }

            variant.OwnerGuid = guid;
            EditorUtility.SetDirty(variant);
            return cleared;
        }

        private static List<SpriteSheetVariantAsset> GetAllAssets()
        {
            return GetAllAssets(false);
        }

        //== 캐시가 있으면 검색하지 않습니다. .asset 이 임포트·삭제·이동되면 후처리기가 캐시를 비우고, 지워진 에셋(null)이 섞여 있어도 다시 찾습니다.
        //== 인스펙터가 그릴 때마다 불러도 프로젝트 검색이 돌지 않게 합니다. verify 면 검색 결과 수가 캐시와 다를 때 다시 만듭니다.
        private static List<SpriteSheetVariantAsset> GetAllAssets(bool verify)
        {
            string[] guids = null;
            if (_allAssets != null && !_allAssets.Exists(a => a == null))
            {
                if (!verify)
                {
                    return _allAssets;
                }

                guids = AssetDatabase.FindAssets("t:" + nameof(SpriteSheetVariantAsset));
                if (guids.Length == _allAssetGuidCount)
                {
                    return _allAssets;
                }
            }

            if (guids == null)
            {
                guids = AssetDatabase.FindAssets("t:" + nameof(SpriteSheetVariantAsset));
            }

            _allAssetGuidCount = guids.Length;
            List<KeyValuePair<string, SpriteSheetVariantAsset>> found = new List<KeyValuePair<string, SpriteSheetVariantAsset>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                SpriteSheetVariantAsset asset = seen.Add(path) ? AssetDatabase.LoadAssetAtPath<SpriteSheetVariantAsset>(path) : null;
                if (asset != null)
                {
                    found.Add(new KeyValuePair<string, SpriteSheetVariantAsset>(path, asset));
                }
            }

            found.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            _allAssets = found.ConvertAll(pair => pair.Value);
            return _allAssets;
        }

        private static string FormatFloat(float value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        #endregion
    }

    /// <summary>
    /// .asset 이 임포트·삭제·이동되면 변형 에셋 목록 캐시를 비웁니다.
    /// </summary>
    internal sealed class SpriteSheetVariantAssetPostprocessor : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            if (HasAsset(importedAssets) || HasAsset(deletedAssets) || HasAsset(movedAssets))
            {
                SpriteSheetVariantBaker.InvalidateAssetCache();
            }
        }

        private static bool HasAsset(string[] paths)
        {
            foreach (string path in paths)
            {
                if (path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
