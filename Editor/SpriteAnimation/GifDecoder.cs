using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>GIF 를 풀어 낸 결과입니다. 모든 프레임은 논리 화면(Width x Height) 전체 크기로 합성돼 있습니다.</summary>
    public sealed class GifImage
    {
        /// <summary>논리 화면 너비.</summary>
        public int Width;

        /// <summary>논리 화면 높이.</summary>
        public int Height;

        /// <summary>Netscape 반복 확장의 반복 횟수. 0 이면 무한 반복, 확장이 없으면 -1.</summary>
        public int LoopCount = -1;

        /// <summary>합성한 프레임 목록(재생 순서).</summary>
        public readonly List<GifFrame> Frames = new List<GifFrame>();

        /// <summary>무한 반복하는 GIF 인지. 반복 확장이 있고 횟수가 0 일 때만 true 입니다(브라우저와 같은 판단).</summary>
        public bool Loop
        {
            get { return LoopCount == 0; }
        }

        /// <summary>프레임을 Unity 텍스처 순서(아래 줄부터)의 Color32 배열로 바꿉니다.</summary>
        public Color32[] GetPixels32(int frameIndex)
        {
            return GifDecoder.ToColor32BottomUp(Frames[frameIndex].Rgba, Width, Height);
        }
    }

    /// <summary>합성이 끝난 GIF 프레임 하나입니다.</summary>
    public sealed class GifFrame
    {
        /// <summary>논리 화면 전체의 RGBA 픽셀. 위 줄부터, 픽셀마다 R, G, B, A 4 바이트입니다.</summary>
        public byte[] Rgba;

        /// <summary>보여 줄 시간(ms). 파일의 값이 20 ms 보다 짧으면(0, 10 ms 포함) 브라우저처럼 100 ms 입니다.</summary>
        public int DelayMs;

        /// <summary>파일에 적힌 지연(1/100 초). Graphic Control Extension 이 없으면 0.</summary>
        public int RawDelay;

        /// <summary>처리 방법(0~3). 0, 1: 그대로 둠, 2: 배경(투명)으로 지움, 3: 이전 상태로 되돌림.</summary>
        public int Disposal;

        /// <summary>이 프레임이 그린 영역(논리 화면 기준, 위 줄이 0). 화면 밖은 잘려 있습니다.</summary>
        public int X;

        public int Y;

        public int RectWidth;

        public int RectHeight;
    }

    /// <summary>
    /// 외부 도구 없이 GIF(87a, 89a)를 풀어 프레임마다 논리 화면 전체 크기의 RGBA 그림으로 합성합니다. Unity 텍스처 API 를 쓰지 않는 순수 C# 이라 다른 환경으로 옮겨 시험할 수 있습니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 전역·지역 색상표, 인터레이스, LZW(코드 길이 증가, Clear·End 코드, 표가 4096 개로 찬 뒤 Clear 를 늦게 보내는 경우)를 처리합니다.
    /// 표가 차면 더는 항목을 넣지 않고 12 비트로 계속 읽으며, 다음 Clear 에서 처음 상태로 돌아갑니다.
    /// 데이터가 중간에 끊기거나 잘못된 코드가 나오면 그 프레임은 거기까지 그리고, 그 뒤 블록이 망가졌으면 읽은 프레임까지만 돌려줍니다.
    /// </para>
    /// <para>
    /// 합성 규칙(Pillow 의 RGBA 변환과 같은 결과를 목표로 함):
    /// 처음 화면은 완전히 투명합니다. 투명 색 번호(Graphic Control Extension)의 픽셀은 그리지 않아 아래 내용이 남고, 나머지 픽셀은 불투명하게 덮습니다.
    /// 프레임 영역이 화면보다 작으면 그 영역만 그립니다. 처리 방법 2 는 다음 프레임을 그리기 전에 그 영역을 투명하게 지우고, 3 은 그 프레임을 그리기 전 상태로 되돌립니다.
    /// </para>
    /// <para>
    /// Pillow 와 다른 점: 처리 방법 2 에서 GIF 에 투명 색이 없으면 Pillow 는 배경 색(불투명)으로 채우지만 여기서는 브라우저처럼 투명하게 지웁니다.
    /// 첫 프레임이 화면 전체를 덮지 않을 때 남는 부분도 투명입니다. 화면 밖으로 나간 프레임 영역은 잘라 냅니다(Pillow 는 화면을 키움).
    /// </para>
    /// <para>
    /// 지연이 20 ms 보다 짧으면(0, 10 ms) 브라우저처럼 100 ms 로 봅니다. 0 은 gif_to_sheet.py(Pillow 값이 0 이면 100)와 같고, 10 ms 는 Pillow 와 다릅니다(Pillow 는 10 을 그대로 줌).
    /// 원래 값은 RawDelay 에 남습니다.
    /// 반복: Netscape 2.0(또는 ANIMEXTS1.0) 확장의 횟수가 0 이면 무한 반복으로 봅니다. 확장이 없거나 횟수가 1 이상이면 반복하지 않는 것으로 봅니다.
    /// </para>
    /// </remarks>
    public static class GifDecoder
    {
        #region Constants

        private const int MaxCodes = 4096;
        private const int DefaultDelayMs = 100;

        //== 이보다 짧은 지연은 브라우저처럼 DefaultDelayMs 로 늘립니다.
        private const int MinDelayMs = 20;

        //== 논리 화면 크기 상한. 잘못된 파일로 큰 메모리를 잡는 것을 막습니다.
        private const int MaxSide = 8192;

        #endregion

        #region Nested Types

        //== 읽는 위치를 들고 다니는 바이트 읽기. 끝을 넘으면 EndOfData 를 던집니다.
        private sealed class Reader
        {
            private readonly byte[] _data;
            public int Position;

            public Reader(byte[] data)
            {
                _data = data;
            }

            public bool HasMore
            {
                get { return Position < _data.Length; }
            }

            public int ReadByte()
            {
                if (Position >= _data.Length)
                {
                    throw new EndOfData();
                }

                return _data[Position++];
            }

            public int ReadUInt16()
            {
                int low = ReadByte();
                int high = ReadByte();
                return low | (high << 8);
            }

            public byte[] ReadBytes(int count)
            {
                if (Position + count > _data.Length)
                {
                    throw new EndOfData();
                }

                byte[] result = new byte[count];
                Array.Copy(_data, Position, result, 0, count);
                Position += count;
                return result;
            }

            //== 하위 블록(길이 바이트 + 내용)들을 0 길이 블록까지 이어 붙입니다. 끝이 잘렸으면 읽은 만큼 돌려줍니다.
            public byte[] ReadSubBlocks()
            {
                List<byte> buffer = new List<byte>();
                while (Position < _data.Length)
                {
                    int size = _data[Position++];
                    if (size == 0)
                    {
                        return buffer.ToArray();
                    }

                    int available = Math.Min(size, _data.Length - Position);
                    for (int i = 0; i < available; i++)
                    {
                        buffer.Add(_data[Position + i]);
                    }

                    Position += available;
                }

                return buffer.ToArray();
            }

            public void SkipSubBlocks()
            {
                while (Position < _data.Length)
                {
                    int size = _data[Position++];
                    if (size == 0)
                    {
                        return;
                    }

                    Position += size;
                }
            }
        }

        private sealed class EndOfData : Exception
        {
        }

        #endregion

        #region Public API

        /// <summary>파일의 지연(1/100 초)이 너무 짧아 100 ms 로 늘렸는지.</summary>
        public static bool IsDelayClamped(int rawDelay)
        {
            return rawDelay * 10 < MinDelayMs;
        }

        /// <summary>GIF 파일 내용을 풉니다. GIF 가 아니거나 프레임이 하나도 없으면 FormatException 을 던집니다.</summary>
        public static GifImage Decode(byte[] data)
        {
            if (data == null || data.Length < 13 || data[0] != 'G' || data[1] != 'I' || data[2] != 'F')
            {
                throw new FormatException("GIF 파일이 아닙니다.");
            }

            Reader reader = new Reader(data);
            reader.Position = 6;
            GifImage image = new GifImage();
            image.Width = reader.ReadUInt16();
            image.Height = reader.ReadUInt16();
            int screenFlags = reader.ReadByte();
            reader.ReadByte();
            reader.ReadByte();
            if (image.Width <= 0 || image.Height <= 0 || image.Width > MaxSide || image.Height > MaxSide)
            {
                throw new FormatException($"GIF 화면 크기({image.Width}x{image.Height})가 올바르지 않습니다.");
            }

            byte[] globalPalette = null;
            int globalCount = 0;
            if ((screenFlags & 0x80) != 0)
            {
                globalCount = 1 << ((screenFlags & 0x07) + 1);
                globalPalette = reader.ReadBytes(globalCount * 3);
            }

            int pixelCount = image.Width * image.Height;
            byte[] canvas = new byte[pixelCount * 4];
            byte[] saved = null;

            //== 다음 이미지에 적용할 Graphic Control Extension 값.
            int delay = 0;
            int disposal = 0;
            int transparentIndex = -1;

            //== 앞 프레임의 처리 방법과 영역. 다음 프레임을 그리기 전에 적용합니다.
            int previousDisposal = 0;
            int previousX = 0;
            int previousY = 0;
            int previousWidth = 0;
            int previousHeight = 0;

            try
            {
                while (reader.HasMore)
                {
                    int block = reader.ReadByte();
                    if (block == 0x3B)
                    {
                        break;
                    }

                    if (block == 0x21)
                    {
                        int label = reader.ReadByte();
                        if (label == 0xF9)
                        {
                            byte[] control = reader.ReadSubBlocks();
                            if (control.Length >= 4)
                            {
                                int flags = control[0];
                                disposal = (flags >> 2) & 0x07;
                                delay = control[1] | (control[2] << 8);
                                transparentIndex = (flags & 0x01) != 0 ? control[3] : -1;
                            }
                        }
                        else if (label == 0xFF)
                        {
                            ReadApplicationExtension(reader, image);
                        }
                        else
                        {
                            reader.SkipSubBlocks();
                        }

                        continue;
                    }

                    if (block != 0x2C)
                    {
                        //== 알 수 없는 블록이면 그 뒤는 믿을 수 없으므로 읽은 프레임까지만 씁니다.
                        break;
                    }

                    int x = reader.ReadUInt16();
                    int y = reader.ReadUInt16();
                    int width = reader.ReadUInt16();
                    int height = reader.ReadUInt16();
                    int flagsByte = reader.ReadByte();
                    bool interlaced = (flagsByte & 0x40) != 0;
                    byte[] palette = globalPalette;
                    int paletteCount = globalCount;
                    if ((flagsByte & 0x80) != 0)
                    {
                        paletteCount = 1 << ((flagsByte & 0x07) + 1);
                        palette = reader.ReadBytes(paletteCount * 3);
                    }

                    int minCodeSize = reader.ReadByte();
                    byte[] compressed = reader.ReadSubBlocks();

                    //== 1. 앞 프레임의 처리 방법을 적용합니다.
                    if (previousDisposal == 2)
                    {
                        ClearRect(canvas, image.Width, image.Height, previousX, previousY, previousWidth, previousHeight);
                    }
                    else if (previousDisposal == 3 && saved != null)
                    {
                        Array.Copy(saved, canvas, canvas.Length);
                    }

                    //== 2. 이 프레임이 "이전 상태로 되돌림" 이면 그리기 전 상태를 남깁니다.
                    if (disposal == 3)
                    {
                        if (saved == null)
                        {
                            saved = new byte[canvas.Length];
                        }

                        Array.Copy(canvas, saved, canvas.Length);
                    }

                    //== 3. 풀어서 그립니다.
                    byte[] indices = new byte[Math.Max(0, width * height)];
                    int decoded = width > 0 && height > 0 ? DecodeLzw(compressed, minCodeSize, indices) : 0;
                    DrawIndices(canvas, image.Width, image.Height, x, y, width, height, interlaced, indices, decoded, palette, paletteCount, transparentIndex);

                    GifFrame frame = new GifFrame
                    {
                        Rgba = (byte[])canvas.Clone(),
                        RawDelay = delay,
                        DelayMs = delay * 10 >= MinDelayMs ? delay * 10 : DefaultDelayMs,
                        Disposal = disposal,
                    };
                    ClipRect(image.Width, image.Height, x, y, width, height, out frame.X, out frame.Y, out frame.RectWidth, out frame.RectHeight);
                    image.Frames.Add(frame);

                    previousDisposal = disposal;
                    previousX = x;
                    previousY = y;
                    previousWidth = width;
                    previousHeight = height;

                    //== Graphic Control Extension 은 바로 다음 이미지 하나에만 적용됩니다.
                    delay = 0;
                    disposal = 0;
                    transparentIndex = -1;
                }
            }
            catch (EndOfData)
            {
                //== 끝이 잘린 파일은 읽은 프레임까지만 씁니다.
            }

            if (image.Frames.Count == 0)
            {
                throw new FormatException("GIF 에 프레임이 없습니다.");
            }

            return image;
        }

        /// <summary>위 줄부터의 RGBA 바이트를 Unity 텍스처 순서(아래 줄부터)의 Color32 배열로 바꿉니다.</summary>
        public static Color32[] ToColor32BottomUp(byte[] rgba, int width, int height)
        {
            Color32[] pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                int source = y * width * 4;
                int target = (height - 1 - y) * width;
                for (int x = 0; x < width; x++)
                {
                    int s = source + x * 4;
                    pixels[target + x] = new Color32(rgba[s], rgba[s + 1], rgba[s + 2], rgba[s + 3]);
                }
            }

            return pixels;
        }

        #endregion

        #region Private Helpers - Blocks

        //== NETSCAPE2.0 (또는 ANIMEXTS1.0) 의 하위 블록 [1, 횟수 low, 횟수 high] 에서 반복 횟수를 읽습니다. 나머지 응용 확장은 건너뜁니다.
        private static void ReadApplicationExtension(Reader reader, GifImage image)
        {
            byte[] identifier = ReadOneSubBlock(reader);
            if (identifier == null)
            {
                return;
            }

            string name = identifier.Length >= 11 ? System.Text.Encoding.ASCII.GetString(identifier, 0, 11) : string.Empty;
            bool isLoop = name == "NETSCAPE2.0" || name == "ANIMEXTS1.0";
            while (true)
            {
                byte[] sub = ReadOneSubBlock(reader);
                if (sub == null)
                {
                    return;
                }

                if (isLoop && sub.Length >= 3 && sub[0] == 1)
                {
                    image.LoopCount = sub[1] | (sub[2] << 8);
                }
            }
        }

        //== 하위 블록 하나. 0 길이 종료 블록이면 null.
        private static byte[] ReadOneSubBlock(Reader reader)
        {
            int size = reader.ReadByte();
            return size == 0 ? null : reader.ReadBytes(size);
        }

        #endregion

        #region Private Helpers - Lzw

        /// <summary>
        /// GIF LZW 데이터를 색 번호로 풉니다. 채운 픽셀 수를 돌려줍니다. 비트는 낮은 쪽부터 읽습니다.
        /// 표가 4096 개로 차면 항목을 더 넣지 않고 12 비트로 계속 읽습니다(인코더가 Clear 를 늦게 보내는 경우). 잘못된 코드가 나오면 거기서 멈춥니다.
        /// </summary>
        internal static int DecodeLzw(byte[] data, int minCodeSize, byte[] output)
        {
            if (minCodeSize < 1 || minCodeSize > 11)
            {
                return 0;
            }

            int clearCode = 1 << minCodeSize;
            int endCode = clearCode + 1;
            short[] prefix = new short[MaxCodes];
            byte[] suffix = new byte[MaxCodes];
            byte[] first = new byte[MaxCodes];
            ushort[] length = new ushort[MaxCodes];
            byte[] stack = new byte[MaxCodes + 1];
            for (int i = 0; i < clearCode; i++)
            {
                prefix[i] = -1;
                suffix[i] = (byte)i;
                first[i] = (byte)i;
                length[i] = 1;
            }

            int codeSize = minCodeSize + 1;
            int nextCode = endCode + 1;
            int previous = -1;
            int written = 0;
            int bitBuffer = 0;
            int bitCount = 0;
            int position = 0;

            while (written < output.Length)
            {
                //== 코드 하나만큼 비트를 채웁니다. 데이터가 끝났으면 멈춥니다.
                while (bitCount < codeSize)
                {
                    if (position >= data.Length)
                    {
                        return written;
                    }

                    bitBuffer |= data[position++] << bitCount;
                    bitCount += 8;
                }

                int code = bitBuffer & ((1 << codeSize) - 1);
                bitBuffer >>= codeSize;
                bitCount -= codeSize;

                if (code == clearCode)
                {
                    codeSize = minCodeSize + 1;
                    nextCode = endCode + 1;
                    previous = -1;
                    continue;
                }

                if (code == endCode)
                {
                    break;
                }

                if (previous < 0)
                {
                    //== Clear 직후 첫 코드는 색 번호여야 합니다.
                    if (code >= clearCode)
                    {
                        break;
                    }

                    output[written++] = (byte)code;
                    previous = code;
                    continue;
                }

                if (code < nextCode)
                {
                    //== 표에 있는 코드(Clear, End 는 위에서 처리): 앞 문자열 + 이 문자열의 첫 글자를 넣습니다. 표가 찼으면 넣지 않습니다.
                    AddEntry(prefix, suffix, first, length, ref nextCode, previous, first[code]);
                }
                else if (code == nextCode && nextCode < MaxCodes)
                {
                    //== 아직 표에 없는 코드(KwKwK): 앞 문자열 + 앞 문자열의 첫 글자.
                    AddEntry(prefix, suffix, first, length, ref nextCode, previous, first[previous]);
                }
                else
                {
                    break;
                }

                written = WriteString(code, prefix, suffix, length, stack, output, written);
                previous = code;

                //== 다음 코드가 지금 길이로 나타낼 수 없게 되면 한 비트 늘립니다(최대 12 비트).
                if (nextCode == (1 << codeSize) && codeSize < 12)
                {
                    codeSize++;
                }
            }

            return written;
        }

        private static void AddEntry(short[] prefix, byte[] suffix, byte[] first, ushort[] length, ref int nextCode, int previous, byte last)
        {
            //== 표가 찼으면 넣지 않습니다(Clear 가 늦게 오는 경우).
            if (nextCode >= MaxCodes)
            {
                return;
            }

            prefix[nextCode] = (short)previous;
            suffix[nextCode] = last;
            first[nextCode] = first[previous];
            length[nextCode] = (ushort)(length[previous] + 1);
            nextCode++;
        }

        private static int WriteString(int code, short[] prefix, byte[] suffix, ushort[] length, byte[] stack, byte[] output, int written)
        {
            int count = length[code];
            int cursor = code;
            for (int i = count - 1; i >= 0; i--)
            {
                stack[i] = suffix[cursor];
                cursor = prefix[cursor];
            }

            int copy = Math.Min(count, output.Length - written);
            Array.Copy(stack, 0, output, written, copy);
            return written + copy;
        }

        #endregion

        #region Private Helpers - Compose

        //== 색 번호를 화면에 그립니다. 투명 번호는 건너뛰고, 색상표 밖 번호는 검정으로 칠합니다. 인터레이스면 줄 순서를 바꿉니다.
        private static void DrawIndices(byte[] canvas, int screenWidth, int screenHeight, int frameX, int frameY, int width, int height, bool interlaced, byte[] indices, int count, byte[] palette, int paletteCount, int transparentIndex)
        {
            if (width <= 0 || height <= 0)
            {
                return;
            }

            int[] rowOrder = BuildRowOrder(height, interlaced);
            for (int i = 0; i < count; i++)
            {
                int row = rowOrder[i / width];
                int column = i % width;
                int x = frameX + column;
                int y = frameY + row;
                if (x >= screenWidth || y >= screenHeight)
                {
                    continue;
                }

                int index = indices[i];
                if (index == transparentIndex)
                {
                    continue;
                }

                int target = (y * screenWidth + x) * 4;
                if (palette != null && index < paletteCount)
                {
                    canvas[target] = palette[index * 3];
                    canvas[target + 1] = palette[index * 3 + 1];
                    canvas[target + 2] = palette[index * 3 + 2];
                }
                else if (palette == null)
                {
                    //== 색상표가 하나도 없으면 회색 단계로 봅니다.
                    canvas[target] = (byte)index;
                    canvas[target + 1] = (byte)index;
                    canvas[target + 2] = (byte)index;
                }
                else
                {
                    canvas[target] = 0;
                    canvas[target + 1] = 0;
                    canvas[target + 2] = 0;
                }

                canvas[target + 3] = 255;
            }
        }

        //== 풀린 순서의 n 번째 줄이 실제 몇 번째 줄인지. 인터레이스는 0 부터 8 줄마다, 4 부터 8 줄마다, 2 부터 4 줄마다, 1 부터 2 줄마다입니다.
        internal static int[] BuildRowOrder(int height, bool interlaced)
        {
            int[] order = new int[height];
            if (!interlaced)
            {
                for (int i = 0; i < height; i++)
                {
                    order[i] = i;
                }

                return order;
            }

            int[] starts = { 0, 4, 2, 1 };
            int[] steps = { 8, 8, 4, 2 };
            int n = 0;
            for (int pass = 0; pass < 4; pass++)
            {
                for (int row = starts[pass]; row < height; row += steps[pass])
                {
                    order[n++] = row;
                }
            }

            return order;
        }

        private static void ClearRect(byte[] canvas, int screenWidth, int screenHeight, int x, int y, int width, int height)
        {
            ClipRect(screenWidth, screenHeight, x, y, width, height, out int cx, out int cy, out int cw, out int ch);
            for (int row = cy; row < cy + ch; row++)
            {
                Array.Clear(canvas, (row * screenWidth + cx) * 4, cw * 4);
            }
        }

        private static void ClipRect(int screenWidth, int screenHeight, int x, int y, int width, int height, out int cx, out int cy, out int cw, out int ch)
        {
            cx = Math.Min(Math.Max(0, x), screenWidth);
            cy = Math.Min(Math.Max(0, y), screenHeight);
            cw = Math.Max(0, Math.Min(screenWidth, x + width) - cx);
            ch = Math.Max(0, Math.Min(screenHeight, y + height) - cy);
        }

        #endregion
    }
}
