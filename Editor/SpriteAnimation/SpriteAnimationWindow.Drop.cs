using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 시트 만들기 영역에 끌어 놓은 경로 확인과 안내.
    public sealed partial class SpriteAnimationWindow
    {
        #region Private Helpers - Drop

        //== 창 어디에 놓아도 받습니다. 창 안에서 시작한 프레임·시트·애니메이션 끌기는 건드리지 않습니다.
        //== DragUpdated 에서 쓸 수 있는지 먼저 판단하고, 쓸 수 없으면 Rejected 로 보이며 아무 상태도 바꾸지 않습니다.
        private void HandleWindowDrop(Rect area)
        {
            UnityEngine.Event current = UnityEngine.Event.current;
            if (current.type == EventType.DragExited)
            {
                ClearDropCheck();
                ClearDropHint();
                return;
            }

            if ((current.type != EventType.DragUpdated && current.type != EventType.DragPerform) || !area.Contains(current.mousePosition))
            {
                return;
            }

            if (DragAndDrop.GetGenericData(DragKey) != null || SpriteSceneCreator.IsOwnDrag())
            {
                return;
            }

            //== Project 창의 시트 에셋 하나면 그 시트를 엽니다.
            UnityEngine.Object[] objects = DragAndDrop.objectReferences;
            if (objects != null && objects.Length == 1 && objects[0] is SpriteSheetAsset droppedSheet)
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Link;
                if (current.type == EventType.DragPerform)
                {
                    DragAndDrop.AcceptDrag();
                    ResetCreateState();
                    SelectSheet(droppedSheet);
                }

                current.Use();
                return;
            }

            string[] paths = DragAndDrop.paths;
            if (paths == null || paths.Length == 0)
            {
                return;
            }

            //== 같은 끌기의 같은 경로 묶음이면 지난 판단을 씁니다(경로 수와 내용 해시로 비교). 끝 알림을 받지 못했을 때를 위해 잠시(0.5 초) 이벤트가 없었으면 다시 봅니다.
            int hash = HashPaths(paths);
            double now = EditorApplication.timeSinceStartup;
            bool isSameDrag = _hasDropCheck && _dropCheckCount == paths.Length && _dropCheckHash == hash && now - _dropCheckTime < 0.5d;
            _dropCheckTime = now;
            if (!isSameDrag)
            {
                //== 한 텍스처의 스프라이트 여러 개를 끌면 같은 경로가 되풀이되므로 한 번씩만 봅니다(나눈 텍스처 하나로 처리). 순서는 처음 나온 순서입니다.
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                List<string> unique = new List<string>(paths.Length);
                foreach (string path in paths)
                {
                    if (seen.Add(path))
                    {
                        unique.Add(path);
                    }
                }

                _hasDropCheck = true;
                _dropCheckCount = paths.Length;
                _dropCheckHash = hash;
                _dropCheckPaths = unique.ToArray();
                _dropCheckReason = CheckDroppable(_dropCheckPaths);
            }

            paths = _dropCheckPaths;
            string reason = _dropCheckReason;
            if (current.type == EventType.DragPerform)
            {
                ClearDropCheck();
            }

            if (reason != null)
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Rejected;
                SetDropHint(reason);
                current.Use();
                return;
            }

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            SetDropHint(null);
            if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                ClearDropHint();

                //== 시트가 열려 있고 GIF·이미지만 놓았으면 이 시트에 더할지 새 시트를 만들지 고르게 합니다. 놓을 수 있는지는 방금 확인했습니다.
                AcceptPaths(new List<string>(paths), _sheet != null && !IsCreating, true);
            }

            current.Use();
        }

        private void ClearDropCheck()
        {
            _hasDropCheck = false;
            _dropCheckPaths = null;
            _dropCheckReason = null;
        }

        private static int HashPaths(string[] paths)
        {
            unchecked
            {
                int hash = 17;
                foreach (string path in paths)
                {
                    hash = hash * 31 + (path != null ? StringComparer.Ordinal.GetHashCode(path) : 0);
                }

                return hash;
            }
        }

        //== 놓을 수 있으면 null, 없으면 이유. 프로젝트 안 경로는 DetectKind 로, 밖 경로는 파일 종류로 봅니다.
        private static string CheckDroppable(string[] paths)
        {
            List<string> assetPaths = new List<string>();
            bool hasExternal = false;
            foreach (string path in paths)
            {
                if (SpriteSheetCreator.TryToAssetPath(path, out string assetPath))
                {
                    assetPaths.Add(assetPath);
                }
                else if (Directory.Exists(path) || File.Exists(path))
                {
                    if (!SpriteSheetCreator.IsSupportedPath(path, Directory.Exists(path)))
                    {
                        return $"'{Path.GetFileName(path)}' 은 시트로 만들 수 없는 파일입니다.";
                    }

                    hasExternal = true;
                }
                else
                {
                    return $"'{path}' 을 찾을 수 없습니다.";
                }
            }

            if (assetPaths.Count > 0 && hasExternal)
            {
                return "프로젝트 안 파일과 밖 파일을 함께 놓을 수 없습니다.";
            }

            if (assetPaths.Count > 0)
            {
                SpriteSheetCreator.DetectKind(assetPaths, out string error);
                return error;
            }

            return null;
        }

        private void SetDropHint(string hint)
        {
            if (_dropHint != hint)
            {
                _dropHint = hint;
                Repaint();
            }
        }

        private void ClearDropHint()
        {
            SetDropHint(null);
        }

        //== 끄는 동안 놓을 수 없는 이유를 창 아래에 보여 줍니다.
        private void DrawDropHint(Rect body)
        {
            if (string.IsNullOrEmpty(_dropHint))
            {
                return;
            }

            Rect rect = new Rect(body.x + 8f, body.yMax - 30f, body.width - 16f, 24f);
            EditorGUI.HelpBox(rect, _dropHint, MessageType.Warning);
        }

        //== 프로젝트 안 경로면 바로 다음 단계로, 프로젝트 밖이면 복사 단계로 갑니다. askAddToSheet 면 GIF·이미지는 "이 시트에 추가" 를 고를 수 있게 합니다.
        //== isChecked 면 부른 쪽이 CheckDroppable 을 이미 했으므로 다시 하지 않습니다.
        private void AcceptPaths(List<string> paths, bool askAddToSheet, bool isChecked = false)
        {
            ClearFocus();
            string reason = isChecked ? null : CheckDroppable(paths.ToArray());
            if (reason != null)
            {
                ShowCreateError(reason);
                return;
            }

            bool allAddable = !SpriteSheetBaker.IsImported(_sheet) && SpriteSheetBaker.GetSourceKind(_sheet) != SpriteSheetSourceKind.Sliced && paths.TrueForAll(SpriteSheetCreator.IsAddablePath);

            //== 이미 나눈 텍스처 한 장은 격자 GIF·이미지로 첫 원본에 더하지 않습니다(나눈 그대로 쓰는 것이 기본). 시트를 열어 두었으면 아래에서 "이 시트의 원본으로 추가"(나눈 텍스처 원본)와 새 시트 만들기 중에서 고릅니다.
            if (paths.Count == 1 && SpriteSheetCreator.TryToAssetPath(paths[0], out string onlyPath) && SpriteSheetBaker.IsSlicedTexture(onlyPath))
            {
                allAddable = false;
            }
            //== GIF·이미지를 더할 수 없는 경우(폴더, JSON, 나눈 텍스처, 또는 JSON·나눈 텍스처 시트)에는 이 시트의 추가 원본으로 더할지 묻습니다. 프로젝트 안 경로만입니다.
            bool canAddSource = !allAddable && _sheet != null && SpriteSheetBaker.GetSourceKind(_sheet) != SpriteSheetSourceKind.None
                && paths.TrueForAll(path => SpriteSheetCreator.TryToAssetPath(path, out _));
            if (askAddToSheet && (allAddable || canAddSource))
            {
                _pendingChoice = paths;
                _pendingChoiceAsSource = !allAddable;
                _pendingChoiceText = Summarize(paths.ConvertAll(path => Path.GetFileName(path.TrimEnd('/', '\\'))));
                Repaint();
                return;
            }

            ContinueToCreate(paths);
        }

        //== 새 시트로: 프로젝트 밖이면 복사 단계, 안이면 만들기 패널.
        private void ContinueToCreate(List<string> paths)
        {
            List<string> assetPaths = new List<string>();
            List<string> external = new List<string>();
            foreach (string path in paths)
            {
                if (SpriteSheetCreator.TryToAssetPath(path, out string assetPath))
                {
                    assetPaths.Add(assetPath);
                }
                else
                {
                    external.Add(path);
                }
            }

            if (external.Count > 0)
            {
                BeginExternalImport(external);
            }
            else
            {
                BeginCreate(assetPaths);
            }

            Repaint();
        }

        private void ShowCreateError(string message)
        {
            _createRequest = null;
            _pendingExternal = null;
            _pendingChoice = null;
            _showNewSheet = true;
            _createError = message;
            Repaint();
        }

        #endregion
    }
}
