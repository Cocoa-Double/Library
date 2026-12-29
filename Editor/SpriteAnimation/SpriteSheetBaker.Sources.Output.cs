using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    //== 여러 원본 굽기의 스프라이트·프레임 목록·애니메이션 쓰기.
    public static partial class SpriteSheetBaker
    {
        #region Private Helpers - Sources Output

        //== 배치한 그림과 JSON 프레임의 스프라이트를 하위 에셋으로 맞춥니다. 같은 이름은 내용만 덮어써 참조를 지키고, 이번에 쓰지 않은 스프라이트는 지웁니다.
        //== JSON 프레임의 스프라이트를 "프레임 이름 → 스프라이트" 로 돌려줍니다(배치한 그림은 Unique.Sprite 에 넣음).
        private static Dictionary<string, Sprite> UpdateSourceSprites(SpriteSheetAsset sheet, string sheetPath, List<Unique> uniques, List<Texture2D> pages, int extrude, List<SourceView> views, SpriteSheetBakeSettings settings)
        {
            SubAssetSpriteWriter writer = new SubAssetSpriteWriter(sheet, sheetPath);
            float pixelsPerUnit = settings.pixelsPerUnit > 0f ? settings.pixelsPerUnit : 100f;
            foreach (Unique unique in uniques)
            {
                unique.Sprite = writer.Place(pages[unique.Page], unique.GetSpriteRect(extrude), unique.GetNormalizedPivot(), pixelsPerUnit, unique.Name);
            }

            Dictionary<string, Sprite> jsonSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            foreach (SourceView view in views)
            {
                if (view.Json == null)
                {
                    continue;
                }

                foreach (SpriteSheetImporter.JsonSprite plan in view.Json.Sprites)
                {
                    jsonSprites[plan.FrameName] = writer.Place(plan.Texture, plan.Rect, plan.Pivot, pixelsPerUnit, plan.FrameName);
                }
            }

            writer.DeleteUnused();
            return jsonSprites;
        }

        //== 원본 순서로 프레임 목록을 다시 만듭니다. 같은 이름 프레임의 기준점을 옮기고(JSON 슬라이스는 새 값), 다른 에셋(타임라인)의 프레임은 뒤에 둡니다.
        private static void UpdateSourceFrames(SpriteSheetAsset sheet, List<SourceView> views, List<Unique> uniques, Dictionary<string, Sprite> jsonSprites, Report report)
        {
            List<SpriteFrame> external = TakeExternalFrames(sheet);
            Dictionary<string, SpriteFrame> previous = CollectPreviousFrames(sheet, external);

            Dictionary<string, Sprite> packedSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            foreach (Unique unique in uniques)
            {
                foreach (string name in unique.Names)
                {
                    if (!packedSprites.ContainsKey(name))
                    {
                        packedSprites.Add(name, unique.Sprite);
                    }
                }
            }

            List<SpriteFrame> frames = new List<SpriteFrame>();

            foreach (SourceView view in views)
            {
                if (view.Json != null)
                {
                    foreach (SpriteSheetImporter.JsonSprite plan in view.Json.Sprites)
                    {
                        SpriteFrame frame = AddFrame(frames, previous, report, plan.FrameName, jsonSprites[plan.FrameName]);
                        SpriteSheetImporter.ApplySlices(frame, view.Json, plan.Index, view.Settings);
                    }

                    continue;
                }

                if (view.Sliced != null)
                {
                    foreach (Sprite sprite in view.Sliced)
                    {
                        AddFrame(frames, previous, report, sprite.name, sprite);
                    }

                    continue;
                }

                //== 배치한 원본은 한 원본 굽기처럼 이름 순(run_2 다음 run_10)입니다.
                List<string> names = new List<string>(view.FrameNames);
                names.Sort(NaturalStringComparer.Instance);
                foreach (string name in names)
                {
                    if (packedSprites.TryGetValue(name, out Sprite sprite))
                    {
                        AddFrame(frames, previous, report, name, sprite);
                    }
                }
            }

            report.Removed.AddRange(previous.Keys);
            AppendExternalFrames(frames, external, report);
            sheet.Frames.Clear();
            sheet.Frames.AddRange(frames);
            sheet.MarkDirty();
        }

        //== 프레임 하나를 목록 끝에 더합니다. 같은 이름의 예전 프레임이 있으면 기준점을 옮기고, 없으면 새 프레임으로 알립니다.
        private static SpriteFrame AddFrame(List<SpriteFrame> frames, Dictionary<string, SpriteFrame> previous, Report report, string name, Sprite sprite)
        {
            SpriteFrame frame = new SpriteFrame { name = name, sprite = sprite };
            if (previous.TryGetValue(name, out SpriteFrame old))
            {
                frame.sockets = old.sockets ?? new List<SpriteSocket>();
                previous.Remove(name);
            }
            else
            {
                report.Added.Add(name);
            }

            frames.Add(frame);
            return frame;
        }

        //== 원본들의 애니메이션을 만들거나 고치고, 전에 원본들이 만들었는데 이번에는 아무 원본도 만들지 않은 이름을 지웁니다. 기록은 원본마다 남깁니다.
        //== emptyBefore 가 있으면(기록이 없던 예전 JSON 시트) 그 가운데 이번에도 아무 원본이 만들지 않은 빈 애니메이션을 한 번 정리합니다.
        private static void UpdateSourceClips(SpriteSheetAsset sheet, List<SourceView> views, HashSet<SpriteClip> emptyBefore, List<SpriteTimelineAsset> owners, Report report)
        {
            SpriteSheetBakeSettings settings = sheet.BakeSettings;

            //== 이전 기록: 모든 원본의 기록(빈 원본과 기록만 남은 항목 포함)과 각 이미지의 마지막 이름.
            //== 아래에서 기록 목록을 고치므로 지금 값을 복사해 둡니다.
            List<IEnumerable<string>> previous = new List<IEnumerable<string>>
            {
                new List<string>(settings.generatedClips ?? new List<string>()),
                new List<string>(settings.importedClips ?? new List<string>()),
            };
            foreach (SpriteSheetImageSource image in settings.images ?? new List<SpriteSheetImageSource>())
            {
                previous.Add(new[] { image?.generatedClipName });
            }

            foreach (SpriteSheetSource extra in settings.extraSources ?? new List<SpriteSheetSource>())
            {
                previous.Add(CollectRecordedClips(extra));
            }

            HashSet<string> produced = new HashSet<string>(StringComparer.Ordinal);
            foreach (SourceView view in views)
            {
                List<string> generated = new List<string>();
                foreach (ImageResult result in view.Generated)
                {
                    UpdateGeneratedClip(sheet, result, owners, report);
                    result.Source.generatedClipName = result.ClipName;
                    generated.Add(result.ClipName);
                    produced.Add(result.ClipName);
                }

                view.Settings.generatedClips.Clear();
                view.Settings.generatedClips.AddRange(generated);
            }

            foreach (SourceView view in views)
            {
                if (view.Json == null)
                {
                    view.Settings.importedClips.Clear();
                    continue;
                }

                HashSet<string> previousImported = new HashSet<string>(view.Settings.importedClips ?? new List<string>(), StringComparer.Ordinal);
                view.Imported = SpriteSheetImporter.UpdateSourceClips(sheet, view.Json, owners, previousImported, report);
                produced.UnionWith(view.Imported);

                //== JSON 에 아직 있는 태그(프레임을 못 만들어 건너뛴 것 포함)는 지우지 않습니다.
                produced.UnionWith(view.ClipNames);
            }

            foreach (string name in SpriteSheetSourceRules.FindVanished(previous, produced))
            {
                if (SpriteTimelineBaker.IsTimelineOutputClip(owners, name))
                {
                    continue;
                }

                List<SpriteClip> matches = sheet.Clips.FindAll(clip => clip != null && clip.name == name);
                if (matches.Count == 0)
                {
                    continue;
                }

                if (matches.Count > 1)
                {
                    report.Warnings.Add($"'{name}' 을 만들던 원본에서 사라졌지만 같은 이름의 애니메이션이 여러 개라 지우지 않았습니다. 시트 편집 창에서 정리하세요.");
                    continue;
                }

                sheet.Clips.Remove(matches[0]);
                report.Warnings.Add($"애니메이션 '{name}' 을 만들던 원본(태그·이름 묶음·GIF·격자)이 사라져 지웠습니다. 씬·코드에서 이 이름을 쓰고 있으면 고치세요.");
            }

            if (emptyBefore != null && views[0].Json != null)
            {
                SpriteSheetImporter.RemoveLegacyEmptyClips(sheet, views[0].Json, new List<string>(produced), emptyBefore, owners, report);
            }

            //== 기록은 끝까지 성공한 뒤에 씁니다(JSON 원본의 기록과 Multipack 기록).
            foreach (SourceView view in views)
            {
                if (view.Json != null)
                {
                    view.Settings.importedClips.Clear();
                    view.Settings.importedClips.AddRange(view.Imported);
                    view.Settings.relatedJsons.Clear();
                    view.Settings.relatedJsons.AddRange(view.Json.RelatedJsons);
                }
                else
                {
                    view.Settings.relatedJsons?.Clear();
                }
            }

            //== 빈 채로 남은 추가 원본의 기록은 위에서 정리했으므로 비웁니다.
            foreach (SpriteSheetSource extra in settings.extraSources ?? new List<SpriteSheetSource>())
            {
                if (extra != null && extra.IsEmpty)
                {
                    extra.generatedClips?.Clear();
                    extra.importedClips?.Clear();
                    extra.relatedJsons?.Clear();
                }
            }

            settings.importedClipsTracked = true;
            sheet.MarkDirty();
        }

        #endregion
    }
}
