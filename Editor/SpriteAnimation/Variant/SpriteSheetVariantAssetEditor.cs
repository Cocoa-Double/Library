using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 변형 에셋 인스펙터입니다. 원본·결과 시트, 색 바꾸기 규칙, 원본에서 색 뽑기, 원본·결과 미리보기, 굽기를 한곳에서 다룹니다.
    /// </summary>
    /// <remarks>
    /// 미리보기는 굽기와 같은 계산(SpriteColorSwap.Apply)을 원본 프레임 하나에 적용해 보여 주고, 고른 규칙의 영역을 겹쳐 그립니다(초록 포함, 빨강 제외, 노랑 피벗).
    /// 색 뽑기는 원본 시트(프레임 패턴으로 거름)에서 쓰인 색을 많이 쓰인 순으로 보여 주며, 누르면 고른 규칙의 대응표에 from 으로 더합니다.
    /// 상태(설정 문제, 다시 굽기 필요)는 한 번의 delayCall 로 모아 계산하고, 설정 검사(Validate)는 Source·Output 이 바뀌거나 프로젝트가 바뀔 때만 다시 합니다.
    /// 미리보기는 프레임 목록과 이름, 결과 그림을 캐시하고 에셋의 변경 횟수와 프레임 번호가 바뀔 때만 다시 만듭니다.
    /// </remarks>
    [CustomEditor(typeof(SpriteSheetVariantAsset))]
    public sealed class SpriteSheetVariantAssetEditor : UnityEditor.Editor
    {
        #region Constants

        private const int MaxPaletteColors = 96;
        private const float SwatchSize = 22f;

        //== 색 뽑기 툴팁 끝에 붙는 "이미 대응표에 있음" 표시.
        private const string UsedMark = " · 이미 대응표에 있음";

        #endregion

        #region Fields

        private SerializedProperty _source;
        private SerializedProperty _includeTimelineOutputs;
        private SerializedProperty _colorRules;

        private bool _isStale;
        private string _validation;
        private bool _isValidationDirty = true;
        private bool _isRefreshScheduled;
        private int _lastDirtyCount = -1;
        private int _projectVersion;
        private SpriteSheetAsset _lastSource;
        private SpriteSheetAsset _lastOutput;
        private SpriteSheetBaker.Report _lastReport;

        private int _ruleIndex;
        private bool _showPalette = true;
        private string _paletteFilter = string.Empty;
        private List<KeyValuePair<int, int>> _palette;
        private GUIContent[] _paletteTips;
        private string _paletteTipsKey;
        private string _hexPairs = string.Empty;

        private bool _showPreview = true;
        private int _previewFrame;
        private int _previewZoom = 2;
        private Texture2D _previewSource;
        private Texture2D _previewResult;
        private Vector2 _previewPivot;
        private string _previewKey;
        private List<SpriteFrame> _previewFrames;
        private GUIContent[] _previewNames;
        private string _previewFramesKey;

        #endregion

        #region Unity Messages

        private void OnEnable()
        {
            _source = serializedObject.FindProperty("_source");
            _includeTimelineOutputs = serializedObject.FindProperty("_includeTimelineOutputs");
            _colorRules = serializedObject.FindProperty("_colorRules");
            _isValidationDirty = true;
            RefreshStatus();
            EditorApplication.projectChanged += OnProjectChanged;
        }

        private void OnDisable()
        {
            EditorApplication.projectChanged -= OnProjectChanged;
            EditorApplication.delayCall -= RefreshStatus;
            _isRefreshScheduled = false;
            DestroyPreview();

            //== 미리보기·색 뽑기가 읽은 원본 텍스처 픽셀을 메모리에 남기지 않습니다.
            SpriteSheetVariantBaker.ClearPreviewCache();
        }

        public override void OnInspectorGUI()
        {
            SpriteSheetVariantAsset variant = (SpriteSheetVariantAsset)target;
            int dirtyCount = EditorUtility.GetDirtyCount(variant);
            if (dirtyCount != _lastDirtyCount)
            {
                _lastDirtyCount = dirtyCount;

                //== Undo 등으로 Source·Output 이 바뀌었을 때만 설정 검사를 다시 합니다.
                bool sheetsChanged = variant.Source != _lastSource || variant.Output != _lastOutput;
                _lastSource = variant.Source;
                _lastOutput = variant.Output;
                ScheduleRefresh(sheetsChanged);
            }

            serializedObject.Update();
            EditorGUILayout.HelpBox("원본 시트의 프레임·애니메이션을 그대로 옮기고 그림에만 규칙을 적용해 결과 시트(스킨)를 만듭니다. 이름·피벗·기준점·길이·이벤트가 같아 SwapSheet 로 갈아입힐 수 있습니다.", MessageType.None);

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(_source, new GUIContent("Source", "그림을 가져올 원본 시트."));
            if (EditorGUI.EndChangeCheck())
            {
                //== 아래의 미리보기·도우미가 그리는 컨트롤 수가 달라지므로 이번 그리기를 끊습니다.
                serializedObject.ApplyModifiedProperties();
                _palette = null;
                _previewKey = null;
                _previewFramesKey = null;
                ScheduleRefresh(true);
                GUIUtility.ExitGUI();
            }

            DrawOutputField(variant);
            int ruleCountBefore = variant.ColorRules.Count;
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(_includeTimelineOutputs, new GUIContent("Include Timeline Outputs", _includeTimelineOutputs.tooltip));
            EditorGUILayout.Space();
            EditorGUILayout.PropertyField(_colorRules, new GUIContent("Color Rules", "색 바꾸기 규칙. 위에서부터 처음 맞는 규칙 하나만 적용합니다."), true);
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                _previewKey = null;
                _previewFramesKey = null;
                ScheduleRefresh(false);

                //== 규칙이 0 개와 1 개 이상 사이로 바뀌면 도우미 영역의 컨트롤 수가 달라지므로 이번 그리기를 끊습니다.
                if ((ruleCountBefore == 0) != (variant.ColorRules.Count == 0))
                {
                    GUIUtility.ExitGUI();
                }
            }

            DrawRuleHelpers(variant);
            DrawPreview(variant);
            DrawBake(variant);
            serializedObject.ApplyModifiedProperties();
        }

        #endregion

        #region Private Helpers - Sections

        private void DrawOutputField(SpriteSheetVariantAsset variant)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                SpriteSheetAsset output = (SpriteSheetAsset)EditorGUILayout.ObjectField(new GUIContent("Output", "결과를 넣을 시트. 원본과 달라야 하며 자기 원본(폴더·JSON)이 없는 빈 시트여야 합니다."), variant.Output, typeof(SpriteSheetAsset), false);
                if (EditorGUI.EndChangeCheck())
                {
                    serializedObject.ApplyModifiedProperties();
                    SpriteSheetVariantBaker.ChangeOutput(variant, output);
                    serializedObject.Update();
                    ScheduleRefresh(true);
                    GUIUtility.ExitGUI();
                }

                using (new EditorGUI.DisabledScope(variant.Output != null))
                {
                    if (GUILayout.Button(new GUIContent("결과 시트 만들기", "이 에셋 옆에 빈 시트를 만들어 결과 시트로 지정합니다."), GUILayout.Width(110f)))
                    {
                        serializedObject.ApplyModifiedProperties();
                        SpriteSheetVariantBaker.CreateOutputSheet(variant);
                        serializedObject.Update();
                        ScheduleRefresh(true);
                        GUIUtility.ExitGUI();
                    }
                }
            }
        }

        //== 규칙 고르기, 16 진수로 한꺼번에 더하기, 원본 팔레트에서 뽑기.
        private void DrawRuleHelpers(SpriteSheetVariantAsset variant)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("규칙 도우미", EditorStyles.boldLabel);
            if (variant.ColorRules.Count == 0)
            {
                if (GUILayout.Button("규칙 추가"))
                {
                    Undo.RecordObject(variant, "규칙 추가");
                    variant.ColorRules.Add(new SpriteColorSwapRule { label = "rule 0" });
                    EditorUtility.SetDirty(variant);
                    serializedObject.Update();
                    _previewKey = null;
                    ScheduleRefresh(false);
                    GUIUtility.ExitGUI();
                }

                return;
            }

            string[] ruleNames = new string[variant.ColorRules.Count];
            for (int i = 0; i < ruleNames.Length; i++)
            {
                SpriteColorSwapRule rule = variant.ColorRules[i];
                ruleNames[i] = $"{i}: {(rule != null && !string.IsNullOrEmpty(rule.label) ? rule.label : "(이름 없음)")}";
            }

            _ruleIndex = Mathf.Clamp(_ruleIndex, 0, ruleNames.Length - 1);
            _ruleIndex = EditorGUILayout.Popup(new GUIContent("대상 규칙", "아래 도우미가 색을 더하고, 미리보기가 영역을 그릴 규칙."), _ruleIndex, ruleNames);
            SpriteColorSwapRule selected = variant.ColorRules[_ruleIndex];
            if (selected == null)
            {
                return;
            }

            //== "7cb4d2>f2a0c0, 77a4ce>e890b8" 처럼 from>to 쌍을 쉼표·줄바꿈으로 나눠 한꺼번에 더합니다.
            using (new EditorGUILayout.HorizontalScope())
            {
                _hexPairs = EditorGUILayout.TextField(new GUIContent("16진수 쌍", "from>to 를 쉼표로 나눠 적습니다. 예: 7cb4d2>f2a0c0, 77a4ce>e890b8"), _hexPairs);
                if (GUILayout.Button("더하기", GUILayout.Width(56f)))
                {
                    AddHexPairs(variant, selected);
                }
            }

            _showPalette = EditorGUILayout.Foldout(_showPalette, "원본에서 색 뽑기 (누르면 대상 규칙에 from 으로 더함)", true);
            if (!_showPalette)
            {
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _paletteFilter = EditorGUILayout.TextField(new GUIContent("프레임 패턴", "이 패턴의 프레임에서만 색을 셉니다. 비우면 대상 규칙의 패턴."), _paletteFilter);
                if (GUILayout.Button("읽기", GUILayout.Width(56f)))
                {
                    LoadPalette(variant, string.IsNullOrEmpty(_paletteFilter) ? selected.frameFilter : _paletteFilter);
                }
            }

            if (_palette == null)
            {
                EditorGUILayout.HelpBox("읽기를 누르면 원본 시트에서 쓰인 색을 많이 쓰인 순으로 보여 줍니다.", MessageType.None);
                return;
            }

            float width = EditorGUIUtility.currentViewWidth - 40f;
            int perRow = Mathf.Max(1, Mathf.FloorToInt(width / (SwatchSize + 2f)));
            int count = Mathf.Min(_palette.Count, MaxPaletteColors);
            UpdatePaletteTips(selected, count);
            for (int start = 0; start < count; start += perRow)
            {
                Rect row = GUILayoutUtility.GetRect(width, SwatchSize + 2f);
                for (int i = start; i < Mathf.Min(count, start + perRow); i++)
                {
                    int rgb = _palette[i].Key;
                    Color32 color = new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
                    Rect swatch = new Rect(row.x + (i - start) * (SwatchSize + 2f), row.y, SwatchSize, SwatchSize);
                    EditorGUI.DrawRect(swatch, color);
                    //== 툴팁 끝의 표시로 대응표에 이미 있는지 압니다(UpdatePaletteTips 가 규칙이 바뀔 때만 다시 만듦).
                    GUIContent tip = _paletteTips[i];
                    bool used = tip.tooltip.EndsWith(UsedMark, StringComparison.Ordinal);
                    if (used)
                    {
                        EditorGUI.DrawRect(new Rect(swatch.x, swatch.yMax - 3f, swatch.width, 3f), Color.white);
                    }

                    if (GUI.Button(swatch, tip, GUIStyle.none) && !used)
                    {
                        Undo.RecordObject(variant, "색 추가");
                        selected.colors.Add(new SpriteColorPair { from = color, to = color });
                        EditorUtility.SetDirty(variant);
                        _previewKey = null;
                        _paletteTipsKey = null;
                        serializedObject.Update();
                        ScheduleRefresh(false);
                    }
                }
            }

            if (_palette.Count > MaxPaletteColors)
            {
                EditorGUILayout.LabelField($"많이 쓰인 {MaxPaletteColors} 색만 보여 줍니다(전체 {_palette.Count} 색). 프레임 패턴으로 좁히세요.", EditorStyles.miniLabel);
            }
        }

        private void DrawPreview(SpriteSheetVariantAsset variant)
        {
            EditorGUILayout.Space();
            _showPreview = EditorGUILayout.Foldout(_showPreview, "미리보기 (왼쪽 원본, 오른쪽 결과)", true);
            if (!_showPreview || variant.Source == null)
            {
                return;
            }

            //== 프레임 목록은 원본 시트·설정·변형 에셋이 바뀌거나 프로젝트가 바뀔 때만 다시 모읍니다.
            SpriteSheetAsset source = variant.Source;
            string framesKey = source.GetInstanceID() + "|" + EditorUtility.GetDirtyCount(source) + "|" + _lastDirtyCount + "|" + _projectVersion + "|" + (variant.IncludeTimelineOutputs ? '1' : '0');
            if (_previewFrames == null || framesKey != _previewFramesKey)
            {
                _previewFramesKey = framesKey;
                _previewFrames = SpriteSheetVariantBaker.CollectFrames(source, variant.IncludeTimelineOutputs ? null : SpriteTimelineBaker.FindTargetsForOutput(source));
                _previewNames = new GUIContent[_previewFrames.Count];
                for (int i = 0; i < _previewNames.Length; i++)
                {
                    _previewNames[i] = new GUIContent(_previewFrames[i].name);
                }

                _previewKey = null;
            }

            List<SpriteFrame> frames = _previewFrames;
            if (frames.Count == 0)
            {
                EditorGUILayout.HelpBox("원본 시트에 옮길 프레임이 없습니다.", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _previewFrame = EditorGUILayout.Popup(new GUIContent("프레임"), Mathf.Clamp(_previewFrame, 0, _previewNames.Length - 1), _previewNames);
                _previewZoom = EditorGUILayout.IntSlider(_previewZoom, 1, 6, GUILayout.Width(140f));
            }

            //== 결과 그림은 변형 에셋의 변경 횟수(규칙 수정, Undo 포함)와 프레임 번호가 바뀔 때만 다시 만듭니다.
            int frameIndex = Mathf.Clamp(_previewFrame, 0, frames.Count - 1);
            SpriteFrame frame = frames[frameIndex];
            string key = _lastDirtyCount + "|" + frameIndex + "|" + _previewFramesKey;
            if (key != _previewKey)
            {
                _previewKey = key;
                BuildPreview(variant, frame);
            }

            if (_previewSource == null || _previewResult == null)
            {
                EditorGUILayout.HelpBox($"프레임 '{frame.name}' 의 그림을 읽을 수 없습니다.", MessageType.Info);
                return;
            }

            float w = _previewSource.width * _previewZoom;
            float h = _previewSource.height * _previewZoom;
            Rect area = GUILayoutUtility.GetRect(w * 2f + 12f, h + 4f, GUILayout.ExpandWidth(false));
            Rect left = new Rect(area.x, area.y, w, h);
            Rect right = new Rect(area.x + w + 12f, area.y, w, h);
            EditorGUI.DrawRect(left, new Color(0.18f, 0.18f, 0.18f));
            EditorGUI.DrawRect(right, new Color(0.18f, 0.18f, 0.18f));
            GUI.DrawTexture(left, _previewSource, ScaleMode.StretchToFill);
            GUI.DrawTexture(right, _previewResult, ScaleMode.StretchToFill);

            SpriteColorSwapRule rule = _ruleIndex < variant.ColorRules.Count ? variant.ColorRules[_ruleIndex] : null;
            DrawRegions(left, rule, frame.name);
            DrawRegions(right, rule, frame.name);
            EditorGUILayout.LabelField($"영역은 고른 규칙 기준입니다(초록 포함, 빨강 제외, 노랑 피벗). 피벗 {_previewPivot.x:0.#}, {_previewPivot.y:0.#}. 좌표는 피벗에서 떨어진 픽셀(오른쪽·위쪽 양수).", EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawBake(SpriteSheetVariantAsset variant)
        {
            EditorGUILayout.Space();
            if (_validation != null)
            {
                EditorGUILayout.HelpBox(_validation, MessageType.Warning);
            }
            else
            {
                string status = string.IsNullOrEmpty(variant.BakedSignature)
                    ? "아직 굽지 않았습니다."
                    : _isStale ? "규칙이나 원본이 바뀌었습니다. 다시 구워야 합니다." : $"최신 상태입니다. 프레임 {variant.OwnedFrames.Count} 개, 애니메이션 {variant.OwnedClips.Count} 개, 텍스처 {variant.Pages.Count} 장.";
                EditorGUILayout.HelpBox(status, _isStale ? MessageType.Warning : MessageType.None);
            }

            using (new EditorGUI.DisabledScope(_validation != null))
            {
                if (GUILayout.Button(_isStale ? "굽기 (필요)" : "굽기", GUILayout.Height(26f)))
                {
                    serializedObject.ApplyModifiedProperties();
                    _lastReport = SpriteSheetVariantBaker.Bake(variant);
                    if (!_lastReport.Success)
                    {
                        Debug.LogError($"[SpriteSheetVariant] '{variant.name}' 굽기 실패: {_lastReport.Error}", variant);
                    }
                    else if (_lastReport.Warnings.Count > 0)
                    {
                        Debug.LogWarning($"[SpriteSheetVariant] '{variant.name}' 굽기 경고:\n{string.Join("\n", _lastReport.Warnings)}", variant);
                    }

                    serializedObject.Update();
                    ScheduleRefresh(true);
                    GUIUtility.ExitGUI();
                }
            }

            if (_lastReport != null)
            {
                EditorGUILayout.HelpBox(_lastReport.Success ? $"프레임 {_lastReport.FrameCount} 개, 텍스처 {_lastReport.PageCount} 장. 경고 {_lastReport.Warnings.Count} 개(콘솔)." : "굽기 실패: " + _lastReport.Error, _lastReport.Success ? MessageType.Info : MessageType.Error);
            }

            if (variant.Output != null && GUILayout.Button("결과 시트 열기"))
            {
                SpriteAnimationWindow.Open(variant.Output);
            }
        }

        #endregion

        #region Private Helpers - Work

        private void AddHexPairs(SpriteSheetVariantAsset variant, SpriteColorSwapRule rule)
        {
            string[] parts = _hexPairs.Split(new[] { ',', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries);
            List<SpriteColorPair> pairs = new List<SpriteColorPair>();
            foreach (string part in parts)
            {
                string[] sides = part.Split('>');
                if (sides.Length != 2 || !SpriteColorSwap.TryParseHex(sides[0], out Color32 from) || !SpriteColorSwap.TryParseHex(sides[1], out Color32 to))
                {
                    EditorUtility.DisplayDialog("16진수 쌍", $"'{part.Trim()}' 를 읽지 못했습니다. from>to 형식(예: 7cb4d2>f2a0c0)으로 적으세요.", "확인");
                    return;
                }

                pairs.Add(new SpriteColorPair { from = from, to = to });
            }

            Undo.RecordObject(variant, "색 쌍 추가");
            foreach (SpriteColorPair pair in pairs)
            {
                rule.colors.Add(pair);
            }

            EditorUtility.SetDirty(variant);
            _hexPairs = string.Empty;
            _previewKey = null;
            _paletteTipsKey = null;
            serializedObject.Update();
            ScheduleRefresh(false);
        }

        private static bool HasFrom(SpriteColorSwapRule rule, Color32 color)
        {
            foreach (SpriteColorPair pair in rule.colors)
            {
                if (pair != null && SpriteColorSwap.SameColor(pair.from, color, 0))
                {
                    return true;
                }
            }

            return false;
        }

        private void LoadPalette(SpriteSheetVariantAsset variant, string filter)
        {
            Dictionary<int, int> counts = SpriteSheetVariantBaker.CollectPalette(variant, filter);
            _palette = new List<KeyValuePair<int, int>>(counts);
            _palette.Sort((a, b) => b.Value != a.Value ? b.Value.CompareTo(a.Value) : a.Key.CompareTo(b.Key));
            _paletteTipsKey = null;
        }

        //== 색 칸의 툴팁(색, 픽셀 수, 대응표에 있는지)을 고른 규칙이나 에셋이 바뀔 때만 다시 만듭니다.
        private void UpdatePaletteTips(SpriteColorSwapRule selected, int count)
        {
            string key = _ruleIndex + "|" + _lastDirtyCount + "|" + count;
            if (_paletteTips != null && _paletteTips.Length == count && key == _paletteTipsKey)
            {
                return;
            }

            _paletteTipsKey = key;
            _paletteTips = new GUIContent[count];
            for (int i = 0; i < count; i++)
            {
                int rgb = _palette[i].Key;
                Color32 color = new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
                bool used = HasFrom(selected, color);
                _paletteTips[i] = new GUIContent(string.Empty, $"#{SpriteColorSwap.ToHex(color)} · {_palette[i].Value} 픽셀{(used ? UsedMark : string.Empty)}");
            }
        }

        private void BuildPreview(SpriteSheetVariantAsset variant, SpriteFrame frame)
        {
            DestroyPreview();
            Color32[] source = SpriteSheetVariantBaker.PreviewFrame(variant, frame, false, out int width, out int height, out Vector2 pivot);
            Color32[] result = SpriteSheetVariantBaker.PreviewFrame(variant, frame, true, out _, out _, out _);
            if (source == null || result == null)
            {
                return;
            }

            _previewPivot = pivot;
            _previewSource = MakeTexture(source, width, height);
            _previewResult = MakeTexture(result, width, height);
        }

        private static Texture2D MakeTexture(Color32[] pixels, int width, int height)
        {
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture;
        }

        private void DestroyPreview()
        {
            if (_previewSource != null)
            {
                DestroyImmediate(_previewSource);
            }

            if (_previewResult != null)
            {
                DestroyImmediate(_previewResult);
            }

            _previewSource = null;
            _previewResult = null;
        }

        //== 영역(피벗 기준, 위쪽 양수)을 미리보기 사각형(위쪽이 0)에 그립니다.
        private void DrawRegions(Rect view, SpriteColorSwapRule rule, string frameName)
        {
            float zoom = _previewZoom;
            float height = _previewSource.height;
            Vector2 pivotGui = new Vector2(view.x + _previewPivot.x * zoom, view.y + (height - _previewPivot.y) * zoom);
            EditorGUI.DrawRect(new Rect(pivotGui.x - 2f, pivotGui.y - 2f, 4f, 4f), Color.yellow);
            if (rule?.regions == null)
            {
                return;
            }

            foreach (SpriteColorRegion region in rule.regions)
            {
                if (region == null || !SpriteColorSwap.MatchesFrame(region.frameFilter, frameName))
                {
                    continue;
                }

                RectInt r = region.rect;
                Rect gui = new Rect(pivotGui.x + r.x * zoom, pivotGui.y - (r.y + r.height) * zoom, r.width * zoom, r.height * zoom);
                Color color = region.exclude ? new Color(1f, 0.25f, 0.25f, 0.9f) : new Color(0.3f, 1f, 0.4f, 0.9f);
                DrawOutline(gui, color);
            }
        }

        private static void DrawOutline(Rect rect, Color color)
        {
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1f), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 1f, rect.height), color);
            EditorGUI.DrawRect(new Rect(rect.xMax - 1f, rect.y, 1f, rect.height), color);
        }

        private void OnProjectChanged()
        {
            //== 다른 변형 에셋이 같은 결과 시트를 쓰게 되는 등 설정 검사 결과가 달라질 수 있습니다.
            _projectVersion++;
            ScheduleRefresh(true);
        }

        //== 상태 계산을 한 번의 delayCall 로 모읍니다. validate 가 true 면 설정 검사도 다시 합니다.
        private void ScheduleRefresh(bool validate)
        {
            _isValidationDirty |= validate;
            if (_isRefreshScheduled)
            {
                return;
            }

            _isRefreshScheduled = true;
            EditorApplication.delayCall += RefreshStatus;
        }

        private void RefreshStatus()
        {
            EditorApplication.delayCall -= RefreshStatus;
            _isRefreshScheduled = false;
            if (this == null || target == null)
            {
                return;
            }

            SpriteSheetVariantAsset variant = (SpriteSheetVariantAsset)target;
            if (_isValidationDirty)
            {
                _isValidationDirty = false;
                _validation = SpriteSheetVariantBaker.Validate(variant);
            }

            _isStale = _validation == null && SpriteSheetVariantBaker.IsStale(variant);
            Repaint();
        }

        #endregion
    }
}
