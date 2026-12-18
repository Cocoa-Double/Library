using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 타임라인 창에서 시트 원본을 다시 굽기·가져오기·읽기. Sprite Animation 창과 같은 SpriteSheetBaker.Bake 를 불러 동작(대화 상자, 오류, Undo 기록 지우기, 타임라인 다시 굽기)이 같습니다.
    //== 원본이 바뀌었는지는 창에 돌아올 때, 이 시트와 관련된 경로가 바뀐 프로젝트 변경 때(SpriteSheetChangeLog), 편집 뒤에만 계산하며 그리기마다 계산하지 않습니다.
    public sealed partial class SpriteTimelineWindow
    {
        #region Constants

        private static readonly GUIContent SheetMenuContent = new GUIContent("⋮", "시트 메뉴");
        private static readonly GUIContent SheetStaleHint = new GUIContent("시트 원본이 바뀌었습니다 — 다시 가져오면 이 타임라인도 다시 굽습니다");

        #endregion

        #region Fields

        //== 시트 원본 상태. _isSheetStateDirty 일 때 Layout 이벤트에서만 다시 계산합니다.
        private bool _isSheetStateDirty = true;
        private bool _isSheetSourceStale;
        private string _sheetSourceMissing;
        private GUIContent _sheetRefreshContent = GUIContent.none;

        //== 마지막으로 원본 상태를 계산한 시트. 다른 시트이거나 한 번도 계산하지 않았으면 다시 계산합니다.
        private SpriteSheetAsset _sheetEvaluatedFor;

        //== 프로젝트 변경 기록에서 이 창이 마지막으로 읽은 위치와, 읽은 경로를 담는 집합(다시 씀).
        private int _sheetChangeCursor = -1;
        private readonly HashSet<string> _sheetChangedPaths = new HashSet<string>(StringComparer.Ordinal);

        //== 이 창에서 시트를 다시 굽거나 가져온 결과.
        private string _sheetReportText;
        private MessageType _sheetReportType;
        private string _sheetReportWarnings;
        private GUIContent _sheetWarningsLabel;
        private bool _showSheetWarnings;
        private bool _isSheetReportOfferingBake;

        //== 글자 칸 입력을 반영한 뒤에 할 일과, 요청 뒤 지난 그리기 횟수.
        private Action _afterTextCommit;
        private int _afterTextCommitPasses;
        private bool _isRunningAfterTextCommit;

        #endregion

        #region Private Helpers - Sheet Source State

        //== 창에 돌아올 때: 이 시트를 한 번도 계산하지 않았거나, 저장하지 않은 편집이 있거나, 지난 계산 뒤 관련 경로가 바뀌었을 때만(기록을 알 수 없으면 언제나) 다시 계산하게 합니다.
        private void OnSheetSourceFocus()
        {
            SpriteSheetAsset sheet = _asset != null ? _asset.Sheet : null;
            if (sheet == null || sheet != _sheetEvaluatedFor || EditorUtility.IsDirty(sheet))
            {
                _isSheetStateDirty = true;
            }

            OnSheetSourceProjectChanged();
        }

        //== 프로젝트 변경 중 이 시트와 관련된 경로가 있을 때만(기록을 알 수 없으면 언제나) 시트 원본 상태를 다시 계산하게 합니다.
        private void OnSheetSourceProjectChanged()
        {
            bool isKnown = _sheetChangeCursor >= 0 && SpriteSheetChangeLog.TryCollect(_sheetChangeCursor, _sheetChangedPaths);
            _sheetChangeCursor = SpriteSheetChangeLog.Position;
            SpriteSheetAsset sheet = _asset != null ? _asset.Sheet : null;
            if (!isKnown || sheet == null || SpriteSheetChangeLog.MayAffect(sheet, AssetDatabase.GetAssetPath(sheet), _sheetChangedPaths))
            {
                _isSheetStateDirty = true;
            }
        }

        //== 원본 종류, 원본이 없는 이유, 다시 굽기 필요 여부와 버튼 글자를 다시 만듭니다. RefreshCaches(Layout)에서만 부릅니다.
        private void UpdateSheetSourceState()
        {
            _isSheetStateDirty = false;
            SpriteSheetAsset sheet = _asset != null ? _asset.Sheet : null;
            _sheetEvaluatedFor = sheet;
            SpriteSheetSourceKind kind = SpriteSheetBaker.GetSourceKind(sheet);
            _sheetSourceMissing = sheet == null ? "먼저 시트를 지정하세요." : FindMissingSource(sheet, kind) ?? SpriteSheetBaker.FindMissingExtraSource(sheet);
            _isSheetSourceStale = _sheetSourceMissing == null && SpriteSheetBaker.IsStale(sheet);

            string label;
            string tooltip;
            int extraCount = sheet != null ? sheet.BakeSettings.extraSources?.FindAll(source => source != null && !source.IsEmpty).Count ?? 0 : 0;
            switch (extraCount > 0 ? SpriteSheetSourceKind.Folder : kind)
            {
                case SpriteSheetSourceKind.Json:
                    label = "시트 다시 가져오기";
                    tooltip = "시트의 JSON(Aseprite·TexturePacker)에서 프레임과 애니메이션을 다시 가져옵니다.";
                    break;
                case SpriteSheetSourceKind.Sliced:
                    label = "시트 다시 읽기";
                    tooltip = "Sprite Editor 에서 나눈 원본 텍스처의 스프라이트로 시트 프레임을 다시 읽습니다.";
                    break;
                default:
                    label = "시트 다시 굽기";
                    tooltip = "시트의 원본(폴더·파일·GIF·격자 이미지)으로 시트를 다시 굽습니다.";
                    break;
            }

            if (_sheetSourceMissing != null)
            {
                tooltip = _sheetSourceMissing;
            }
            else
            {
                if (extraCount > 0)
                {
                    tooltip = $"시트의 원본 {extraCount + 1} 개(첫 원본과 추가 원본)를 합쳐 다시 굽습니다.";
                }

                tooltip += " 한 번 이상 구운 타임라인은 이어서 다시 굽습니다.";
                if (_isSheetSourceStale)
                {
                    label = "● " + label;
                    tooltip = "시트 원본이 바뀌었습니다. " + tooltip;
                }
            }

            _sheetRefreshContent = new GUIContent(label, tooltip);
        }

        //== 원본을 찾을 수 없으면 그 이유, 있으면 null. 굽기가 같은 이유로 멈추는 경우만 봅니다.
        private static string FindMissingSource(SpriteSheetAsset sheet, SpriteSheetSourceKind kind)
        {
            SpriteSheetBakeSettings settings = sheet.BakeSettings;
            switch (kind)
            {
                case SpriteSheetSourceKind.None:
                    return "시트에 원본이 없습니다. 시트 설정에서 원본 폴더를 지정하거나 GIF·이미지를 추가하세요.";

                case SpriteSheetSourceKind.Json:
                    return File.Exists(FileUtil.GetPhysicalPath(settings.importSource)) ? null : $"JSON '{settings.importSource}' 이 없습니다.";

                case SpriteSheetSourceKind.Sliced:
                    return File.Exists(FileUtil.GetPhysicalPath(settings.slicedTexture)) ? null : $"원본 텍스처 '{settings.slicedTexture}' 이 없습니다.";

                case SpriteSheetSourceKind.Folder:
                {
                    string folder = settings.sourceFolder.Replace('\\', '/').TrimEnd('/');
                    return AssetDatabase.IsValidFolder(folder) ? null : $"원본 폴더 '{folder}' 이 없습니다.";
                }

                case SpriteSheetSourceKind.Files:
                    foreach (string path in settings.sourceFiles)
                    {
                        if (!string.IsNullOrEmpty(path) && File.Exists(FileUtil.GetPhysicalPath(path.Replace('\\', '/'))))
                        {
                            return null;
                        }
                    }

                    return HasAnyImageSource(settings) ? null : "목록의 이미지 파일이 하나도 없습니다.";

                default:
                    return HasAnyImageSource(settings) ? null : "GIF·이미지 원본 파일이 없습니다.";
            }
        }

        private static bool HasAnyImageSource(SpriteSheetBakeSettings settings)
        {
            if (settings.images == null)
            {
                return false;
            }

            foreach (SpriteSheetImageSource image in settings.images)
            {
                if (image != null && !string.IsNullOrEmpty(image.path) && File.Exists(FileUtil.GetPhysicalPath(image.path)))
                {
                    return true;
                }
            }

            return false;
        }

        #endregion

        #region Private Helpers - Sheet Source Toolbar

        //== 툴바의 "시트 다시 굽기·가져오기·읽기" 버튼과 시트 메뉴. 원본이 바뀌었으면 버튼을 노랗게 칠합니다.
        private void DrawSheetSourceButtons()
        {
            using (new EditorGUI.DisabledScope(_sheetSourceMissing != null))
            {
                Color previous = GUI.backgroundColor;
                if (_isSheetSourceStale)
                {
                    GUI.backgroundColor = new Color(1f, 0.85f, 0.4f);
                }

                bool clicked = GUILayout.Button(_sheetRefreshContent, EditorStyles.toolbarButton, GUILayout.Width(112f));
                GUI.backgroundColor = previous;
                if (clicked)
                {
                    RefreshSheetSource();
                }
            }

            using (new EditorGUI.DisabledScope(_asset.Sheet == null))
            {
                if (GUILayout.Button(SheetMenuContent, EditorStyles.toolbarButton, GUILayout.Width(20f)))
                {
                    SpriteSheetAsset sheet = _asset.Sheet;
                    GenericMenu menu = new GenericMenu();
                    menu.AddItem(new GUIContent("시트 설정 열기"), false, () => SpriteAnimationWindow.OpenSettings(sheet));
                    menu.AddItem(new GUIContent("시트 편집 창 열기"), false, () => SpriteAnimationWindow.Open(sheet));
                    menu.ShowAsContext();
                }
            }
        }

        #endregion

        #region Private Helpers - Sheet Source Action

        //== 고치던 글자 칸이 있으면 그 값을 먼저 반영한 뒤, Sprite Animation 창의 "다시 굽기" 와 같은 SpriteSheetBaker.Bake 를 부릅니다(JSON 은 다시 가져오기, 나눈 텍스처는 다시 읽기).
        //== 시트가 바뀌었으면 이 창의 시트 캐시·재료 목록·미리보기·구간 나누기를 다시 만들고, 결과를 굽기 상태 칸에 보여 줍니다.
        private void RefreshSheetSource()
        {
            if (DeferUntilTextCommitted(RefreshSheetSource))
            {
                return;
            }

            SpriteSheetAsset sheet = _asset != null ? _asset.Sheet : null;
            if (sheet == null)
            {
                return;
            }

            _isPlaying = false;
            FinishBlockDrag();
            EndMarquee();
            ClearFocus();

            //== 이 타임라인이 한 번이라도 구워졌어야 시트 굽기 뒤에 자동으로 다시 구워집니다(RebakeTimelinesFor 와 같은 조건).
            bool wasBaked = !(string.IsNullOrEmpty(_asset.BakedSignature) && _asset.BakedSheet == null);
            string signatureBefore = _asset.BakedSignature;
            SpriteSheetSourceKind kind = SpriteSheetBaker.GetSourceKind(sheet);

            SpriteSheetBaker.Report report = SpriteSheetBaker.Bake(sheet);
            SpriteSheetSettingsGui.LogReport(sheet, report);
            if (!report.Success)
            {
                EditorUtility.DisplayDialog(kind == SpriteSheetSourceKind.Json ? "가져오기 실패" : "굽기 실패", report.Error, "확인");
            }

            //== 시트가 바뀌었으므로 이 창이 시트에서 만든 캐시를 모두 다시 만듭니다.
            _asset.InvalidateCaches();
            _editVersion++;
            _isSheetCacheDirty = true;
            _isResolveDirty = true;
            _isStaleDirty = true;
            _isSheetStateDirty = true;
            SetSheetReport(report, kind, wasBaked, signatureBefore);
            Repaint();

            //== 오래 걸린 작업과 진행 표시줄 뒤에는 레이아웃이 어긋나므로 이번 그리기를 끝냅니다.
            GUIUtility.ExitGUI();
        }

        //== 결과 글: 성공 요약 또는 오류, 이 타임라인을 이어서 구웠는지, 경고(접어서 보여 줌).
        private void SetSheetReport(SpriteSheetBaker.Report report, SpriteSheetSourceKind kind, bool wasBaked, string signatureBefore)
        {
            _showSheetWarnings = false;
            _isSheetReportOfferingBake = false;
            _sheetReportWarnings = report.Warnings.Count > 0 ? string.Join("\n", report.Warnings) : null;
            _sheetWarningsLabel = report.Warnings.Count > 0 ? new GUIContent($"경고 {report.Warnings.Count}개") : null;
            string verb = kind == SpriteSheetSourceKind.Json ? "가져왔습니다" : (kind == SpriteSheetSourceKind.Sliced ? "다시 읽었습니다" : "구웠습니다");
            if (!report.Success)
            {
                _sheetReportText = $"시트 '{_asset.Sheet.name}' {(kind == SpriteSheetSourceKind.Json ? "가져오기" : (kind == SpriteSheetSourceKind.Sliced ? "다시 읽기" : "굽기"))} 실패: {report.Error}";
                _sheetReportType = MessageType.Error;
                return;
            }

            string summary = report.PageCount == 0 && report.FrameCount > 0
                ? $"시트 '{_asset.Sheet.name}' 을 {verb}. 프레임 {report.FrameCount} 개(원본 텍스처의 스프라이트)."
                : $"시트 '{_asset.Sheet.name}' 을 {verb}. 프레임 {report.FrameCount} 개, 텍스처 {report.PageCount} 장.";
            if (report.Removed.Count > 0)
            {
                summary += $" 사라진 프레임 {report.Removed.Count} 개.";
            }

            if (_asset.BakedSignature != signatureBefore)
            {
                summary += "\n타임라인도 다시 구웠습니다.";
            }
            else if (!wasBaked)
            {
                summary += "\n이 타임라인은 아직 굽지 않아 이어서 굽지 않았습니다.";
                _isSheetReportOfferingBake = true;
            }
            else if (SpriteTimelineBaker.IsStale(_asset))
            {
                summary += "\n이 타임라인은 다시 굽지 못했습니다. 경고를 확인하고 굽기를 누르세요.";
                _isSheetReportOfferingBake = true;
            }
            else
            {
                summary += "\n이 타임라인은 바뀐 것이 없어 다시 굽지 않았습니다.";
            }

            _sheetReportText = summary;
            _sheetReportType = report.Warnings.Count > 0 || report.Removed.Count > 0 || _isSheetReportOfferingBake ? MessageType.Warning : MessageType.Info;
        }

        //== 굽기 상태 칸 안: 시트 원본이 바뀌었다는 안내와 이 창에서 다시 굽기·가져오기 한 결과.
        private void DrawSheetSourceStatus()
        {
            if (_isSheetSourceStale)
            {
                EditorGUILayout.HelpBox(SheetStaleHint.text, MessageType.Warning);
            }

            if (_sheetReportText == null)
            {
                return;
            }

            EditorGUILayout.HelpBox(_sheetReportText, _sheetReportType);
            if (_isSheetReportOfferingBake && GUILayout.Button("이 타임라인 굽기"))
            {
                BakeAsset();
            }

            if (_sheetWarningsLabel != null)
            {
                _showSheetWarnings = EditorGUILayout.Foldout(_showSheetWarnings, _sheetWarningsLabel, true);
                if (_showSheetWarnings)
                {
                    EditorGUILayout.HelpBox(_sheetReportWarnings, MessageType.Warning);
                }
            }
        }

        private void ClearSheetReport()
        {
            _sheetReportText = null;
            _sheetReportWarnings = null;
            _sheetWarningsLabel = null;
            _isSheetReportOfferingBake = false;
        }

        #endregion

        #region Private Helpers - Text Commit

        //== 글자 칸을 고치던 중이면 입력을 끝내고, 그 칸이 다시 그려져 값이 반영된 뒤(요청한 그리기와 다음 그리기를 지난 뒤) action 을 합니다.
        //== 고치던 칸이 없거나 입력을 끝낼 수 없으면 false 이며, 부른 쪽이 바로 합니다. Sprite Animation 창과 같은 방법입니다.
        private bool DeferUntilTextCommitted(Action action)
        {
            if (_isRunningAfterTextCommit || !SpriteEditorGui.EndEditingActiveTextField())
            {
                return false;
            }

            _afterTextCommit = action;
            _afterTextCommitPasses = 0;
            Repaint();
            return true;
        }

        //== OnGUI 끝에서 부릅니다.
        private void RunAfterTextCommit()
        {
            if (_afterTextCommit == null || ++_afterTextCommitPasses < 2)
            {
                return;
            }

            Action action = _afterTextCommit;
            _afterTextCommit = null;
            _isRunningAfterTextCommit = true;
            try
            {
                action();
            }
            finally
            {
                _isRunningAfterTextCommit = false;
            }

            GUIUtility.ExitGUI();
        }

        #endregion
    }
}
