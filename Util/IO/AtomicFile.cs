using System;
using System.IO;
using System.Text;

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// 끊김(앱 종료, 전원 꺼짐)에 안전한 파일 쓰기와 예외 없는 읽기·지우기 도우미입니다.
    /// </summary>
    /// <remarks>
    /// 쓰기는 "임시 파일(경로 + .tmp)에 끝까지 쓰고 디스크까지 내림 → 원래 파일과 바꿈" 순서라 본 파일이 반쯤 쓰인 채로 남지 않습니다.
    /// 백업 경로가 없으면 File.Replace 로 한 번에 바꿉니다(원래 파일이 없으면 File.Move). File.Replace 를 지원하지 않는 플랫폼에서는 지우고 옮기는 방식으로 물러섭니다.
    /// 그 사이에 꺼지면 본 파일 없이 임시 파일만 남으므로, 읽을 때는 <see cref="ReadAllBytesOrNull"/> 처럼 임시 파일을 되살리는 읽기를 쓰세요.
    /// 백업 경로를 주면 기존 본 파일을 백업으로 옮긴 뒤 임시 파일을 본 파일로 올립니다. 그 사이에는 본 파일이 없으므로 읽는 쪽이 백업으로 물러서야 합니다.
    /// 로그는 남기지 않습니다. 호출하는 쪽이 자기 태그로 남기세요(warnTag 를 받는 메서드는 예외).
    /// </remarks>
    public static class AtomicFile
    {
        #region Constants

        /// <summary>쓰는 동안의 임시 파일 접미사.</summary>
        public const string TempSuffix = ".tmp";

        #endregion

        #region Static Fields

        /// <summary>BOM 없는 UTF-8. 쓸 때마다 new UTF8Encoding(false) 를 만들지 않도록 함께 씁니다.</summary>
        public static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        #endregion

        #region Public API - Write

        /// <summary>
        /// 바이트를 끊김에 안전하게 씁니다. 실패하면 예외를 던집니다.
        /// </summary>
        /// <param name="path">본 파일 경로.</param>
        /// <param name="data">쓸 내용.</param>
        /// <param name="backupPath">기존 본 파일을 옮겨 둘 백업 경로. null 이면 백업 없이 바꿉니다.</param>
        /// <param name="createDirectory">false 면 폴더를 만들지 않습니다. 폴더를 직접 관리하는 쪽이 쓸 때마다 파일 시스템을 확인하지 않게 할 때 씁니다.</param>
        public static void WriteAllBytes(string path, byte[] data, string backupPath = null, bool createDirectory = true)
        {
            if (path == null)
            {
                throw new ArgumentNullException(nameof(path));
            }

            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            string temp = path + TempSuffix;
            bool committing = false;
            try
            {
                if (createDirectory)
                {
                    string directory = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }
                }

                using (FileStream stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(data, 0, data.Length);

                    //== OS 버퍼에 머문 채로 바꾸면, 직후 전원이 꺼질 때 내용이 빈 본 파일이 남을 수 있어 디스크까지 내립니다.
                    stream.Flush(true);
                }

                committing = true;
                Commit(temp, path, backupPath);
            }
            catch (Exception)
            {
                //== 바꾸는 도중의 실패라도 본 파일이 사라졌다면 임시 파일이 유일한 완성본이라 지우지 않습니다(읽기가 되살립니다).
                if (!committing || File.Exists(path))
                {
                    TryDelete(temp);
                }

                throw;
            }
        }

        /// <summary>문자열을 BOM 없는 UTF-8 로 끊김에 안전하게 씁니다. 실패하면 예외를 던집니다. null 은 빈 문자열로 씁니다.</summary>
        public static void WriteAllText(string path, string text, string backupPath = null, bool createDirectory = true)
        {
            WriteAllBytes(path, Utf8NoBom.GetBytes(text ?? string.Empty), backupPath, createDirectory);
        }

        /// <summary>바이트를 끊김에 안전하게 씁니다. 실패하면 false(예외를 던지지 않음).</summary>
        public static bool TryWriteAllBytes(string path, byte[] data, string backupPath = null)
        {
            try
            {
                WriteAllBytes(path, data, backupPath);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>문자열을 BOM 없는 UTF-8 로 끊김에 안전하게 씁니다. 실패하면 false(예외를 던지지 않음).</summary>
        public static bool TryWriteAllText(string path, string text, string backupPath = null)
        {
            try
            {
                WriteAllText(path, text, backupPath);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion

        #region Public API - Read

        /// <summary>
        /// 파일을 읽습니다. 없거나 읽을 수 없으면 null. 본 파일이 없고 임시 파일만 있으면(지우고 옮기는 대체 경로에서 중간에 꺼짐) 임시 파일을 본 파일로 옮겨 되살립니다.
        /// 덜 쓰인 임시 파일이 올라올 수도 있으므로 읽는 쪽은 내용을 검사(서명, 해시, JSON 파싱)해야 합니다.
        /// </summary>
        public static byte[] ReadAllBytesOrNull(string path)
        {
            try
            {
                RecoverTemp(path);
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// <see cref="ReadAllBytesOrNull"/> 와 같이 임시 파일을 되살린 뒤 UTF-8 문자열로 읽습니다(BOM 이 있으면 건너뜀). 없거나 읽을 수 없으면 null.
        /// </summary>
        public static string ReadAllTextOrNull(string path)
        {
            try
            {
                RecoverTemp(path);
                return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        #endregion

        #region Public API - Move / Delete

        /// <summary>source 를 destination 으로 옮깁니다. destination 이 있으면 먼저 지웁니다(원자적이지 않음). 실패하면 예외를 던집니다.</summary>
        public static void MoveOverwrite(string source, string destination)
        {
            if (File.Exists(destination))
            {
                File.Delete(destination);
            }

            File.Move(source, destination);
        }

        /// <summary>
        /// 예외 없이 파일을 지웁니다. 지웠으면 true, 없었거나 지우지 못했으면 false.
        /// warnTag 를 주면 실패를 "{warnTag} '{path}' 삭제 실패." 경고로 남깁니다.
        /// </summary>
        public static bool TryDelete(string path, string warnTag = null)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return false;
                }

                File.Delete(path);
                return true;
            }
            catch (Exception exception)
            {
                if (warnTag != null)
                {
                    Log.Warning($"{warnTag} '{path}' 삭제 실패.\n{exception}");
                }

                return false;
            }
        }

        /// <summary>
        /// 예외 없이 폴더를 통째로 지웁니다. 지웠거나 원래 없었으면 true, 지우지 못했으면 false.
        /// warnTag 를 주면 실패를 "{warnTag} '{path}' 삭제 실패." 경고로 남깁니다.
        /// </summary>
        public static bool TryDeleteDirectory(string path, string warnTag = null)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }

                return true;
            }
            catch (Exception exception)
            {
                if (warnTag != null)
                {
                    Log.Warning($"{warnTag} '{path}' 삭제 실패.\n{exception}");
                }

                return false;
            }
        }

        #endregion

        #region Private Helpers

        private static void Commit(string temp, string path, string backupPath)
        {
            if (!File.Exists(path))
            {
                File.Move(temp, path);
                return;
            }

            if (backupPath != null)
            {
                if (File.Exists(backupPath))
                {
                    File.Delete(backupPath);
                }

                File.Move(path, backupPath);
                File.Move(temp, path);
                return;
            }

            try
            {
                File.Replace(temp, path, null);
            }
            catch (PlatformNotSupportedException)
            {
                File.Delete(path);
                File.Move(temp, path);
            }
        }

        //== 본 파일이 없고 임시 파일만 있으면 임시 파일을 본 파일로 올립니다.
        private static void RecoverTemp(string path)
        {
            string temp = path + TempSuffix;
            if (!File.Exists(path) && File.Exists(temp))
            {
                File.Move(temp, path);
            }
        }

        #endregion
    }
}
