using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 새 시트 만들기와 열린 시트에 더하기. 빈 화면 안내, 창에 끌어다 놓기(프로젝트 파일, 프로젝트 밖 파일 복사), "이 시트에 추가 / 새 시트 만들기" 고르기,
    //== 만들기 패널(종류, 이름, 저장 폴더, 도트, 피벗, PPU, GIF·격자 설정)을 다룹니다. 오류는 콘솔이 아니라 패널 안에 보여 줍니다.
    public sealed partial class SpriteAnimationWindow
    {
        #region Constants

        private static readonly GUIContent EmptyTitle = new GUIContent("새 스프라이트 시트 만들기");
        private static readonly GUIContent EmptyGuide = new GUIContent("이미지 폴더, PNG 여러 장, GIF, Aseprite/TexturePacker JSON, 격자 시트 PNG 를 여기로 끌어다 놓으세요");
        private static readonly GUIContent EmptyDetail = new GUIContent("Project 창의 파일도, 탐색기·Finder 의 파일도 됩니다. 프로젝트 밖 파일은 Assets 안으로 복사한 뒤 만듭니다.\nGIF 여러 개를 함께 놓으면 한 시트에 파일마다 애니메이션 하나가 들어가 타임라인에서 겹칠 수 있습니다.");
        private static readonly GUIContent PickFolderContent = new GUIContent("이미지 폴더 고르기...", "프레임 이미지가 들어 있는 폴더를 고릅니다.");
        private static readonly GUIContent PickFileContent = new GUIContent("파일 고르기 (PNG · GIF · JSON)...", "GIF, Aseprite/TexturePacker JSON, 격자 시트 PNG 하나를 고릅니다.");
        private static readonly GUIContent PixelArtContent = new GUIContent("도트 (픽셀 아트)", "Point 필터, 압축 없음, 투명 가장자리 자르기, 여백 2·늘리기 1 로 만듭니다. 그림의 긴 변이 256 픽셀 이하면 처음부터 켜집니다.");
        private static readonly GUIContent[] PivotContents = { new GUIContent("아래 가운데 (발 기준)"), new GUIContent("가운데"), new GUIContent("원본 따르기") };
        private static readonly SpritePivotMode[] PivotModes = { SpritePivotMode.BottomCenter, SpritePivotMode.Center, SpritePivotMode.Source };
        private static readonly GUIContent[] LoopContents = { new GUIContent("원본 따르기"), new GUIContent("반복"), new GUIContent("한 번") };

        #endregion

        #region Fields

        //== 새 시트 안내 화면을 시트가 있어도 보여 줄지("+ 새 시트").
        private bool _showNewSheet;

        //== 만들기 패널에 올린 요청. null 이면 패널을 보이지 않습니다.
        private SpriteSheetCreateRequest _createRequest;
        private List<SpriteSheetSourceKind> _createKinds = new List<SpriteSheetSourceKind>();
        private GUIContent[] _createKindContents = new GUIContent[0];
        private string _createSourceText;
        private readonly List<string> _createImageInfos = new List<string>();
        private readonly List<bool> _createGridFoldouts = new List<bool>();
        private GUIContent _ppuSuggestion;
        private string _createError;
        private Vector2 _createScroll;

        //== 프로젝트 밖에서 끌어온 파일. 복사할 폴더를 고르는 동안 들고 있습니다.
        private List<string> _pendingExternal;
        private string _externalTarget;
        private string _externalText;

        //== 프로젝트 밖에서 복사한 경로. 만들기를 취소하면 지웁니다.
        private SpriteSheetCreatedPaths _copiedPaths = new SpriteSheetCreatedPaths();

        //== 시트가 열린 채 GIF·이미지를 놓았을 때 "이 시트에 추가 / 새 시트 만들기" 를 고르는 동안 들고 있는 경로.
        private List<string> _pendingChoice;
        private string _pendingChoiceText;

        //== 고르는 중인 경로를 "이 시트의 원본으로 추가" 할지(폴더·JSON·나눈 텍스처 등). false 면 예전처럼 GIF·이미지를 첫 원본에 더하는 선택입니다.
        private bool _pendingChoiceAsSource;

        //== 끄는 동안 보여 줄 안내(놓을 수 없는 이유 등).
        private string _dropHint;

        //== 이번 끌기에서 이미 판단한 결과. DragUpdated 는 마우스가 움직일 때마다 오므로, 같은 경로 묶음이면 파일·임포터를 다시 보지 않습니다.
        //== 끌기가 끝나면(DragExited, DragPerform) 비웁니다.
        private bool _hasDropCheck;
        private int _dropCheckCount;
        private int _dropCheckHash;
        private string[] _dropCheckPaths;
        private string _dropCheckReason;
        private double _dropCheckTime;

        #endregion

        #region Properties

        //== 새 시트 만들기나 더하기 단계가 화면을 차지하고 있는지.
        private bool IsCreating
        {
            get { return _pendingExternal != null || _createRequest != null || _pendingChoice != null || _showNewSheet; }
        }

        #endregion

        #region Private Helpers - Create Area

        //== 시트 목록 오른쪽 전체에 지금 단계의 화면을 그립니다.
        private void DrawCreateArea(Rect content)
        {
            if (_pendingChoice != null)
            {
                DrawAddOrCreateChoice(content);
            }
            else if (_pendingExternal != null)
            {
                DrawExternalImport(content);
            }
            else if (_createRequest != null)
            {
                DrawCreatePanel(content);
            }
            else
            {
                DrawEmptyState(content);
            }
        }

        //== 만들기 단계를 모두 닫습니다. 복사한 파일은 남깁니다(취소 버튼만 지움).
        private void ResetCreateState()
        {
            _createRequest = null;
            _pendingExternal = null;
            _pendingChoice = null;
            _showNewSheet = false;
            _createError = null;
            _copiedPaths = new SpriteSheetCreatedPaths();
        }

        //== 취소: 이번에 프로젝트 밖에서 복사한 파일을 지우고 닫습니다.
        private void CancelCreate()
        {
            ClearFocus();
            if (!_copiedPaths.IsEmpty)
            {
                _copiedPaths.DeleteAll();
            }

            ResetCreateState();
            Repaint();
        }

        #endregion

        #region Private Helpers - Empty State

        //== 시트가 없거나 "+ 새 시트" 를 눌렀을 때의 안내. 큰 글씨 안내와 고르기 버튼, 그리고 오류가 있으면 보여 줍니다.
        private void DrawEmptyState(Rect area)
        {
            GUILayout.BeginArea(new Rect(area.x + 24f, area.y + 24f, area.width - 48f, area.height - 48f));
            GUILayout.FlexibleSpace();
            GUILayout.Label(EmptyTitle, SpriteEditorGui.TitleLabel);
            EditorGUILayout.Space(8f);
            GUILayout.Label(EmptyGuide, SpriteEditorGui.GuideLabel);
            EditorGUILayout.Space(6f);
            GUILayout.Label(EmptyDetail, SpriteEditorGui.HintLabel);
            EditorGUILayout.Space(16f);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(PickFolderContent, GUILayout.Width(200f), GUILayout.Height(32f)))
                {
                    PickSourceFolder();
                }

                if (GUILayout.Button(PickFileContent, GUILayout.Width(220f), GUILayout.Height(32f)))
                {
                    PickSourceFile();
                }

                GUILayout.FlexibleSpace();
            }

            if (_showNewSheet && _sheet != null)
            {
                EditorGUILayout.Space(8f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("취소", GUILayout.Width(120f)))
                    {
                        CancelCreate();
                    }

                    GUILayout.FlexibleSpace();
                }
            }

            if (!string.IsNullOrEmpty(_createError))
            {
                EditorGUILayout.Space(8f);
                EditorGUILayout.HelpBox(_createError, MessageType.Error);
            }

            GUILayout.FlexibleSpace();
            GUILayout.EndArea();
        }

        private void PickSourceFolder()
        {
            string absolute = EditorUtility.OpenFolderPanel("프레임 이미지 폴더", Application.dataPath, string.Empty);
            if (!string.IsNullOrEmpty(absolute))
            {
                AcceptPaths(new List<string> { absolute }, false);
            }

            GUIUtility.ExitGUI();
        }

        private void PickSourceFile()
        {
            string absolute = EditorUtility.OpenFilePanelWithFilters("GIF, JSON, 시트 PNG", Application.dataPath, new[] { "시트 원본", "png,gif,json,jpg,jpeg,psd,tga", "모든 파일", "*" });
            if (!string.IsNullOrEmpty(absolute))
            {
                AcceptPaths(new List<string> { absolute }, false);
            }

            GUIUtility.ExitGUI();
        }

        #endregion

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

        #region Private Helpers - Add Or Create

        private void DrawAddOrCreateChoice(Rect area)
        {
            GUILayout.BeginArea(new Rect(area.x + 16f, area.y + 16f, Mathf.Min(560f, area.width - 32f), area.height - 32f));
            GUILayout.Label(_pendingChoiceAsSource ? "이 원본을 어디에 넣을까요?" : "GIF·이미지를 어디에 넣을까요?", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(_pendingChoiceText, EditorStyles.wordWrappedLabel);
            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField(_pendingChoiceAsSource
                ? $"이 시트('{_sheet.name}')의 원본으로 더하면 지금 원본 뒤에 프레임과 애니메이션이 합쳐집니다. 프레임·애니메이션 이름이 지금 원본과 겹치면 더하지 않습니다."
                : $"이 시트('{_sheet.name}')에 더하면 파일마다 애니메이션 하나가 생기고, 타임라인에서 이 시트의 다른 애니메이션과 겹칠 수 있습니다.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (_pendingChoiceAsSource && GUILayout.Button("이 시트의 원본으로 추가", GUILayout.Height(28f)))
                {
                    List<string> assetPaths = _pendingChoice.ConvertAll(path => SpriteSheetCreator.TryToAssetPath(path, out string assetPath) ? assetPath : path);
                    _pendingChoice = null;
                    _serialized?.ApplyModifiedProperties();
                    bool added = _settingsGui.AddSourceAndBake(assetPaths, out _);
                    _serialized?.Update();
                    _clipFrameList = null;
                    _selectedClipFrame = -1;
                    _showSettings = true;
                    ScheduleRefreshSheetList();
                    ShowNotification(new GUIContent(added ? $"'{_sheet.name}' 에 원본을 더했습니다. 프레임 {_sheet.Frames.Count} 개" : "더하지 못했습니다. 시트 설정에서 이유를 확인하세요."));
                    GUIUtility.ExitGUI();
                }

                if (!_pendingChoiceAsSource && GUILayout.Button("이 시트에 추가", GUILayout.Height(28f)))
                {
                    List<string> paths = _pendingChoice;
                    _pendingChoice = null;
                    _serialized?.ApplyModifiedProperties();
                    if (_settingsGui.AddAndBake(paths, out string error))
                    {
                        _serialized?.Update();
                        _clipFrameList = null;
                        _selectedClip = Mathf.Max(0, _sheet.Clips.Count - 1);
                        _selectedClipFrame = -1;
                        _showSettings = true;
                        ScheduleRefreshSheetList();
                        StartPreviewPlayback();
                        ShowNotification(new GUIContent($"'{_sheet.name}' 에 더했습니다. 애니메이션 {_sheet.Clips.Count} 개"));
                    }
                    else
                    {
                        //== 실패 사유는 펼친 시트 설정 안에 보입니다.
                        _serialized?.Update();
                        _showSettings = true;
                        ShowNotification(new GUIContent("더하지 못했습니다. 시트 설정에서 이유를 확인하세요."));
                    }

                    GUIUtility.ExitGUI();
                }

                if (GUILayout.Button("새 시트 만들기", GUILayout.Height(28f)))
                {
                    List<string> paths = _pendingChoice;
                    _pendingChoice = null;
                    ContinueToCreate(paths);
                    GUIUtility.ExitGUI();
                }

                if (GUILayout.Button("취소", GUILayout.Width(80f), GUILayout.Height(28f)))
                {
                    CancelCreate();
                }
            }

            GUILayout.EndArea();
        }

        #endregion

        #region Private Helpers - External Copy

        private void BeginExternalImport(List<string> absolutePaths)
        {
            _createRequest = null;
            _createError = null;
            _pendingExternal = absolutePaths;
            string first = absolutePaths[0].TrimEnd('/', '\\');
            string name = Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first);

            //== Project 창에서 폴더를 골라 두었으면 그 폴더에, 아니면 Assets/Art/SpriteSheets/이름 에 복사합니다.
            string selectedFolder = GetSelectedProjectFolder();
            _externalTarget = selectedFolder ?? $"{SpriteSheetCreator.DefaultImportRoot}/{name}";
            List<string> names = absolutePaths.ConvertAll(path => Path.GetFileName(path.TrimEnd('/', '\\')));
            _externalText = $"프로젝트 밖 {absolutePaths.Count} 개: {Summarize(names)}";
        }

        private void DrawExternalImport(Rect area)
        {
            GUILayout.BeginArea(new Rect(area.x + 16f, area.y + 16f, Mathf.Min(560f, area.width - 32f), area.height - 32f));
            GUILayout.Label("Assets 안으로 복사", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(_externalText, EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("JSON 은 텍스처와 함께 새 하위 폴더에 복사합니다.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                _externalTarget = EditorGUILayout.TextField(new GUIContent("복사할 폴더", "Assets 안의 폴더. 없으면 만듭니다."), _externalTarget);
                if (GUILayout.Button("고르기...", GUILayout.Width(70f)))
                {
                    string picked = SpriteSheetCreator.PickAssetsFolder("복사할 폴더", _externalTarget, out string error);
                    if (picked != null)
                    {
                        _externalTarget = picked;
                    }

                    _createError = error;
                    GUIUtility.ExitGUI();
                }
            }

            EditorGUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("복사하고 계속", GUILayout.Height(26f)))
                {
                    List<string> copied = SpriteSheetCreator.ImportExternal(_pendingExternal, _externalTarget, _copiedPaths, out string error);
                    _pendingExternal = null;
                    if (error != null || copied.Count == 0)
                    {
                        ShowCreateError(error ?? "복사한 파일이 없습니다.");
                    }
                    else
                    {
                        BeginCreate(copied);
                    }

                    GUIUtility.ExitGUI();
                }

                if (GUILayout.Button("취소", GUILayout.Width(80f), GUILayout.Height(26f)))
                {
                    CancelCreate();
                }
            }

            if (!string.IsNullOrEmpty(_createError))
            {
                EditorGUILayout.HelpBox(_createError, MessageType.Error);
            }

            GUILayout.EndArea();
        }

        private static string GetSelectedProjectFolder()
        {
            if (Selection.assetGUIDs == null || Selection.assetGUIDs.Length != 1)
            {
                return null;
            }

            string path = AssetDatabase.GUIDToAssetPath(Selection.assetGUIDs[0]);
            return AssetDatabase.IsValidFolder(path) && path.StartsWith("Assets", StringComparison.Ordinal) ? path : null;
        }

        #endregion

        #region Private Helpers - Create Panel

        private void BeginCreate(List<string> assetPaths)
        {
            _pendingExternal = null;
            _pendingChoice = null;
            _createRequest = SpriteSheetCreator.CreateRequest(assetPaths, out string error);
            if (_createRequest == null)
            {
                ShowCreateError(error);
                return;
            }

            _createError = null;
            _showNewSheet = false;
            _createScroll = Vector2.zero;
            _createKinds = SpriteSheetCreator.GetCompatibleKinds(_createRequest);
            _createKindContents = _createKinds.ConvertAll(kind => new GUIContent(SpriteSheetCreator.GetKindLabel(kind))).ToArray();
            _createSourceText = $"{_createRequest.Paths.Count} 개: {Summarize(_createRequest.Paths.ConvertAll(path => Path.GetFileName(path)))}";
            UpdateCreateInfo();
        }

        //== 파일마다의 설명 줄과 PPU 제안. 요청이 바뀔 때만 다시 만들며, GIF 요약은 경로와 수정 시각별 캐시를 씁니다.
        private void UpdateCreateInfo()
        {
            _createImageInfos.Clear();
            SpriteSheetCreateRequest request = _createRequest;
            if (request == null)
            {
                return;
            }

            foreach (SpriteSheetImageSource image in request.Images)
            {
                _createImageInfos.Add(SpriteSheetSettingsGui.DescribeImage(image));
            }

            while (_createGridFoldouts.Count < request.Images.Count)
            {
                _createGridFoldouts.Add(false);
            }

            _ppuSuggestion = request.FirstImageHeight > 0 && !Mathf.Approximately(request.PixelsPerUnit, request.FirstImageHeight)
                ? new GUIContent($"키 1 유닛 (PPU {request.FirstImageHeight})", "그림 높이를 PPU 로 써 캐릭터 키가 1 유닛이 되게 합니다. 여러 시트를 섞어 쓰면 PPU 를 프로젝트 전체에서 같게 두는 편이 크기가 맞습니다.")
                : null;
        }

        private void DrawCreatePanel(Rect area)
        {
            SpriteSheetCreateRequest request = _createRequest;
            GUILayout.BeginArea(new Rect(area.x + 16f, area.y + 12f, Mathf.Min(600f, area.width - 32f), area.height - 24f));
            _createScroll = EditorGUILayout.BeginScrollView(_createScroll);
            GUILayout.Label("새 시트 만들기", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("원본", _createSourceText, EditorStyles.wordWrappedLabel);

            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 130f;
            EditorGUI.BeginChangeCheck();

            //== 종류를 바꾸면 그 종류의 기본값으로 다시 채웁니다. 직접 고친 시트 이름은 남깁니다.
            int kindIndex = Mathf.Max(0, _createKinds.IndexOf(request.Kind));
            using (new EditorGUI.DisabledScope(_createKinds.Count <= 1))
            {
                EditorGUI.BeginChangeCheck();
                kindIndex = EditorGUILayout.Popup(new GUIContent("종류", "알아낸 종류. 이미지만 놓았으면 한 장이 한 프레임인 목록과, 한 장이 애니메이션 하나인 격자 시트 중에서 고릅니다."), kindIndex, _createKindContents);
                if (EditorGUI.EndChangeCheck() && _createKinds[kindIndex] != request.Kind)
                {
                    request.Kind = _createKinds[kindIndex];
                    SpriteSheetCreator.ApplyKindDefaults(request);
                    _createGridFoldouts.Clear();
                }
            }

            //== 이름만 바뀌었으면 파일 설명 줄을 다시 만들 필요가 없으므로 바깥 변경 확인에 알리지 않고 오류만 지웁니다.
            bool changedBeforeName = GUI.changed;
            EditorGUI.BeginChangeCheck();
            request.Name = EditorGUILayout.TextField(new GUIContent("시트 이름", "시트 에셋 이름. 텍스처는 \"이름_0.png\" 로 저장됩니다."), request.Name);
            if (EditorGUI.EndChangeCheck())
            {
                request.IsNameEdited = true;
                _createError = null;
                GUI.changed = changedBeforeName;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                request.SaveFolder = EditorGUILayout.TextField(new GUIContent("저장 폴더", "시트와 구운 텍스처를 둘 Assets 안의 폴더. 없으면 만듭니다. 원본 폴더 안이어도 구운 텍스처는 원본으로 섞이지 않습니다."), request.SaveFolder);
                if (GUILayout.Button("고르기...", GUILayout.Width(70f)))
                {
                    string picked = SpriteSheetCreator.PickAssetsFolder("저장 폴더", request.SaveFolder, out string error);
                    if (picked != null)
                    {
                        request.SaveFolder = picked;
                    }

                    _createError = error;
                    GUIUtility.ExitGUI();
                }
            }

            if (request.Kind == SpriteSheetSourceKind.Sliced)
            {
                DrawCreateSliced(request);
            }
            else
            {
                request.PixelArt = EditorGUILayout.Toggle(PixelArtContent, request.PixelArt);
                int pivotIndex = Mathf.Max(0, Array.IndexOf(PivotModes, request.PivotMode));
                request.PivotMode = PivotModes[EditorGUILayout.Popup(new GUIContent("피벗", "프레임의 기준점. 바닥에 서는 캐릭터는 아래 가운데가 맞습니다."), pivotIndex, PivotContents)];
            }

            using (new EditorGUI.DisabledScope(request.Kind == SpriteSheetSourceKind.Sliced))
            using (new EditorGUILayout.HorizontalScope())
            {
                request.PixelsPerUnit = Mathf.Max(0.01f, EditorGUILayout.FloatField(new GUIContent("유닛당 픽셀 (PPU)", "1 유닛에 들어가는 픽셀 수. 프로젝트 전체에서 같은 값을 쓰면 캐릭터끼리 크기와 픽셀 격자가 맞습니다."), request.PixelsPerUnit));
                if (_ppuSuggestion != null && GUILayout.Button(_ppuSuggestion, EditorStyles.miniButton, GUILayout.Width(140f)))
                {
                    request.PixelsPerUnit = request.FirstImageHeight;
                    ClearFocus();
                }
            }

            if (request.Kind == SpriteSheetSourceKind.Images)
            {
                for (int i = 0; i < request.Images.Count; i++)
                {
                    DrawCreateImage(request.Images[i], i);
                }
            }

            if (EditorGUI.EndChangeCheck())
            {
                _createError = null;
                UpdateCreateInfo();
            }

            EditorGUIUtility.labelWidth = labelWidth;
            EditorGUILayout.Space(8f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("만들기", GUILayout.Height(30f)))
                {
                    CreateFromRequest();
                }

                if (GUILayout.Button("취소", GUILayout.Width(80f), GUILayout.Height(30f)))
                {
                    CancelCreate();
                }
            }

            if (!string.IsNullOrEmpty(_createError))
            {
                EditorGUILayout.HelpBox(_createError, MessageType.Error);
            }

            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        //== 이미 나눈 텍스처: 스프라이트 수와 미리보기 줄, 도트(원본 텍스처 임포트 설정을 바꾼다는 안내), 기본 애니메이션의 FPS·반복. 피벗·PPU 는 Sprite Editor 의 값입니다.
        private static void DrawCreateSliced(SpriteSheetCreateRequest request)
        {
            List<Sprite> sprites = request.SlicedSprites;
            EditorGUILayout.LabelField(" ", $"이미 나눈 스프라이트 {sprites.Count} 개 · 굽지 않고 그대로 씁니다(스프라이트 참조가 같아 이미 쓰던 곳도 그대로).", EditorStyles.wordWrappedMiniLabel);

            //== 앞쪽 몇 개만 작은 그림으로 보여 줍니다.
            const int MaxThumbs = 12;
            Rect strip = GUILayoutUtility.GetRect(1f, 36f, GUILayout.ExpandWidth(true));
            strip.xMin += EditorGUIUtility.labelWidth;
            for (int i = 0; i < sprites.Count && i < MaxThumbs; i++)
            {
                Rect thumb = new Rect(strip.x + i * 36f, strip.y + 2f, 32f, 32f);
                if (thumb.xMax > strip.xMax)
                {
                    break;
                }

                SpriteEditorGui.DrawChecker(thumb);
                SpriteEditorGui.DrawSpriteFit(thumb, sprites[i]);
            }

            request.PixelArt = EditorGUILayout.Toggle(new GUIContent("도트 (픽셀 아트)", "켜면 원본 텍스처의 임포트 설정을 Point 필터, 압축 없음, 밉맵 끔으로 바꿉니다(나누기는 그대로)."), request.PixelArt);
            if (request.PixelArt)
            {
                EditorGUILayout.HelpBox("원본 텍스처 임포트 설정을 바꿉니다: Point 필터, 압축 없음, 밉맵 끔. Sprite Editor 에서 나눈 스프라이트와 피벗은 그대로입니다.", MessageType.Info);
            }

            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.LabelField(new GUIContent("피벗 · PPU", "이미 나눈 스프라이트는 굽지 않으므로 Sprite Editor 와 텍스처 임포트 설정의 값을 씁니다."), new GUIContent("Sprite Editor 의 값을 씁니다"));
            }

            request.SlicedFps = Mathf.Max(0.1f, EditorGUILayout.FloatField(new GUIContent("FPS", "이름 끝 숫자를 뗀 묶음(Neko_0..17 → Neko)으로 만드는 기본 애니메이션의 FPS."), request.SlicedFps));
            request.SlicedLoop = EditorGUILayout.Toggle(new GUIContent("반복", "기본 애니메이션을 반복할지."), request.SlicedLoop);
            EditorGUILayout.LabelField(" ", "만든 뒤 프레임 격자에서 Shift 클릭으로 범위를 골라 \"새 애니메이션\" 으로 나눌 수 있습니다.", EditorStyles.wordWrappedMiniLabel);
        }

        //== GIF·격자 파일 하나의 설정(애니메이션 이름, 반복, FPS, 격자)과 설명 줄.
        private void DrawCreateImage(SpriteSheetImageSource image, int index)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label($"{(image.IsGif ? "GIF" : "격자 시트")} · {Path.GetFileName(image.path)}", EditorStyles.miniBoldLabel);
                if (index < _createImageInfos.Count && _createImageInfos[index] != null)
                {
                    EditorGUILayout.LabelField(_createImageInfos[index], EditorStyles.wordWrappedMiniLabel);
                }

                image.clipName = EditorGUILayout.TextField(new GUIContent("애니메이션 이름", "프레임 이름은 \"이름_00\" 처럼 붙습니다."), image.clipName);
                image.loop = (SpriteSheetClipLoop)EditorGUILayout.Popup(new GUIContent("반복", image.IsGif ? "원본 따르기: GIF 파일의 반복 표시를 따릅니다." : "원본 따르기: 반복합니다."), (int)image.loop, LoopContents);
                if (image.IsGif)
                {
                    return;
                }

                image.fps = Mathf.Max(0.1f, EditorGUILayout.FloatField(new GUIContent("FPS"), image.fps));
                _createGridFoldouts[index] = EditorGUILayout.Foldout(_createGridFoldouts[index], "격자 자르기", true);
                if (_createGridFoldouts[index])
                {
                    DrawCreateGridFields(image.grid);
                }
            }
        }

        private static void DrawCreateGridFields(SpriteSheetGridSettings grid)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("칸 크기 (px)", "0 이면 열·행 수로 나눕니다."));
                grid.cellWidth = Mathf.Max(0, EditorGUILayout.IntField(grid.cellWidth));
                grid.cellHeight = Mathf.Max(0, EditorGUILayout.IntField(grid.cellHeight));
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("열 · 행 수", "칸 크기가 0 이면 이 수로 나누고, 정했으면 최대 수(0 은 제한 없음)입니다."));
                grid.columns = Mathf.Max(0, EditorGUILayout.IntField(grid.columns));
                grid.rows = Mathf.Max(0, EditorGUILayout.IntField(grid.rows));
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("여백 (왼쪽 · 위)", "이미지 왼쪽 위에서 첫 칸까지의 거리."));
                grid.offsetX = Mathf.Max(0, EditorGUILayout.IntField(grid.offsetX));
                grid.offsetY = Mathf.Max(0, EditorGUILayout.IntField(grid.offsetY));
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("간격 (가로 · 세로)", "칸 사이 거리."));
                grid.spacingX = Mathf.Max(0, EditorGUILayout.IntField(grid.spacingX));
                grid.spacingY = Mathf.Max(0, EditorGUILayout.IntField(grid.spacingY));
            }

            grid.skipEmptyCells = EditorGUILayout.Toggle(new GUIContent("빈 칸 건너뛰기", "완전히 투명한 칸은 프레임으로 만들지 않습니다."), grid.skipEmptyCells);
        }

        //== 만들고, 고르고, 첫 애니메이션을 재생합니다. 실패하면 패널에 사유를 보여 줍니다.
        private void CreateFromRequest()
        {
            ClearFocus();
            SpriteSheetAsset sheet = SpriteSheetCreator.Create(_createRequest, out SpriteSheetBaker.Report report, out string error);
            if (sheet == null)
            {
                _createError = "만들지 못했습니다: " + error;
                if (!_copiedPaths.IsEmpty)
                {
                    _createError += $"\n프로젝트 밖에서 복사한 파일은 다시 시도할 수 있게 남아 있습니다(취소하면 지웁니다): {_copiedPaths.Describe()}";
                }

                GUIUtility.ExitGUI();
                return;
            }

            ResetCreateState();
            RefreshSheetList();
            SelectSheet(sheet);
            Selection.activeObject = sheet;
            EditorGUIUtility.PingObject(sheet);
            StartPreviewPlayback();

            string warnings = report != null && report.Warnings.Count > 0 ? $"\n경고 {report.Warnings.Count} 개 (시트 설정에서 확인)" : string.Empty;
            ShowNotification(new GUIContent($"'{sheet.name}' 을 만들었습니다. 프레임 {sheet.Frames.Count} 개, 애니메이션 {sheet.Clips.Count} 개{warnings}"));
            if (report != null && report.Warnings.Count > 0)
            {
                _showSettings = true;
                Debug.LogWarning($"[SpriteSheet] '{sheet.name}' 을 만들었습니다.\n{string.Join("\n", report.Warnings)}", sheet);
            }

            GUIUtility.ExitGUI();
        }

        //== 고른 애니메이션을 처음부터 재생합니다.
        private void StartPreviewPlayback()
        {
            SpriteClip clip = SelectedClip;
            _previewLoop = clip == null || clip.loop;
            RestartPreview();
            _isPlaying = _previewState != null;
            _lastUpdateTime = EditorApplication.timeSinceStartup;
        }

        //== 이름 몇 개만 보이고 나머지는 개수로 줄입니다.
        private static string Summarize(List<string> names)
        {
            const int Shown = 4;
            if (names.Count <= Shown)
            {
                return string.Join(", ", names);
            }

            return string.Join(", ", names.GetRange(0, Shown)) + $" 외 {names.Count - Shown} 개";
        }

        #endregion
    }
}
