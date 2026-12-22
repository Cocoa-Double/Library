using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// 로컬 폴더의 파일을 읽는 전송입니다. 테스트, 샘플, 서버 없이 게시 결과를 확인할 때 씁니다.
    /// </summary>
    /// <remarks>
    /// 주소는 절대 경로, file:// 주소, 또는 생성자에 준 폴더 기준 상대 경로입니다. 폴더 밖을 가리키는 상대 경로('..')는 거부합니다.
    /// 실제 배포에는 쓰지 마세요. 모바일에서 다른 앱이 쓸 수 있는 폴더를 가리키면 서명만이 유일한 방어입니다.
    /// </remarks>
    public sealed class FolderPatchTransport : IPatchTransport
    {
        #region Fields

        private readonly string _root;

        #endregion

        #region Constructors

        /// <param name="root">상대 주소의 기준 폴더. null 이면 상대 주소를 받지 않습니다.</param>
        public FolderPatchTransport(string root = null)
        {
            _root = root;
        }

        #endregion

        #region Public API

        public Task<PatchFetchResult> FetchAsync(string url, long maxBytes, int stallTimeoutSeconds, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Resolve(url);
            if (path == null)
            {
                return Task.FromResult(PatchFetchResult.Fail($"읽을 수 없는 주소입니다: {url}"));
            }

            try
            {
                if (!File.Exists(path))
                {
                    return Task.FromResult(PatchFetchResult.Fail($"파일이 없습니다: {path}", 404));
                }

                //== 상한을 넘는 파일은 읽지 않습니다.
                if (maxBytes > 0 && new FileInfo(path).Length > maxBytes)
                {
                    return Task.FromResult(PatchFetchResult.Exceeded(maxBytes));
                }

                return Task.FromResult(PatchFetchResult.Ok(File.ReadAllBytes(path)));
            }
            catch (Exception e)
            {
                return Task.FromResult(PatchFetchResult.Fail(e.Message));
            }
        }

        #endregion

        #region Private Helpers

        private string Resolve(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }

            if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    return new Uri(url).LocalPath;
                }
                catch (UriFormatException)
                {
                    return null;
                }
            }

            if (Path.IsPathRooted(url))
            {
                return url;
            }

            if (_root == null || url.Contains(".."))
            {
                return null;
            }

            return Path.Combine(_root, url.Replace('/', Path.DirectorySeparatorChar));
        }

        #endregion
    }
}
