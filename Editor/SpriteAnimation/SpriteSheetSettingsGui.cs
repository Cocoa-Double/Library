using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 시트의 원본과 굽기 설정, GIF·이미지 원본 목록(추가, 빼기, 순서), 추가 원본 목록(추가, 빼기, 순서, 원본별 프레임 수), 다시 굽기 필요 표시, 굽기 버튼과 결과를 그립니다.
    /// 시트 인스펙터와 Sprite Animation 창의 "시트 설정" 이 함께 씁니다.
    /// </summary>
    /// <remarks>
    /// 원본 목록과 GIF·이미지 설명 줄은 Refresh(프로젝트 변경 시 한 번)에만 다시 만들고, 설정 칸을 고칠 때는 이미 찾은 목록으로 요약만 다시 계산합니다.
    /// 편집은 SerializedObject 로 하므로 Undo 가 됩니다. 굽기는 Undo 로 되돌리지 않습니다. 도트 토글을 바꾸면 이 시트가 구운 텍스처의 압축도 바로 맞춥니다.
    /// </remarks>
    internal sealed class SpriteSheetSettingsGui
    {
        #region Nested Types

        //== GIF·이미지 줄의 머리 글자와 불러온 파일. 경로가 바뀐 줄만 다시 만듭니다.
        private sealed class ImageRow
        {
            public string Path;
            public string Header;
            public UnityEngine.Object Asset;
        }

        #endregion

        #region Constants

        //== JSON 에서 가져온 시트에는 쓰이지 않는 배치 설정과 그 이름.
        private static readonly string[] PackSettings = { "maxSize", "padding", "extrude", "trim", "alphaThreshold", "removeDuplicates", "powerOfTwo" };

        private static readonly GUIContent[] PackLabels =
        {
            new GUIContent("최대 텍스처 크기", "텍스처 한 장의 최대 크기. 넘치면 여러 장으로 나눕니다. (Max Size)"),
            new GUIContent("여백", "프레임 사이 여백(픽셀). 인접 프레임이 번져 보이는 것을 막습니다. (Padding)"),
            new GUIContent("가장자리 늘리기", "프레임 가장자리 픽셀을 바깥으로 늘릴 두께(픽셀). 확대할 때 테두리 틈을 막습니다. (Extrude)"),
            new GUIContent("투명 가장자리 자르기", "투명한 가장자리를 잘라 텍스처를 아낍니다. 피벗은 원본 기준으로 유지됩니다. (Trim)"),
            new GUIContent("투명 기준 (알파)", "이 알파 값(0~255) 이하인 픽셀은 투명으로 봅니다. (Alpha Threshold)"),
            new GUIContent("같은 그림 합치기", "픽셀까지 같은 프레임은 텍스처에 한 번만 넣습니다. (Remove Duplicates)"),
            new GUIContent("2의 거듭제곱 크기", "텍스처 크기를 2 의 거듭제곱으로 맞춥니다. 일부 압축 형식에 필요합니다. (Power Of Two)"),
        };

        private static readonly GUIContent PixelArtLabel = new GUIContent("도트 (픽셀 아트)", "켜면 Point 필터, 압축 없음, 투명 가장자리 자르기, 여백 2·늘리기 1 로 맞춥니다. 끄면 Bilinear 와 일반 압축으로 돌립니다.");
        private static readonly GUIContent JsonLabel = new GUIContent("JSON", "Aseprite 나 TexturePacker 에서 내보낸 JSON. 넣으면 폴더 대신 이 JSON 에서 가져오고, 비우면 폴더에서 굽습니다. (Import Json)");
        private static readonly GUIContent FolderLabel = new GUIContent("원본 폴더", "프레임 이미지가 들어 있는 폴더. Project 창에서 폴더를 끌어다 놓으세요. (Source Folder)");
        private static readonly GUIContent SubfoldersLabel = new GUIContent("하위 폴더 포함", "하위 폴더의 이미지도 넣습니다. 켜면 프레임 이름에 하위 폴더 경로가 붙습니다(예: run/run_01).");
        private static readonly GUIContent PpuLabel = new GUIContent("유닛당 픽셀 (PPU)", "1 유닛에 들어가는 픽셀 수. (Pixels Per Unit)");
        private static readonly GUIContent FilterLabel = new GUIContent("필터", "도트는 Point, 그 밖에는 Bilinear. (Filter Mode)");
        private static readonly GUIContent PivotLabel = new GUIContent("피벗", "프레임 기준점을 정하는 방법. (Pivot Mode)");
        private static readonly GUIContent CustomPivotLabel = new GUIContent("직접 지정 피벗", "원본 이미지 기준 비율이며 (0,0) 이 왼쪽 아래입니다.");
        private static readonly GUIContent ImagePathLabel = new GUIContent("파일", "GIF 나 격자 시트 이미지. 바꾸면 다음 굽기부터 새 파일로 만듭니다.");
        private static readonly GUIContent ClipNameLabel = new GUIContent("애니메이션 이름", "만들 애니메이션 이름. 프레임 이름은 \"이름_00\" 처럼 붙습니다. 비우면 파일 이름입니다.");
        private static readonly GUIContent LoopLabel = new GUIContent("반복", "원본 따르기: GIF 는 파일의 반복 표시, 격자 시트는 반복.");
        private static readonly GUIContent FpsLabel = new GUIContent("FPS", "격자 시트 애니메이션의 초당 프레임 수.");
        private static readonly GUIContent AddImagesContent = new GUIContent("GIF·이미지 추가...", "GIF 나 격자 시트 이미지를 골라 이 시트에 애니메이션으로 더하고 다시 굽습니다. 프로젝트 밖 파일은 시트 옆으로 복사합니다.");
        private static readonly GUIContent DropZoneContent = new GUIContent("여기에 GIF·이미지를 끌어다 놓으면 이 시트에 애니메이션으로 더하고 다시 굽습니다");
        private static readonly GUIContent GridCellWidthLabel = new GUIContent("칸 너비", "0 이면 열 수로 나눕니다.");
        private static readonly GUIContent GridCellHeightLabel = new GUIContent("칸 높이", "0 이면 행 수로 나눕니다.");
        private static readonly GUIContent GridColumnsLabel = new GUIContent("열 수");
        private static readonly GUIContent GridRowsLabel = new GUIContent("행 수");
        private static readonly GUIContent GridOffsetXLabel = new GUIContent("왼쪽 여백");
        private static readonly GUIContent GridOffsetYLabel = new GUIContent("위쪽 여백");
        private static readonly GUIContent GridSpacingXLabel = new GUIContent("가로 간격");
        private static readonly GUIContent GridSpacingYLabel = new GUIContent("세로 간격");
        private static readonly GUIContent GridSkipEmptyLabel = new GUIContent("빈 칸 건너뛰기");
        private static readonly GUIContent UpContent = new GUIContent("▲", "위로");
        private static readonly GUIContent DownContent = new GUIContent("▼", "아래로");
        private static readonly GUIContent RemoveContent = new GUIContent("✕", "목록에서 빼기. 다시 구울 때 이 파일로 만든 애니메이션과 프레임도 지워집니다.");
        private static readonly GUIContent RemoveSourceContent = new GUIContent("✕", "이 원본을 빼기. 이 원본이 만든 애니메이션을 함께 지울지 묻고, 프레임은 다시 구울 때 빠집니다.");
        private static readonly GUIContent SourceDropContent = new GUIContent("여기에 폴더·JSON·나눈 텍스처·이미지·GIF 를 끌어다 놓으면 이 시트의 원본으로 더하고 다시 굽습니다");
        private static readonly GUIContent AddJsonSourceContent = new GUIContent("JSON 원본 추가...", "Aseprite·TexturePacker JSON 을 골라 이 시트의 원본으로 더하고 다시 굽습니다(프로젝트 안의 JSON).");
        private static readonly GUIContent AddFolderSourceContent = new GUIContent("폴더 원본 추가...", "프레임 이미지 폴더를 골라 이 시트의 원본으로 더하고 다시 굽습니다(프로젝트 안의 폴더).");
        private static readonly GUIContent SourceFolderLabel = new GUIContent("원본 폴더", "이 원본의 프레임 이미지 폴더.");
        private static readonly GUIContent SourceJsonLabel = new GUIContent("JSON", "이 원본의 Aseprite·TexturePacker JSON. 태그와 슬라이스는 이 JSON 의 프레임 번호 기준입니다.");
        private static readonly GUIContent SourceSlicedLabel = new GUIContent("나눈 텍스처", "이 원본의 Sprite Editor 로 나눈(Sprite Mode = Multiple) 텍스처.");

        //== 파일 목록이 이보다 길면 정해진 높이의 스크롤 안에서 보이는 줄만 그립니다.
        private const int FileListScrollThreshold = 30;
        private const float FileListMaxHeight = 240f;

        #endregion

        #region Fields

        private readonly Action _repaint;
        private SpriteSheetAsset _sheet;
        private List<string> _sources = new List<string>();
        private bool _isStale;
        private bool _showFiles;
        private readonly List<bool> _showGrid = new List<bool>();
        private SpriteSheetBaker.Report _lastReport;
        private string _lastReportText;
        private MessageType _lastReportType;
        private string _validationError;

        //== 이미 나눈 텍스처의 스프라이트 수. Refresh 에서만 다시 셉니다.
        private int _slicedCount;
        private GUIContent _slicedLabel;
        private string _addError;

        //== GIF·이미지마다 설명 줄(GIF 길이, 격자 칸 수). Refresh 와 그 칸을 고쳤을 때만 다시 만듭니다.
        private readonly List<string> _imageInfos = new List<string>();

        //== 그리기마다 다시 만들지 않는 글자와 불러온 파일. Refresh 에서 비웁니다.
        private readonly List<ImageRow> _imageRows = new List<ImageRow>();
        private string _imagesHeader;
        private int _imagesHeaderCount = -1;
        private Vector2 _fileScroll;

        //== 추가 원본 목록의 펼침과 오류. 머리 글자는 그릴 때마다 만들지 않도록 원본 수·종류가 바뀔 때만 다시 만듭니다.
        private bool _showExtraSources = true;
        private string _sourceError;
        private readonly List<string> _sourceHeaders = new List<string>();
        private string _sourceHeadersKey;

        #endregion

        #region Constructors

        public SpriteSheetSettingsGui(Action repaint)
        {
            _repaint = repaint;
        }

        #endregion

        #region Properties

        /// <summary>원본이나 설정이 마지막 굽기 뒤에 바뀌었는지.</summary>
        public bool IsStale
        {
            get { return _isStale; }
        }

        /// <summary>지금 다루는 시트.</summary>
        public SpriteSheetAsset Sheet
        {
            get { return _sheet; }
        }

        #endregion

        #region Public API

        /// <summary>다룰 시트를 정하고 원본과 상태를 다시 계산합니다.</summary>
        public void Bind(SpriteSheetAsset sheet)
        {
            if (_sheet != sheet)
            {
                _lastReport = null;
                _lastReportText = null;
                _addError = null;
            }

            _sheet = sheet;
            Refresh();
        }

        /// <summary>프로젝트 변경이 몰려도 한 번만 다시 계산하도록 미룹니다.</summary>
        public void ScheduleRefresh()
        {
            EditorApplication.delayCall -= Refresh;
            EditorApplication.delayCall += Refresh;
        }

        /// <summary>미뤄 둔 다시 계산을 취소합니다. 창이나 인스펙터가 닫힐 때 부릅니다.</summary>
        public void CancelScheduledRefresh()
        {
            EditorApplication.delayCall -= Refresh;
            EditorApplication.delayCall -= RefreshSignature;
        }

        /// <summary>원본 목록과 설명 줄을 다시 만들고 다시 굽기 필요 여부를 계산합니다.</summary>
        public void Refresh()
        {
            _sources = _sheet != null ? SpriteSheetBaker.FindSourceImages(_sheet) : new List<string>();
            _slicedCount = _sheet != null && SpriteSheetBaker.GetSourceKind(_sheet) == SpriteSheetSourceKind.Sliced ? SpriteSheetBaker.LoadSlicedSprites(_sheet.BakeSettings.slicedTexture).Count : 0;
            _slicedLabel = new GUIContent($"원본 텍스처 (이미 나눈 스프라이트 {_slicedCount}개)", "Sprite Editor 에서 나눈(Sprite Mode = Multiple) 텍스처. 굽지 않고 그 스프라이트를 그대로 프레임으로 씁니다.");
            _imageRows.Clear();
            UpdateImageInfos();
            EditorApplication.delayCall -= RefreshSignature;
            RefreshSignature();
        }

        /// <summary>
        /// 원본, GIF·이미지 목록, 설정, 상태, 굽기 버튼을 그립니다. 굽기를 했으면 true 를 돌려주며, 부른 쪽은 자기 화면을 갱신한 뒤 GUIUtility.ExitGUI 를 부르세요.
        /// </summary>
        public bool Draw(SerializedObject serializedObject)
        {
            if (_sheet == null || serializedObject == null)
            {
                return false;
            }

            SerializedProperty settings = serializedObject.FindProperty("_bakeSettings");
            SpriteSheetSourceKind kind = SpriteSheetBaker.GetSourceKind(_sheet);
            EditorGUILayout.LabelField("원본", SpriteSheetCreator.GetKindLabel(kind), EditorStyles.miniBoldLabel);

            switch (kind)
            {
                case SpriteSheetSourceKind.Json:
                    DrawJsonField(serializedObject, settings);
                    break;
                case SpriteSheetSourceKind.Files:
                    DrawFileList(settings);
                    break;
                case SpriteSheetSourceKind.Images:
                    break;
                case SpriteSheetSourceKind.Sliced:
                    return DrawSliced(serializedObject, settings);
                default:
                    //== 폴더 시트도 JSON 을 넣으면 JSON 가져오기로 바뀝니다(예전 인스펙터와 같음).
                    DrawJsonField(serializedObject, settings);
                    DrawFolderField(serializedObject, settings);
                    break;
            }

            bool baked = false;
            if (kind != SpriteSheetSourceKind.Json)
            {
                baked |= DrawImageSources(serializedObject, settings);
            }

            if (baked || DrawExtraSources(serializedObject, settings, kind))
            {
                return true;
            }

            bool hasSources = SpriteSheetBaker.HasExtraSources(_sheet.BakeSettings);
            DrawBakeSettings(serializedObject, settings, kind);
            DrawStatus(kind);

            using (new EditorGUI.DisabledScope(kind == SpriteSheetSourceKind.None))
            {
                string label = kind == SpriteSheetSourceKind.Json && !hasSources ? "다시 가져오기" : "다시 굽기";
                if (GUILayout.Button(_isStale ? $"{label} (필요)" : label, GUILayout.Height(26f)))
                {
                    serializedObject.ApplyModifiedProperties();
                    Bake();
                    serializedObject.Update();
                    baked = true;
                }
            }

            if (_lastReportText != null)
            {
                EditorGUILayout.HelpBox(_lastReportText, _lastReportType);
            }

            return baked;
        }

        /// <summary>시트를 굽고(JSON 은 가져오고) 결과를 남깁니다.</summary>
        public SpriteSheetBaker.Report Bake()
        {
            _lastReport = SpriteSheetBaker.Bake(_sheet);
            _lastReportText = FormatReport(_lastReport, out _lastReportType);
            LogReport(_sheet, _lastReport);
            Refresh();
            return _lastReport;
        }

        /// <summary>
        /// 이 시트에 GIF·이미지를 더하고 다시 굽습니다. 프로젝트 밖 파일은 시트 옆 폴더로 복사합니다. 굽기까지 성공해야 true 입니다.
        /// 실패하면 방금 더한 원본을 목록에서 빼고(Undo 기록 남김) 프로젝트 밖에서 복사한 파일을 지운 뒤, false 와 사유를 돌려주고 시트 설정 안에 보여 줍니다.
        /// </summary>
        public bool AddAndBake(IList<string> paths, out string error)
        {
            error = null;
            List<string> assetPaths = new List<string>();
            List<string> external = new List<string>();
            foreach (string path in paths)
            {
                if (SpriteSheetCreator.TryToAssetPath(path, out string assetPath))
                {
                    assetPaths.Add(assetPath);
                }
                else if (File.Exists(path))
                {
                    external.Add(path);
                }
            }

            SpriteSheetCreatedPaths copied = new SpriteSheetCreatedPaths();
            if (external.Count > 0)
            {
                string folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(_sheet))?.Replace('\\', '/');
                assetPaths.AddRange(SpriteSheetCreator.ImportExternal(external, folder, copied, out error));
                if (error != null)
                {
                    _addError = error;
                    return false;
                }
            }

            List<SpriteSheetImageSource> images = _sheet.BakeSettings.images;
            int before = images.Count;
            if (SpriteSheetCreator.AddImageSources(_sheet, assetPaths, out error) == 0)
            {
                copied.DeleteAll();
                _addError = error;
                return false;
            }

            SpriteSheetBaker.Report report = Bake();
            if (report.Success)
            {
                _addError = null;
                return true;
            }

            //== 굽기에 실패하면 방금 더한 원본을 빼고 복사한 파일을 지워 시트를 더하기 전 상태로 돌립니다.
            Undo.RecordObject(_sheet, "GIF·이미지 추가 되돌리기");
            images.RemoveRange(before, images.Count - before);
            EditorUtility.SetDirty(_sheet);
            copied.DeleteAll();
            error = "더하지 못했습니다: " + report.Error;
            _addError = error;
            Refresh();
            return false;
        }

        /// <summary>
        /// 이 시트에 추가 원본을 더하고 다시 굽습니다(프로젝트 안 경로만). 굽기까지 성공해야 true 입니다.
        /// 실패하면 방금 더한 원본을 빼고(Undo 기록 남김) false 와 사유를 돌려주고 시트 설정 안에 보여 줍니다.
        /// </summary>
        public bool AddSourceAndBake(IList<string> assetPaths, out string error)
        {
            int index = SpriteSheetCreator.AddSource(_sheet, assetPaths, out error);
            if (index < 0)
            {
                _sourceError = error;
                return false;
            }

            SpriteSheetBaker.Report report = Bake();
            if (report.Success)
            {
                _sourceError = null;
                return true;
            }

            //== 굽기에 실패하면 방금 더한 원본을 빼 시트를 더하기 전 상태로 돌립니다(애니메이션은 아직 만들지 않았으므로 지우지 않음).
            SpriteSheetBaker.RemoveExtraSource(_sheet, index, false);
            error = "더하지 못했습니다: " + report.Error;
            _sourceError = error;
            Refresh();
            return false;
        }

        /// <summary>굽기 결과를 화면에 보일 글로 만듭니다.</summary>
        private static string FormatReport(SpriteSheetBaker.Report report, out MessageType type)
        {
            if (!report.Success)
            {
                type = MessageType.Error;
                return "굽기 실패: " + report.Error;
            }

            List<string> lines = new List<string>
            {
                report.PageCount == 0 && report.FrameCount > 0
                    ? $"프레임 {report.FrameCount} 개 (원본 텍스처의 스프라이트를 그대로 씀)."
                    : $"프레임 {report.FrameCount} 개 (텍스처에 들어간 이미지 {report.UniqueCount} 개), 텍스처 {report.PageCount} 장."
            };

            if (report.Added.Count > 0)
            {
                lines.Add("새 프레임: " + string.Join(", ", report.Added));
            }

            if (report.Removed.Count > 0)
            {
                lines.Add("사라진 프레임(이 이름을 쓰는 애니메이션 칸은 비어 보입니다): " + string.Join(", ", report.Removed));
            }

            lines.AddRange(report.Warnings);
            type = report.Removed.Count > 0 || report.Warnings.Count > 0 ? MessageType.Warning : MessageType.Info;
            return string.Join("\n", lines);
        }

        /// <summary>굽기 결과를 콘솔에 남깁니다.</summary>
        public static void LogReport(SpriteSheetAsset sheet, SpriteSheetBaker.Report report)
        {
            bool isImported = SpriteSheetBaker.IsImported(sheet);
            if (report.Success)
            {
                Debug.Log($"[SpriteSheet] '{sheet.name}' 을 {(isImported ? "가져왔습니다" : "구웠습니다")}. 프레임 {report.FrameCount} 개, 텍스처 {report.PageCount} 장.", sheet);
            }
            else
            {
                Debug.LogError($"[SpriteSheet] '{sheet.name}' {(isImported ? "가져오기" : "굽기")} 실패: {report.Error}", sheet);
            }
        }

        #endregion

        #region Private Helpers - Source

        private void DrawJsonField(SerializedObject serializedObject, SerializedProperty settings)
        {
            //== JSON 칸을 비우면 폴더 굽기로 돌아갑니다.
            SerializedProperty importProperty = settings.FindPropertyRelative("importSource");
            bool isImported = !string.IsNullOrEmpty(importProperty.stringValue);
            TextAsset json = isImported ? AssetDatabase.LoadAssetAtPath<TextAsset>(importProperty.stringValue) : null;
            EditorGUI.BeginChangeCheck();
            TextAsset picked = (TextAsset)EditorGUILayout.ObjectField(JsonLabel, json, typeof(TextAsset), false);
            if (EditorGUI.EndChangeCheck())
            {
                string jsonPath = picked != null ? AssetDatabase.GetAssetPath(picked) : string.Empty;
                if (picked == null || jsonPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    importProperty.stringValue = jsonPath;
                    serializedObject.ApplyModifiedProperties();
                    Refresh();
                }
                else
                {
                    Debug.LogWarning("[SpriteSheet] .json 파일을 넣어 주세요.");
                }
            }

            if (isImported && json == null && picked == null)
            {
                EditorGUILayout.HelpBox($"JSON '{importProperty.stringValue}' 을 찾을 수 없습니다. 옮기거나 이름을 바꿨다면 다시 넣어 주세요.", MessageType.Error);
            }
        }

        private void DrawFolderField(SerializedObject serializedObject, SerializedProperty settings)
        {
            SerializedProperty folderProperty = settings.FindPropertyRelative("sourceFolder");
            DefaultAsset folder = string.IsNullOrEmpty(folderProperty.stringValue) ? null : AssetDatabase.LoadAssetAtPath<DefaultAsset>(folderProperty.stringValue);
            EditorGUI.BeginChangeCheck();
            DefaultAsset picked = (DefaultAsset)EditorGUILayout.ObjectField(FolderLabel, folder, typeof(DefaultAsset), false);
            if (EditorGUI.EndChangeCheck())
            {
                string path = picked != null ? AssetDatabase.GetAssetPath(picked) : string.Empty;
                if (picked == null || AssetDatabase.IsValidFolder(path))
                {
                    folderProperty.stringValue = path;
                    serializedObject.ApplyModifiedProperties();
                    Refresh();
                }
                else
                {
                    Debug.LogWarning("[SpriteSheet] 폴더를 넣어 주세요.");
                }
            }

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(settings.FindPropertyRelative("includeSubfolders"), SubfoldersLabel);
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                Refresh();
            }
        }

        private void DrawFileList(SerializedProperty settings)
        {
            SerializedProperty files = settings.FindPropertyRelative("sourceFiles");
            _showFiles = EditorGUILayout.Foldout(_showFiles, $"프레임 이미지 {files.arraySize} 장", true);
            if (!_showFiles)
            {
                return;
            }

            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUI.indentLevel++;
                if (files.arraySize <= FileListScrollThreshold)
                {
                    for (int i = 0; i < files.arraySize; i++)
                    {
                        EditorGUILayout.LabelField(files.GetArrayElementAtIndex(i).stringValue, EditorStyles.miniLabel);
                    }
                }
                else
                {
                    //== 긴 목록은 정해진 높이의 스크롤 안에서 보이는 줄만 그립니다(글자 칸만 있어 컨트롤 ID 는 바뀌지 않음).
                    float line = EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;
                    _fileScroll = EditorGUILayout.BeginScrollView(_fileScroll, GUILayout.Height(FileListMaxHeight));
                    Rect all = GUILayoutUtility.GetRect(1f, files.arraySize * line, GUILayout.ExpandWidth(true));
                    int first = Mathf.Max(0, Mathf.FloorToInt(_fileScroll.y / line));
                    int last = Mathf.Min(files.arraySize - 1, Mathf.CeilToInt((_fileScroll.y + FileListMaxHeight) / line));
                    for (int i = first; i <= last; i++)
                    {
                        EditorGUI.LabelField(new Rect(all.x, all.y + i * line, all.width, EditorGUIUtility.singleLineHeight), files.GetArrayElementAtIndex(i).stringValue, EditorStyles.miniLabel);
                    }

                    EditorGUILayout.EndScrollView();
                }

                EditorGUI.indentLevel--;
            }

            EditorGUILayout.LabelField("프레임 이미지를 더하거나 빼려면 Sprite Animation 창에 다시 끌어다 놓아 새 시트를 만드세요. GIF·격자 시트는 아래에서 더할 수 있습니다.", EditorStyles.wordWrappedMiniLabel);
        }

        #endregion

        #region Private Helpers - Sliced

        //== 이미 나눈 텍스처 시트: 텍스처, Sprite Editor 열기, 도트(원본 임포트 설정을 바꾼다는 안내), 상태, "다시 읽기". 배치·피벗·PPU 설정은 쓰지 않습니다.
        private bool DrawSliced(SerializedObject serializedObject, SerializedProperty settings)
        {
            SerializedProperty textureProperty = settings.FindPropertyRelative("slicedTexture");
            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(textureProperty.stringValue);
            EditorGUI.BeginChangeCheck();
            Texture2D picked = (Texture2D)EditorGUILayout.ObjectField(_slicedLabel, texture, typeof(Texture2D), false);
            if (EditorGUI.EndChangeCheck() && picked != null)
            {
                string path = AssetDatabase.GetAssetPath(picked);
                if (SpriteSheetBaker.IsSlicedTexture(path))
                {
                    textureProperty.stringValue = path;
                    serializedObject.ApplyModifiedProperties();
                    Refresh();
                }
                else
                {
                    _addError = "Sprite Mode 가 Multiple 이고 나눈 스프라이트가 있는 텍스처를 넣어 주세요.";
                }
            }

            if (texture == null)
            {
                EditorGUILayout.HelpBox($"원본 텍스처 '{textureProperty.stringValue}' 을 찾을 수 없습니다. 옮기거나 이름을 바꿨다면 다시 넣어 주세요.", MessageType.Error);
            }

            using (new EditorGUI.DisabledScope(texture == null))
            {
                if (GUILayout.Button(new GUIContent("Sprite Editor 열기", "원본 텍스처를 고르고 Sprite Editor 를 엽니다. 나누기를 바꾸고 Apply 한 뒤 \"다시 읽기\" 를 누르세요."), EditorStyles.miniButton))
                {
                    Selection.activeObject = texture;
                    EditorGUIUtility.PingObject(texture);
                    if (!EditorApplication.ExecuteMenuItem("Window/2D/Sprite Editor"))
                    {
                        _addError = "Sprite Editor 메뉴를 찾지 못했습니다. 텍스처 인스펙터의 Sprite Editor 버튼을 누르세요(2D Sprite 패키지 필요).";
                    }

                    GUIUtility.ExitGUI();
                }
            }

            if (_addError != null)
            {
                EditorGUILayout.HelpBox(_addError, MessageType.Error);
            }

            //== 도트는 다음 다시 읽기에서 원본 텍스처의 필터·압축·밉맵을 한 번 바꿉니다(나누기는 그대로).
            SerializedProperty pixelArt = settings.FindPropertyRelative("pixelArt");
            EditorGUI.BeginChangeCheck();
            bool isPixelArt = EditorGUILayout.Toggle(new GUIContent("도트 (픽셀 아트)", "켜면 다시 읽을 때 원본 텍스처의 임포트 설정을 Point 필터, 압축 없음, 밉맵 끔으로 바꾸고, 끄면 도트를 켜기 전의 원래 설정으로 되돌립니다(남긴 값이 없으면 바꾸지 않음)."), pixelArt.boolValue);
            if (EditorGUI.EndChangeCheck())
            {
                pixelArt.boolValue = isPixelArt;
                settings.FindPropertyRelative("filterMode").intValue = (int)(isPixelArt ? FilterMode.Point : FilterMode.Bilinear);
                serializedObject.ApplyModifiedProperties();
                ScheduleRefreshSignature();
            }

            if (pixelArt.boolValue != settings.FindPropertyRelative("appliedPixelArt").boolValue)
            {
                EditorGUILayout.HelpBox("다시 읽을 때 원본 텍스처 임포트 설정을 바꿉니다" + (pixelArt.boolValue ? "(Point 필터, 압축 없음, 밉맵 끔. 원래 값은 남겨 둡니다)." : "(도트를 켜기 전의 필터·압축·밉맵으로 되돌림).") + " 나눈 스프라이트와 피벗은 그대로입니다.", MessageType.Info);
            }

            EditorGUILayout.LabelField("피벗과 PPU 는 Sprite Editor 와 텍스처 임포트 설정의 값을 씁니다. 애니메이션은 이 창의 프레임 격자에서 범위를 골라 나누세요.", EditorStyles.wordWrappedMiniLabel);
            if (DrawExtraSources(serializedObject, settings, SpriteSheetSourceKind.Sliced))
            {
                return true;
            }

            if (_isStale)
            {
                EditorGUILayout.HelpBox(string.IsNullOrEmpty(_sheet.BakedSignature) ? "아직 읽지 않았습니다." : "원본 텍스처나 나누기가 바뀌었습니다. 다시 읽으세요.", MessageType.Warning);
            }
            else
            {
                EditorGUILayout.HelpBox($"최신 상태입니다. 프레임 {_sheet.Frames.Count} 개.", MessageType.None);
            }

            bool baked = false;
            if (GUILayout.Button(_isStale ? "다시 읽기 (필요)" : "다시 읽기", GUILayout.Height(26f)))
            {
                serializedObject.ApplyModifiedProperties();
                Bake();
                serializedObject.Update();
                baked = true;
            }

            if (_lastReportText != null)
            {
                EditorGUILayout.HelpBox(_lastReportText, _lastReportType);
            }

            return baked;
        }

        #endregion

        #region Private Helpers - Image Sources

        //== GIF·이미지 원본 목록과 추가 버튼, 끌어다 놓는 칸. 추가해서 구웠으면 true.
        private bool DrawImageSources(SerializedObject serializedObject, SerializedProperty settings)
        {
            SerializedProperty images = settings.FindPropertyRelative("images");
            EditorGUILayout.Space(4f);
            if (_imagesHeaderCount != images.arraySize)
            {
                _imagesHeaderCount = images.arraySize;
                _imagesHeader = $"GIF · 격자 시트 ({images.arraySize})";
            }

            EditorGUILayout.LabelField(_imagesHeader, EditorStyles.boldLabel);
            while (_showGrid.Count < images.arraySize)
            {
                _showGrid.Add(false);
            }

            for (int i = 0; i < images.arraySize; i++)
            {
                if (DrawImageSource(serializedObject, images, i))
                {
                    //== 목록 구성이 바뀌었으므로 이번 그리기를 끝냅니다.
                    GUIUtility.ExitGUI();
                }
            }

            if (_validationError != null)
            {
                EditorGUILayout.HelpBox(_validationError, MessageType.Error);
            }

            bool baked = false;
            if (GUILayout.Button(AddImagesContent))
            {
                string absolute = EditorUtility.OpenFilePanelWithFilters("GIF·격자 시트 이미지", Application.dataPath, new[] { "GIF·이미지", "gif,png,jpg,jpeg,psd,tga", "모든 파일", "*" });
                if (!string.IsNullOrEmpty(absolute))
                {
                    serializedObject.ApplyModifiedProperties();
                    baked = AddAndBake(new List<string> { absolute }, out _);
                    serializedObject.Update();
                }

                GUIUtility.ExitGUI();
            }

            baked |= DrawDropZone(serializedObject);
            if (_addError != null)
            {
                EditorGUILayout.HelpBox(_addError, MessageType.Error);
            }

            EditorGUILayout.Space(4f);
            return baked;
        }

        //== 원본 하나. 순서·빼기 버튼을 누르면 true(목록 구성이 바뀜).
        private bool DrawImageSource(SerializedObject serializedObject, SerializedProperty images, int index)
        {
            SerializedProperty image = images.GetArrayElementAtIndex(index);
            SerializedProperty path = image.FindPropertyRelative("path");
            bool isGif = SpriteSheetBaker.IsGifPath(path.stringValue);
            ImageRow row = GetImageRow(index, path.stringValue, isGif);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(row.Header, EditorStyles.miniBoldLabel);
                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(index == 0))
                    {
                        if (GUILayout.Button(UpContent, EditorStyles.miniButtonLeft, GUILayout.Width(22f)))
                        {
                            images.MoveArrayElement(index, index - 1);
                            ApplySourceChange(serializedObject);
                            return true;
                        }
                    }

                    using (new EditorGUI.DisabledScope(index >= images.arraySize - 1))
                    {
                        if (GUILayout.Button(DownContent, EditorStyles.miniButtonMid, GUILayout.Width(22f)))
                        {
                            images.MoveArrayElement(index, index + 1);
                            ApplySourceChange(serializedObject);
                            return true;
                        }
                    }

                    if (GUILayout.Button(RemoveContent, EditorStyles.miniButtonRight, GUILayout.Width(22f)))
                    {
                        //== 이미 구운 원본이면 다음 굽기에서 그 애니메이션도 지워지므로 먼저 묻습니다.
                        string generatedName = image.FindPropertyRelative("generatedClipName").stringValue;
                        if (!string.IsNullOrEmpty(generatedName)
                            && !EditorUtility.DisplayDialog("GIF·이미지 빼기", $"'{Path.GetFileName(path.stringValue)}' 을 목록에서 뺍니다. 다시 구울 때 애니메이션 '{generatedName}' 도 함께 지워집니다.", "빼기", "취소"))
                        {
                            GUIUtility.ExitGUI();
                        }

                        images.DeleteArrayElementAtIndex(index);
                        ApplySourceChange(serializedObject);
                        return true;
                    }
                }

                EditorGUI.BeginChangeCheck();
                UnityEngine.Object current = row.Asset;
                UnityEngine.Object picked = EditorGUILayout.ObjectField(ImagePathLabel, current, typeof(Texture2D), false);
                if (EditorGUI.EndChangeCheck() && picked != null)
                {
                    path.stringValue = AssetDatabase.GetAssetPath(picked);
                    ApplySourceChange(serializedObject);
                    return true;
                }

                if (current == null)
                {
                    EditorGUILayout.HelpBox($"'{path.stringValue}' 을 찾을 수 없습니다. 옮기거나 이름을 바꿨다면 다시 넣어 주세요.", MessageType.Error);
                }

                EditorGUI.BeginChangeCheck();
                SerializedProperty clipName = image.FindPropertyRelative("clipName");
                EditorGUI.BeginChangeCheck();
                string newName = EditorGUILayout.DelayedTextField(ClipNameLabel, clipName.stringValue);
                if (EditorGUI.EndChangeCheck())
                {
                    clipName.stringValue = newName.Trim();
                }

                EditorGUILayout.PropertyField(image.FindPropertyRelative("loop"), LoopLabel);
                if (!isGif)
                {
                    EditorGUILayout.DelayedFloatField(image.FindPropertyRelative("fps"), FpsLabel);
                    _showGrid[index] = EditorGUILayout.Foldout(_showGrid[index], "격자 자르기", true);
                    if (_showGrid[index])
                    {
                        EditorGUI.indentLevel++;
                        DrawGridFields(image.FindPropertyRelative("grid"));
                        EditorGUI.indentLevel--;
                    }
                }

                if (EditorGUI.EndChangeCheck())
                {
                    serializedObject.ApplyModifiedProperties();
                    UpdateImageInfo(index);
                    ScheduleRefreshSignature();
                }

                if (index < _imageInfos.Count && _imageInfos[index] != null)
                {
                    EditorGUILayout.LabelField(_imageInfos[index], EditorStyles.wordWrappedMiniLabel);
                }

                //== 이미 구운 애니메이션의 이름을 바꾸면 다음 굽기에서 제자리에서 바꾸므로, 그 이름을 쓰는 곳을 미리 알립니다.
                string generated = image.FindPropertyRelative("generatedClipName").stringValue;
                string effective = clipName.stringValue.Length > 0 ? clipName.stringValue : Path.GetFileNameWithoutExtension(path.stringValue);
                if (!string.IsNullOrEmpty(generated) && generated != effective)
                {
                    EditorGUILayout.HelpBox($"다시 구우면 애니메이션 '{generated}' 의 이름이 '{effective}' 로 바뀝니다(이벤트, 기준점, 목록 위치는 그대로). 이 이름을 쓰는 씬 오브젝트의 자동 재생 애니메이션, 타임라인 블록, 코드도 고치세요.", MessageType.Warning);
                }
            }

            return false;
        }

        //== 줄의 머리 글자와 불러온 파일. 경로가 바뀌었을 때만 다시 만듭니다.
        private ImageRow GetImageRow(int index, string path, bool isGif)
        {
            while (_imageRows.Count <= index)
            {
                _imageRows.Add(new ImageRow());
            }

            ImageRow row = _imageRows[index];
            if (row.Header == null || !string.Equals(row.Path, path, StringComparison.Ordinal))
            {
                row.Path = path;
                row.Header = $"{(isGif ? "GIF" : "격자")} · {Path.GetFileName(path)}";
                row.Asset = AssetDatabase.LoadMainAssetAtPath(path);
            }

            return row;
        }

        private void ApplySourceChange(SerializedObject serializedObject)
        {
            serializedObject.ApplyModifiedProperties();
            Refresh();
        }

        //== GIF·이미지를 끌어다 놓는 칸. 프로젝트 안팎 파일 모두 받습니다. 놓아서 구웠으면 true.
        private bool DrawDropZone(SerializedObject serializedObject)
        {
            Rect zone = GUILayoutUtility.GetRect(DropZoneContent, SpriteEditorGui.HintLabel, GUILayout.Height(34f), GUILayout.ExpandWidth(true));
            GUI.Box(zone, GUIContent.none, EditorStyles.helpBox);
            GUI.Label(zone, DropZoneContent, SpriteEditorGui.HintLabel);

            UnityEngine.Event current = UnityEngine.Event.current;
            if ((current.type != EventType.DragUpdated && current.type != EventType.DragPerform) || !zone.Contains(current.mousePosition))
            {
                return false;
            }

            string[] paths = DragAndDrop.paths;
            if (paths == null || paths.Length == 0)
            {
                return false;
            }

            bool usable = true;
            foreach (string path in paths)
            {
                usable &= SpriteSheetCreator.IsAddablePath(path) && (File.Exists(path) || File.Exists(FileUtil.GetPhysicalPath(path)));
            }

            DragAndDrop.visualMode = usable ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            bool baked = false;
            if (usable && current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                serializedObject.ApplyModifiedProperties();
                baked = AddAndBake(new List<string>(paths), out _);
                serializedObject.Update();
            }

            current.Use();
            return baked;
        }

        /// <summary>격자 설정 칸들을 그립니다.</summary>
        //== 숫자 칸은 입력을 마칠 때(Enter, 포커스 이동) 반영해 글자마다 다시 계산하지 않습니다.
        internal static void DrawGridFields(SerializedProperty grid)
        {
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("cellWidth"), GridCellWidthLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("cellHeight"), GridCellHeightLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("columns"), GridColumnsLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("rows"), GridRowsLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("offsetX"), GridOffsetXLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("offsetY"), GridOffsetYLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("spacingX"), GridSpacingXLabel);
            EditorGUILayout.DelayedIntField(grid.FindPropertyRelative("spacingY"), GridSpacingYLabel);
            EditorGUILayout.PropertyField(grid.FindPropertyRelative("skipEmptyCells"), GridSkipEmptyLabel);
        }

        //== GIF 는 크기·프레임 수·길이, 격자는 칸 크기와 수를 미리 알려 줍니다.
        private void UpdateImageInfos()
        {
            _imageInfos.Clear();
            if (_sheet == null)
            {
                return;
            }

            foreach (SpriteSheetImageSource image in _sheet.BakeSettings.images)
            {
                _imageInfos.Add(DescribeImage(image));
            }
        }

        //== 한 원본의 설명 줄만 다시 만듭니다(그 원본의 칸을 고쳤을 때).
        private void UpdateImageInfo(int index)
        {
            List<SpriteSheetImageSource> images = _sheet != null ? _sheet.BakeSettings.images : null;
            if (images == null || index < 0 || index >= images.Count || _imageInfos.Count != images.Count)
            {
                UpdateImageInfos();
                return;
            }

            _imageInfos[index] = DescribeImage(images[index]);
        }

        /// <summary>GIF·격자 원본의 설명 줄. 만들기 패널도 씁니다.</summary>
        internal static string DescribeImage(SpriteSheetImageSource image)
        {
            if (image == null || string.IsNullOrEmpty(image.path))
            {
                return null;
            }

            if (image.IsGif)
            {
                SpriteGifInfo info = SpriteSheetCreator.GetGifInfo(image.path);
                if (info == null)
                {
                    return "GIF 를 읽을 수 없습니다.";
                }

                string clamped = info.ClampedFrames > 0 ? $" · 지연이 20 ms 보다 짧은 {info.ClampedFrames} 프레임은 브라우저처럼 100 ms 로 봅니다" : string.Empty;
                return $"{info.Width}x{info.Height}, {info.FrameCount} 프레임, 한 바퀴 {info.TotalMs} ms, 파일의 반복 표시: {(info.Loop ? "반복" : "한 번")}{clamped}";
            }

            if (!SpriteSheetCreator.TryGetImageSize(image.path, out int width, out int height))
            {
                return null;
            }

            return SpriteGridSlicer.TryGetLayout(width, height, image.grid ?? new SpriteSheetGridSettings(), out int cellWidth, out int cellHeight, out int columns, out int rows, out string error)
                ? $"이미지 {width}x{height} → 칸 {cellWidth}x{cellHeight}, {columns}열 x {rows}행 (왼쪽 위부터 순서대로)"
                : error;
        }

        #endregion

        #region Private Helpers - Extra Sources

        //== 추가 원본 목록, 원본 추가 버튼, 끌어다 놓는 칸. 목록 구성이 바뀌거나 구웠으면 true(부른 쪽이 그리기를 끝냄).
        //== 첫 원본이 없으면 추가 원본을 굽지 않으므로 더하기는 막고, 남은 원본을 보고 뺄 수만 있게 경고와 함께 그립니다.
        private bool DrawExtraSources(SerializedObject serializedObject, SerializedProperty settings, SpriteSheetSourceKind kind)
        {
            SerializedProperty sources = settings.FindPropertyRelative("extraSources");
            if (kind == SpriteSheetSourceKind.None && sources.arraySize == 0)
            {
                return false;
            }

            EditorGUILayout.Space(4f);
            UpdateSourceHeaders();
            _showExtraSources = EditorGUILayout.Foldout(_showExtraSources, _sourceHeaders.Count > 0 ? _sourceHeaders[0] : "추가 원본", true, EditorStyles.foldoutHeader);
            if (!_showExtraSources)
            {
                return false;
            }

            if (kind == SpriteSheetSourceKind.None)
            {
                EditorGUILayout.HelpBox("첫 원본이 없어 추가 원본을 굽지 않습니다. 먼저 위에서 첫 원본(폴더·JSON·GIF·이미지)을 정하거나, 필요 없는 추가 원본을 빼세요.", MessageType.Warning);
            }

            for (int i = 0; i < sources.arraySize; i++)
            {
                if (DrawExtraSource(serializedObject, settings, sources, i))
                {
                    GUIUtility.ExitGUI();
                }
            }

            if (kind == SpriteSheetSourceKind.None)
            {
                return false;
            }

            bool baked = false;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(AddJsonSourceContent, EditorStyles.miniButtonLeft))
                {
                    string absolute = EditorUtility.OpenFilePanel("JSON 원본", Application.dataPath, "json");
                    baked = AddPickedSource(serializedObject, absolute);
                    GUIUtility.ExitGUI();
                }

                if (GUILayout.Button(AddFolderSourceContent, EditorStyles.miniButtonRight))
                {
                    string absolute = EditorUtility.OpenFolderPanel("폴더 원본", Application.dataPath, string.Empty);
                    baked = AddPickedSource(serializedObject, absolute);
                    GUIUtility.ExitGUI();
                }
            }

            baked |= DrawSourceDropZone(serializedObject);
            if (_sourceError != null)
            {
                EditorGUILayout.HelpBox(_sourceError, MessageType.Error);
            }

            EditorGUILayout.Space(4f);
            return baked;
        }

        //== 추가 원본 하나. 종류에 맞는 칸(폴더, JSON, 나눈 텍스처, 파일 수, GIF·격자)을 보여 줍니다. 순서·빼기를 누르면 true.
        private bool DrawExtraSource(SerializedObject serializedObject, SerializedProperty settings, SerializedProperty sources, int index)
        {
            SerializedProperty source = sources.GetArrayElementAtIndex(index);
            SpriteSheetSource entry = index < _sheet.BakeSettings.extraSources.Count ? _sheet.BakeSettings.extraSources[index] : null;
            SpriteSheetSourceKind kind = SpriteSheetBaker.GetSourceKind(entry);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(index + 1 < _sourceHeaders.Count ? _sourceHeaders[index + 1] : $"원본 {index + 2}", EditorStyles.miniBoldLabel);
                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(index == 0))
                    {
                        if (GUILayout.Button(UpContent, EditorStyles.miniButtonLeft, GUILayout.Width(22f)))
                        {
                            sources.MoveArrayElement(index, index - 1);
                            MoveFrameCount(settings, sources, index, index - 1);
                            ApplySourceChange(serializedObject);
                            return true;
                        }
                    }

                    using (new EditorGUI.DisabledScope(index >= sources.arraySize - 1))
                    {
                        if (GUILayout.Button(DownContent, EditorStyles.miniButtonMid, GUILayout.Width(22f)))
                        {
                            sources.MoveArrayElement(index, index + 1);
                            MoveFrameCount(settings, sources, index, index + 1);
                            ApplySourceChange(serializedObject);
                            return true;
                        }
                    }

                    if (GUILayout.Button(RemoveSourceContent, EditorStyles.miniButtonRight, GUILayout.Width(22f)))
                    {
                        RemoveSource(serializedObject, index, entry);
                        return true;
                    }
                }

                switch (kind)
                {
                    case SpriteSheetSourceKind.Folder:
                        DrawSourcePath(serializedObject, source.FindPropertyRelative("sourceFolder"), SourceFolderLabel, typeof(DefaultAsset));
                        EditorGUI.BeginChangeCheck();
                        EditorGUILayout.PropertyField(source.FindPropertyRelative("includeSubfolders"), SubfoldersLabel);
                        if (EditorGUI.EndChangeCheck())
                        {
                            ApplySourceChange(serializedObject);
                        }

                        break;

                    case SpriteSheetSourceKind.Json:
                    {
                        DrawSourcePath(serializedObject, source.FindPropertyRelative("importSource"), SourceJsonLabel, typeof(TextAsset));
                        int related = entry?.relatedJsons?.Count ?? 0;
                        if (related > 0)
                        {
                            EditorGUILayout.LabelField($"TexturePacker Multipack: 함께 내보낸 JSON {related} 개도 가져옵니다.", EditorStyles.miniLabel);
                        }

                        break;
                    }

                    case SpriteSheetSourceKind.Sliced:
                        DrawSourcePath(serializedObject, source.FindPropertyRelative("slicedTexture"), SourceSlicedLabel, typeof(Texture2D));
                        break;

                    case SpriteSheetSourceKind.Files:
                        EditorGUILayout.LabelField($"프레임 이미지 {entry.sourceFiles.Count} 장. 바꾸려면 이 원본을 빼고 다시 끌어다 놓으세요.", EditorStyles.wordWrappedMiniLabel);
                        break;

                    case SpriteSheetSourceKind.None:
                        EditorGUILayout.HelpBox("비어 있는 원본입니다. 굽기에서 건너뜁니다. 빼거나 다시 더하세요.", MessageType.Info);
                        break;
                }

                //== 폴더·파일·GIF·격자 원본은 GIF·격자를 더 가질 수 있습니다(첫 원본과 같은 칸).
                if (kind == SpriteSheetSourceKind.Folder || kind == SpriteSheetSourceKind.Files || kind == SpriteSheetSourceKind.Images)
                {
                    SerializedProperty images = source.FindPropertyRelative("images");
                    for (int i = 0; i < images.arraySize; i++)
                    {
                        SerializedProperty image = images.GetArrayElementAtIndex(i);
                        EditorGUILayout.LabelField(Path.GetFileName(image.FindPropertyRelative("path").stringValue), EditorStyles.miniBoldLabel);
                        EditorGUI.BeginChangeCheck();
                        SerializedProperty clipName = image.FindPropertyRelative("clipName");
                        string newName = EditorGUILayout.DelayedTextField(ClipNameLabel, clipName.stringValue);
                        if (newName != clipName.stringValue)
                        {
                            clipName.stringValue = newName.Trim();
                        }

                        EditorGUILayout.PropertyField(image.FindPropertyRelative("loop"), LoopLabel);
                        if (!SpriteSheetBaker.IsGifPath(image.FindPropertyRelative("path").stringValue))
                        {
                            EditorGUILayout.DelayedFloatField(image.FindPropertyRelative("fps"), FpsLabel);
                            EditorGUI.indentLevel++;
                            DrawGridFields(image.FindPropertyRelative("grid"));
                            EditorGUI.indentLevel--;
                        }

                        if (EditorGUI.EndChangeCheck())
                        {
                            serializedObject.ApplyModifiedProperties();
                            ScheduleRefreshSignature();
                        }
                    }
                }
            }

            return false;
        }

        //== 원본 칸의 경로 하나(폴더, JSON, 나눈 텍스처)를 에셋 칸으로 보여 주고 바꿉니다. 바꾸면 원본 목록을 다시 계산합니다.
        private void DrawSourcePath(SerializedObject serializedObject, SerializedProperty pathProperty, GUIContent label, Type type)
        {
            UnityEngine.Object current = string.IsNullOrEmpty(pathProperty.stringValue) ? null : AssetDatabase.LoadAssetAtPath(pathProperty.stringValue, type);
            EditorGUI.BeginChangeCheck();
            UnityEngine.Object picked = EditorGUILayout.ObjectField(label, current, type, false);
            if (EditorGUI.EndChangeCheck() && picked != null)
            {
                string path = AssetDatabase.GetAssetPath(picked);
                bool valid = type == typeof(DefaultAsset) ? AssetDatabase.IsValidFolder(path)
                    : type == typeof(TextAsset) ? path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    : SpriteSheetBaker.IsSlicedTexture(path);
                if (valid)
                {
                    pathProperty.stringValue = path;
                    ApplySourceChange(serializedObject);
                }
                else
                {
                    _sourceError = type == typeof(DefaultAsset) ? "폴더를 넣어 주세요." : type == typeof(TextAsset) ? ".json 파일을 넣어 주세요." : "Sprite Mode 가 Multiple 이고 나눈 스프라이트가 있는 텍스처를 넣어 주세요.";

                    //== 오류 칸이 생겨 아래 컨트롤 수가 달라지므로 이번 그리기를 끝냅니다.
                    GUIUtility.ExitGUI();
                }
            }

            if (current == null && !string.IsNullOrEmpty(pathProperty.stringValue))
            {
                EditorGUILayout.HelpBox($"'{pathProperty.stringValue}' 을 찾을 수 없습니다. 옮기거나 이름을 바꿨다면 다시 넣어 주세요.", MessageType.Error);
            }
        }

        //== 추가 원본 순서를 바꿀 때 원본별 프레임 수 기록도 같이 옮겨, 다음 굽기 전까지 머리 글자의 프레임 수가 맞게 합니다(0 번은 첫 원본이라 +1).
        private static void MoveFrameCount(SerializedProperty settings, SerializedProperty sources, int from, int to)
        {
            SerializedProperty counts = settings.FindPropertyRelative("sourceFrameCounts");
            if (counts != null && counts.arraySize == sources.arraySize + 1)
            {
                counts.MoveArrayElement(from + 1, to + 1);
            }
        }

        //== 원본을 빼기 전에, 그 원본이 만든 애니메이션을 함께 지울지 묻습니다.
        private void RemoveSource(SerializedObject serializedObject, int index, SpriteSheetSource entry)
        {
            serializedObject.ApplyModifiedProperties();
            int recorded = SpriteSheetBaker.CollectRecordedClips(entry).Count;
            bool removeClips = false;
            if (recorded > 0)
            {
                int choice = EditorUtility.DisplayDialogComplex("원본 빼기", $"{SpriteSheetBaker.DescribeSource(entry)} 을 빼고 다시 구울 때 그 프레임도 뺍니다. 이 원본이 만든 애니메이션 {recorded} 개도 지울까요?\n\n남겨 두면 칸이 빈 애니메이션으로 남습니다(타임라인 소유와 다른 원본도 만드는 이름은 언제나 남깁니다).", "애니메이션도 지우기", "취소", "원본만 빼기");
                if (choice == 1)
                {
                    GUIUtility.ExitGUI();
                }

                removeClips = choice == 0;
            }

            SpriteSheetBaker.RemoveExtraSource(_sheet, index, removeClips);
            serializedObject.Update();
            Refresh();
        }

        //== 파일·폴더 고르기 창에서 고른 경로(프로젝트 안)를 원본으로 더하고 굽습니다. 취소면 false.
        private bool AddPickedSource(SerializedObject serializedObject, string absolute)
        {
            if (string.IsNullOrEmpty(absolute))
            {
                return false;
            }

            if (!SpriteSheetCreator.TryToAssetPath(absolute, out string assetPath))
            {
                _sourceError = "프로젝트(Assets) 안의 파일이나 폴더를 골라 주세요. 밖의 파일은 먼저 프로젝트로 복사하세요.";
                return false;
            }

            serializedObject.ApplyModifiedProperties();
            bool baked = AddSourceAndBake(new List<string> { assetPath }, out _);
            serializedObject.Update();
            return baked;
        }

        //== 폴더·JSON·나눈 텍스처·이미지·GIF 를 끌어다 놓는 칸(프로젝트 안 경로만). 놓아서 구웠으면 true.
        private bool DrawSourceDropZone(SerializedObject serializedObject)
        {
            Rect zone = GUILayoutUtility.GetRect(SourceDropContent, SpriteEditorGui.HintLabel, GUILayout.Height(34f), GUILayout.ExpandWidth(true));
            GUI.Box(zone, GUIContent.none, EditorStyles.helpBox);
            GUI.Label(zone, SourceDropContent, SpriteEditorGui.HintLabel);

            UnityEngine.Event current = UnityEngine.Event.current;
            if ((current.type != EventType.DragUpdated && current.type != EventType.DragPerform) || !zone.Contains(current.mousePosition))
            {
                return false;
            }

            string[] paths = DragAndDrop.paths;
            if (paths == null || paths.Length == 0)
            {
                return false;
            }

            List<string> assetPaths = new List<string>();
            bool usable = true;
            foreach (string path in paths)
            {
                usable &= SpriteSheetCreator.TryToAssetPath(path, out string assetPath);
                assetPaths.Add(assetPath);
            }

            DragAndDrop.visualMode = usable ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            bool baked = false;
            if (usable && current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                serializedObject.ApplyModifiedProperties();
                baked = AddSourceAndBake(assetPaths, out _);
                serializedObject.Update();
            }

            current.Use();
            return baked;
        }

        //== 목록 머리("추가 원본 (N)")와 원본마다의 머리("원본 2 · 종류 · 프레임 N 개"). 원본 수·종류·마지막 프레임 수가 바뀔 때만 다시 만듭니다.
        private void UpdateSourceHeaders()
        {
            SpriteSheetBakeSettings settings = _sheet.BakeSettings;
            List<SpriteSheetSource> extras = settings.extraSources ?? new List<SpriteSheetSource>();
            System.Text.StringBuilder key = new System.Text.StringBuilder();
            key.Append(extras.Count);
            foreach (SpriteSheetSource extra in extras)
            {
                key.Append('|').Append(SpriteSheetBaker.DescribeSource(extra));
            }

            foreach (int count in settings.sourceFrameCounts ?? new List<int>())
            {
                key.Append('#').Append(count);
            }

            if (key.ToString() == _sourceHeadersKey)
            {
                return;
            }

            _sourceHeadersKey = key.ToString();
            _sourceHeaders.Clear();
            List<int> counts = settings.sourceFrameCounts ?? new List<int>();
            bool hasCounts = counts.Count == extras.Count + 1 && SpriteSheetBaker.HasExtraSources(settings);
            _sourceHeaders.Add(hasCounts
                ? $"추가 원본 ({extras.Count}) · 첫 원본 프레임 {counts[0]} 개"
                : $"추가 원본 ({extras.Count})");
            for (int i = 0; i < extras.Count; i++)
            {
                string frames = hasCounts ? $" · 프레임 {counts[i + 1]} 개" : string.Empty;
                _sourceHeaders.Add($"원본 {i + 2} · {SpriteSheetBaker.DescribeSource(extras[i])}{frames}");
            }
        }

        #endregion

        #region Private Helpers - Settings

        private void DrawBakeSettings(SerializedObject serializedObject, SerializedProperty settings, SpriteSheetSourceKind kind)
        {
            EditorGUI.BeginChangeCheck();

            //== 도트 토글은 여러 칸을 한 번에 맞추고, 이 시트가 구운 텍스처의 압축도 바로 바꿉니다.
            SerializedProperty pixelArt = settings.FindPropertyRelative("pixelArt");
            EditorGUI.BeginChangeCheck();
            bool isPixelArt = EditorGUILayout.Toggle(PixelArtLabel, pixelArt.boolValue);
            bool pixelArtChanged = EditorGUI.EndChangeCheck();
            if (pixelArtChanged)
            {
                pixelArt.boolValue = isPixelArt;
                settings.FindPropertyRelative("filterMode").intValue = (int)(isPixelArt ? FilterMode.Point : FilterMode.Bilinear);
                if (isPixelArt)
                {
                    settings.FindPropertyRelative("trim").boolValue = true;
                    settings.FindPropertyRelative("padding").intValue = 2;
                    settings.FindPropertyRelative("extrude").intValue = 1;
                    settings.FindPropertyRelative("alphaThreshold").intValue = 0;
                }
            }

            //== 숫자 칸은 입력을 마칠 때 반영해 글자마다 요약을 다시 계산하지 않습니다.
            if (kind != SpriteSheetSourceKind.Json || SpriteSheetBaker.HasExtraSources(_sheet.BakeSettings))
            {
                for (int i = 0; i < PackSettings.Length; i++)
                {
                    SerializedProperty property = settings.FindPropertyRelative(PackSettings[i]);
                    if (property.propertyType == SerializedPropertyType.Integer)
                    {
                        EditorGUILayout.DelayedIntField(property, PackLabels[i]);
                    }
                    else
                    {
                        EditorGUILayout.PropertyField(property, PackLabels[i]);
                    }
                }
            }

            EditorGUILayout.DelayedFloatField(settings.FindPropertyRelative("pixelsPerUnit"), PpuLabel);
            EditorGUILayout.PropertyField(settings.FindPropertyRelative("filterMode"), FilterLabel);
            SerializedProperty pivotMode = settings.FindPropertyRelative("pivotMode");
            EditorGUILayout.PropertyField(pivotMode, PivotLabel);
            if (pivotMode.intValue == (int)SpritePivotMode.Custom)
            {
                EditorGUILayout.PropertyField(settings.FindPropertyRelative("customPivot"), CustomPivotLabel);
            }

            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                if (pixelArtChanged)
                {
                    SpriteSheetBaker.ApplyPixelArtCompression(_sheet, isPixelArt);
                }

                ScheduleRefreshSignature();
            }
        }

        private void DrawStatus(SpriteSheetSourceKind kind)
        {
            if (kind != SpriteSheetSourceKind.None && SpriteSheetBaker.HasExtraSources(_sheet.BakeSettings))
            {
                EditorGUILayout.HelpBox(_isStale
                    ? (string.IsNullOrEmpty(_sheet.BakedSignature) ? "아직 굽지 않았습니다." : "원본이나 설정이 바뀌었습니다. 다시 구워야 합니다.")
                    : $"최신 상태입니다. 프레임 {_sheet.Frames.Count} 개, 텍스처 {_sheet.Pages.Count} 장.", _isStale ? MessageType.Warning : MessageType.None);
                return;
            }

            switch (kind)
            {
                case SpriteSheetSourceKind.None:
                    EditorGUILayout.HelpBox("원본이 없습니다. 원본 폴더에 프레임 이미지 폴더를 넣거나, 위의 GIF·이미지 추가로 애니메이션을 더하세요.", MessageType.Info);
                    return;

                case SpriteSheetSourceKind.Json:
                    EditorGUILayout.HelpBox(_isStale ? "JSON 이나 텍스처가 바뀌었습니다. 다시 가져오세요." : $"최신 상태입니다. 프레임 {_sheet.Frames.Count} 개.", _isStale ? MessageType.Warning : MessageType.None);
                    return;
            }

            if (_isStale)
            {
                string message = string.IsNullOrEmpty(_sheet.BakedSignature)
                    ? $"아직 굽지 않았습니다. 원본 {_sources.Count} 개."
                    : $"원본 이미지나 설정이 바뀌었습니다. 다시 구워야 합니다. 원본 {_sources.Count} 개.";
                EditorGUILayout.HelpBox(message, MessageType.Warning);
                return;
            }

            EditorGUILayout.HelpBox($"최신 상태입니다. 프레임 {_sheet.Frames.Count} 개, 텍스처 {_sheet.Pages.Count} 장.", MessageType.None);
        }

        //== 설정을 고칠 때는 요약 다시 계산을 미뤄, 같은 그리기에서 여러 칸이 바뀌거나 값을 끌어 바꿔도 한 번만 계산합니다.
        private void ScheduleRefreshSignature()
        {
            EditorApplication.delayCall -= RefreshSignature;
            EditorApplication.delayCall += RefreshSignature;
        }

        //== 이미 찾은 원본 목록으로 다시 굽기 필요 여부와 GIF·이미지 확인 결과만 다시 계산합니다.
        private void RefreshSignature()
        {
            _validationError = null;
            if (_sheet == null)
            {
                _isStale = false;
            }
            else
            {
                SpriteSheetSourceKind kind = SpriteSheetBaker.GetSourceKind(_sheet);
                switch (kind != SpriteSheetSourceKind.None && SpriteSheetBaker.HasExtraSources(_sheet.BakeSettings) ? SpriteSheetSourceKind.Json : kind)
                {
                    case SpriteSheetSourceKind.None:
                        _isStale = false;
                        break;

                    //== JSON 과 여러 원본 시트는 요약 전체를 다시 계산합니다(원본마다의 파일을 찾음).
                    case SpriteSheetSourceKind.Json:
                        _isStale = SpriteSheetBaker.IsStale(_sheet);
                        break;
                    default:
                        _isStale = string.IsNullOrEmpty(_sheet.BakedSignature) || _sheet.BakedSignature != SpriteSheetBaker.ComputeSignature(_sheet, _sources);
                        _validationError = SpriteSheetBaker.ValidateImageSources(_sheet.BakeSettings, _sheet);
                        break;
                }
            }

            _repaint?.Invoke();
        }

        #endregion
    }
}
