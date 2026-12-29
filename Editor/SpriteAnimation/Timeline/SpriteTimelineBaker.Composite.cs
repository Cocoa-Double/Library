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
    //== 구간마다 레이어 픽셀을 겹쳐 그림을 만들고 같은 그림을 찾습니다.
    public static partial class SpriteTimelineBaker
    {
        #region Private Helpers - Composite

        //== 구간의 레이어를 아래부터 겹칩니다. 좌표는 원점(맨 아래 레이어의 반올림한 피벗)이 0 인 정수 픽셀(오른쪽, 위쪽 양수)입니다.
        //== 같은 스프라이트를 같은 자리에 놓은 구간은 앞서 만든 그림을 다시 씁니다.
        private static Composite BuildComposite(SpriteTimelineResolver.Segment segment, BakeContext context)
        {
            StringBuilder key = context.KeyBuilder;
            key.Clear();
            foreach (SpriteTimelineResolver.PlacedLayer placed in segment.Layers)
            {
                key.Append(placed.Sprite.GetInstanceID()).Append(':').Append(placed.Placement.x).Append(',').Append(placed.Placement.y).Append(';');
            }

            //== 메모는 픽셀만 공유합니다. 같은 스프라이트를 쓰는 프레임이라도 기준점은 다를 수 있으므로, 기준점이 다르면 픽셀을 공유하는 얕은 복사본에 이 구간의 기준점을 붙입니다.
            string memoKey = key.ToString();
            if (context.CompositeMemo.TryGetValue(memoKey, out Composite memo))
            {
                if (SameSockets(memo.Sockets, segment.Sockets))
                {
                    return memo;
                }

                return new Composite { Pixels = memo.Pixels, Width = memo.Width, Height = memo.Height, Pivot = memo.Pivot, Hash = memo.Hash, Sockets = segment.Sockets };
            }

            RectInt bounds = new RectInt(0, 0, 1, 1);
            for (int i = 0; i < segment.Layers.Count; i++)
            {
                SpriteTimelineResolver.PlacedLayer placed = segment.Layers[i];
                RectInt rect = new RectInt(placed.Origin, placed.TextureRect.size);
                bounds = i == 0 ? rect : PixelOps.Union(bounds, rect);
            }

            //== 블록 위치를 크게 잘못 넣으면 그림이 커져 메모리를 많이 잡으므로 크기를 먼저 확인합니다.
            int width = Mathf.Max(1, bounds.width);
            int height = Mathf.Max(1, bounds.height);
            if (width > context.MaxSize || height > context.MaxSize || (long)width * height > MaxCompositeArea)
            {
                throw new SpriteBakeException($"{segment.StartMs} ms 구간의 겹친 그림({width}x{height})이 최대 크기 {context.MaxSize} 를 넘습니다. 블록 위치(offset)를 확인하세요.");
            }

            int area = width * height;
            if (context.Scratch.Length < area)
            {
                context.Scratch = new Color32[area];
            }
            else
            {
                Array.Clear(context.Scratch, 0, area);
            }

            Color32[] pixels = context.Scratch;
            foreach (SpriteTimelineResolver.PlacedLayer placed in segment.Layers)
            {
                TexturePixels texture = GetTexturePixels(context, placed.Sprite.texture);
                RectInt source = placed.TextureRect;
                if (source.x < 0 || source.y < 0 || source.xMax > texture.Width || source.yMax > texture.Height)
                {
                    throw new SpriteBakeException($"프레임 '{placed.Frame.name}' 의 스프라이트 영역이 텍스처 밖입니다. 시트를 다시 구워 보세요.");
                }

                int destX = placed.Origin.x - bounds.x;
                int destY = placed.Origin.y - bounds.y;
                for (int y = 0; y < source.height; y++)
                {
                    int sourceRow = (source.y + y) * texture.Width + source.x;
                    int destRow = (destY + y) * width + destX;
                    for (int x = 0; x < source.width; x++)
                    {
                        pixels[destRow + x] = Blend(pixels[destRow + x], texture.Pixels[sourceRow + x]);
                    }
                }
            }

            Composite composite = Crop(pixels, width, height, context.Trim, out int minX, out int minY);
            composite.Sockets = segment.Sockets;

            //== 실제 피벗 = 원점(0) + 첫 레이어의 피벗 소수. 그림 왼쪽 아래 기준으로 바꿉니다.
            composite.Pivot = new Vector2(-(bounds.x + minX), -(bounds.y + minY)) + segment.PivotFraction;
            if (composite.Width == 1 && composite.Height == 1 && composite.Pixels[0].a == 0)
            {
                composite.Pivot = segment.PivotFraction;
            }

            composite.Hash = PixelOps.Hash(composite.Pixels, composite.Width, composite.Height, composite.Pivot);
            context.CompositeMemo.Add(memoKey, composite);
            return composite;
        }

        //== 투명한 가장자리를 잘라 냅니다(trim). 모두 투명하면 1x1 로 남깁니다. 투명 픽셀의 색은 지워 번짐과 같은 그림 찾기의 흔들림을 막습니다.
        private static Composite Crop(Color32[] pixels, int width, int height, bool trim, out int minX, out int minY)
        {
            RectInt bounds = new RectInt(0, 0, width, height);
            Composite composite = new Composite();
            if (trim && !PixelOps.TryFindOpaqueBounds(pixels, width, height, 0, out bounds))
            {
                minX = 0;
                minY = 0;
                composite.Pixels = new Color32[1];
                composite.Width = 1;
                composite.Height = 1;
                return composite;
            }

            Color32[] trimmed = PixelOps.CopyRect(pixels, width, bounds);
            PixelOps.ClearTransparentRgb(trimmed);
            minX = bounds.x;
            minY = bounds.y;
            composite.Pixels = trimmed;
            composite.Width = bounds.width;
            composite.Height = bounds.height;
            return composite;
        }

        //== 예전에 구운 프레임의 그림을 지금 텍스처에서 그대로 읽어 옵니다(실패한 타임라인의 결과를 남길 때).
        private static Composite CompositeFromSprite(SpriteFrame frame, BakeContext context)
        {
            Sprite sprite = frame.sprite;
            TexturePixels texture = GetTexturePixels(context, sprite.texture);
            Rect rect = sprite.rect;
            int x0 = SpriteTimelineResolver.RoundToInt(rect.x);
            int y0 = SpriteTimelineResolver.RoundToInt(rect.y);
            int width = Mathf.Max(1, SpriteTimelineResolver.RoundToInt(rect.width));
            int height = Mathf.Max(1, SpriteTimelineResolver.RoundToInt(rect.height));
            if (x0 < 0 || y0 < 0 || x0 + width > texture.Width || y0 + height > texture.Height)
            {
                throw new SpriteBakeException($"예전 결과 프레임 '{frame.name}' 의 영역이 텍스처 밖입니다. 이 타임라인을 고쳐 다시 구우세요.");
            }

            Color32[] pixels = PixelOps.CopyRect(texture.Pixels, texture.Width, new RectInt(x0, y0, width, height));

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

            Composite composite = new Composite { Pixels = pixels, Width = width, Height = height, Pivot = sprite.pivot, Sockets = sockets };
            composite.Hash = PixelOps.Hash(pixels, width, height, composite.Pivot);
            return composite;
        }

        //== 위 픽셀(src)을 아래 픽셀(dst) 위에 겹칩니다. 알파 255 는 바꾸고, 0 은 건너뛰고, 그 사이는 일반 알파 합성을 정수로 반올림합니다.
        //== outA255 = sa*255 + da*(255-sa), a = (outA255+127)/255, c = (sc*sa*255 + dc*da*(255-sa) + outA255/2) / outA255 (정수 나눗셈).
        private static Color32 Blend(Color32 dst, Color32 src)
        {
            if (src.a == 255)
            {
                return src;
            }

            if (src.a == 0)
            {
                return dst;
            }

            int sa = src.a;
            int dstWeight = dst.a * (255 - sa);
            int outA255 = sa * 255 + dstWeight;
            int half = outA255 / 2;
            return new Color32(
                (byte)((src.r * sa * 255 + dst.r * dstWeight + half) / outA255),
                (byte)((src.g * sa * 255 + dst.g * dstWeight + half) / outA255),
                (byte)((src.b * sa * 255 + dst.b * dstWeight + half) / outA255),
                (byte)((outA255 + 127) / 255));
        }

        //== 텍스처 파일에서 원본 픽셀을 읽어 둡니다. 임포트 크기가 원본과 다르면 스프라이트 좌표가 어긋나므로 굽지 않습니다.
        private static TexturePixels GetTexturePixels(BakeContext context, Texture2D texture)
        {
            if (context.PixelCache.TryGetValue(texture, out TexturePixels found))
            {
                return found;
            }

            string path = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(path))
            {
                throw new SpriteBakeException($"텍스처 '{texture.name}' 가 프로젝트 에셋이 아니라 읽을 수 없습니다.");
            }

            Color32[] pixels = SpriteSheetBaker.ReadPixels(path, out int width, out int height, context.Report);
            if (pixels == null)
            {
                throw new SpriteBakeException($"텍스처 '{path}' 를 읽을 수 없습니다.");
            }

            if (width != texture.width || height != texture.height)
            {
                throw new SpriteBakeException($"텍스처 '{path}' 의 원본 크기({width}x{height})가 임포트된 크기({texture.width}x{texture.height})와 다릅니다. 임포트 최대 크기를 원본보다 크게 하세요.");
            }

            found = new TexturePixels { Pixels = pixels, Width = width, Height = height };
            context.PixelCache.Add(texture, found);
            return found;
        }

        //== 픽셀, 크기, 피벗, 기준점이 모두 같은 결과 프레임.
        private static OutputFrame FindSameFrame(Dictionary<ulong, List<OutputFrame>> frameByHash, Composite image)
        {
            if (!frameByHash.TryGetValue(image.Hash, out List<OutputFrame> candidates))
            {
                return null;
            }

            foreach (OutputFrame candidate in candidates)
            {
                if ((ReferenceEquals(candidate.Image, image) || SameImage(candidate.Image, image)) && SameSockets(candidate.Image.Sockets, image.Sockets))
                {
                    return candidate;
                }
            }

            return null;
        }

        //== 픽셀과 피벗이 같은 그림은 텍스처에 한 번만 넣습니다(타임라인이 달라도).
        private static void AttachUnique(OutputFrame output, Dictionary<ulong, List<Unique>> uniqueByHash, List<Unique> uniques)
        {
            if (!uniqueByHash.TryGetValue(output.Image.Hash, out List<Unique> candidates))
            {
                candidates = new List<Unique>();
                uniqueByHash.Add(output.Image.Hash, candidates);
            }

            Unique match = null;
            foreach (Unique candidate in candidates)
            {
                if (ReferenceEquals(candidate.Image.Pixels, output.Image.Pixels) || SameImage(candidate.Image, output.Image))
                {
                    match = candidate;
                    break;
                }
            }

            if (match == null)
            {
                Composite image = output.Image;
                match = new Unique { Name = output.Name, Image = image, Pixels = image.Pixels, Width = image.Width, Height = image.Height, Pivot = image.Pivot, Hash = image.Hash };
                candidates.Add(match);
                uniques.Add(match);
            }

            match.Frames.Add(output);
            output.Unique = match;
        }

        private static bool SameImage(Composite a, Composite b)
        {
            return a.Width == b.Width && a.Height == b.Height && a.Pivot == b.Pivot && PixelOps.SamePixels(a.Pixels, b.Pixels);
        }

        private static bool SameSockets(List<SpriteSocket> a, List<SpriteSocket> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i].name, b[i].name, StringComparison.Ordinal) || a[i].position != b[i].position)
                {
                    return false;
                }
            }

            return true;
        }

        #endregion
    }
}
