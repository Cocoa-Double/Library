using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.SpriteAnimation
{
    /// <summary>
    /// 시트로 씬에 캐릭터를 만듭니다. 월드에는 SpriteSheetAnimator, Canvas 아래에는 SpriteSheetGraphic 을 붙이고 시트와 처음 재생할 애니메이션을 정합니다.
    /// Sprite Animation·Timeline 창의 버튼, 그리고 Scene·Hierarchy 창에 시트(또는 창의 애니메이션)를 끌어다 놓기가 씁니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SpriteSheetGraphic 은 uGUI 가 있을 때만 컴파일되는 CocoaLib.SpriteAnimation.UI 어셈블리에 있어, 에디터 어셈블리는 참조하지 않고 이름으로 형식을 찾고
    /// SerializedObject 로 값을 넣습니다. uGUI 가 없으면 UI 배치는 꺼집니다.
    /// </para>
    /// <para>
    /// 만든 오브젝트는 Undo 로 지울 수 있고, 만든 뒤 바로 고릅니다. 에디터에서는 재생하지 않으므로 첫 칸의 스프라이트를 미리 넣어 Scene 에서 보이게 합니다.
    /// 도트 시트(굽기 설정의 도트 또는 Point 필터)면 월드 위치를 픽셀 격자(1/PPU)에 맞추고, UI 는 픽셀 배율 1 로 둡니다.
    /// </para>
    /// <para>
    /// 창에서 끄는 시트·애니메이션은 objectReferences(시트)와 GenericData(시트·애니메이션 이름)를 함께 싣고 paths 는 비웁니다.
    /// Project 창 처리기는 GenericData 가 있으면 끄는 동안과 놓을 때 모두 거절하므로 에셋이 옮겨지거나 복사되지 않습니다. Project 창에서 끄는 시트 에셋(objectReferences)도 Scene·Hierarchy 에서 받습니다.
    /// 그 밖의 끌기에는 None 을 돌려 Unity 기본 동작에 맡깁니다.
    /// </para>
    /// <para>
    /// 처리기는 DragAndDrop.AddDropHandler(SceneDropHandler, HierarchyDropHandler, ProjectBrowserDropHandler) 로 등록합니다(Unity 6.0 API).
    /// Unity 6.3 부터는 AddDropHandlerV2 와 EntityId 를 받는 HierarchyDropHandlerV2·ProjectBrowserDropHandlerV2 가 새 API 라 사용 중단 경고만 끄며,
    /// 이전 API 가 지워지는 버전으로 올리면 V2 로 옮겨야 합니다.
    /// </para>
    /// </remarks>
    [InitializeOnLoad]
    public static class SpriteSceneCreator
    {
        #region Nested Types

        //== 창에서 끄는 시트와 애니메이션 이름.
        private sealed class DragPayload
        {
            public SpriteSheetAsset Sheet;
            public string ClipName;
        }

        #endregion

        #region Constants

        //== 창에서 시작한 시트 끌기의 GenericData 키.
        private const string SheetDragKey = "Cocoa.Lib.SpriteAnimation.SheetDrag";

        private const string GraphicTypeName = "Cocoa.Lib.SpriteAnimation.SpriteSheetGraphic, CocoaLib.SpriteAnimation.UI";

        #endregion

        #region Static Fields

        private static Type _graphicType;
        private static bool _isGraphicTypeResolved;

        #endregion

        #region Constructors

        //== Unity 6.3 이상에서는 AddDropHandlerV2 가 새 API 입니다. 6.0 을 지원하려고 이전 API 를 쓰고 경고만 끕니다.
#pragma warning disable 618
        static SpriteSceneCreator()
        {
            DragAndDrop.AddDropHandler(OnSceneDrop);
            DragAndDrop.AddDropHandler(OnHierarchyDrop);
            DragAndDrop.AddDropHandler(OnProjectDrop);
        }
#pragma warning restore 618

        #endregion

        #region Public API

        /// <summary>UI 배치(SpriteSheetGraphic)를 쓸 수 있는지. uGUI 가 설치돼 있어야 합니다.</summary>
        public static bool IsGraphicAvailable
        {
            get { return GraphicType != null; }
        }

        /// <summary>이 Transform 이 Canvas 아래에 있는지.</summary>
        public static bool IsUnderCanvas(Transform transform)
        {
            return transform != null && transform.GetComponentInParent<Canvas>(true) != null;
        }

        /// <summary>시트(와 애니메이션 이름)를 끌기 시작합니다. Scene·Hierarchy 에 놓으면 캐릭터를 만들고, Project 창에는 놓을 수 없습니다.</summary>
        public static void StartDrag(SpriteSheetAsset sheet, string clipName)
        {
            if (sheet == null)
            {
                return;
            }

            DragAndDrop.PrepareStartDrag();

            //== objectReferences 는 Scene·Hierarchy 가 끌기를 처리기에 넘기게 하려고, GenericData 는 Project 창 처리기가 우리 끌기를 알아보고 거절(옮기기·복사 막기)하게 하려고 함께 싣습니다. paths 는 비웁니다.
            DragAndDrop.objectReferences = new UnityEngine.Object[] { sheet };
            DragAndDrop.paths = new string[0];
            DragAndDrop.SetGenericData(SheetDragKey, new DragPayload { Sheet = sheet, ClipName = clipName });
            DragAndDrop.StartDrag(string.IsNullOrEmpty(clipName) ? sheet.name : $"{sheet.name} · {clipName}");
        }

        /// <summary>지금 끌기가 창에서 시작한 시트 끌기인지.</summary>
        public static bool IsOwnDrag()
        {
            return DragAndDrop.GetGenericData(SheetDragKey) is DragPayload;
        }

        /// <summary>
        /// 월드에 SpriteSheetAnimator 오브젝트를 만듭니다. parent 가 없으면 worldPosition 이나 Scene 뷰 가운데에 두고,
        /// parent 가 있으면 그 아래에 두되 worldPosition 이 있으면 그 월드 위치를 지킵니다. siblingIndex 가 0 이상이면 그 순서에 넣습니다. clipName 이 비면 첫 애니메이션을 씁니다.
        /// </summary>
        public static GameObject CreateInScene(SpriteSheetAsset sheet, string clipName, Transform parent, Vector3? worldPosition = null, int siblingIndex = -1)
        {
            if (sheet == null)
            {
                return null;
            }

            SpriteClip clip = ResolveClip(sheet, ref clipName);
            GameObject gameObject = new GameObject(sheet.name);
            PlaceInHierarchy(gameObject, parent, siblingIndex);
            if (parent == null || worldPosition.HasValue)
            {
                gameObject.transform.position = worldPosition ?? GetSceneViewPivot();
            }

            if (IsPixelArt(sheet) && (parent == null || worldPosition.HasValue))
            {
                gameObject.transform.position = SnapToPixel(gameObject.transform.position, sheet.BakeSettings.pixelsPerUnit);
            }

            SpriteSheetAnimator animator = gameObject.AddComponent<SpriteSheetAnimator>();
            SpriteRenderer renderer = gameObject.GetComponent<SpriteRenderer>();
            if (renderer != null)
            {
                renderer.sprite = GetFirstSprite(sheet, clip);
            }

            AssignAnimator(animator, sheet, clipName, clip);
            Finish(gameObject, "씬에 배치");
            return gameObject;
        }

        /// <summary>Canvas 아래에 SpriteSheetGraphic 오브젝트를 만듭니다. uGUI 가 없거나 parent 가 Canvas 아래가 아니면 null.</summary>
        public static GameObject CreateInCanvas(SpriteSheetAsset sheet, string clipName, Transform parent, int siblingIndex = -1)
        {
            Type graphicType = GraphicType;
            if (sheet == null || graphicType == null || !IsUnderCanvas(parent))
            {
                return null;
            }

            SpriteClip clip = ResolveClip(sheet, ref clipName);
            GameObject gameObject = new GameObject(sheet.name, typeof(RectTransform));
            gameObject.layer = parent.gameObject.layer;
            PlaceInHierarchy(gameObject, parent, siblingIndex);

            //== RequireComponent 로 Image(와 CanvasRenderer)가 함께 붙습니다.
            Component graphic = gameObject.AddComponent(graphicType);
            Component image = gameObject.GetComponent("Image");
            if (image != null)
            {
                SerializedObject imageObject = new SerializedObject(image);
                SetObject(imageObject, "m_Sprite", GetFirstSprite(sheet, clip));
                SetBool(imageObject, "m_RaycastTarget", false);
                imageObject.ApplyModifiedPropertiesWithoutUndo();
            }

            AssignAnimator(graphic, sheet, clipName, clip);
            if (IsPixelArt(sheet))
            {
                SerializedObject graphicObject = new SerializedObject(graphic);
                SetFloat(graphicObject, "_pixelScale", 1f);
                SetBool(graphicObject, "_matchSpritePivot", true);
                graphicObject.ApplyModifiedPropertiesWithoutUndo();
            }

            Finish(gameObject, "UI 에 배치");
            return gameObject;
        }

        /// <summary>parent 가 Canvas 아래이고 uGUI 가 있으면 UI 로, 아니면 월드로 만듭니다.</summary>
        public static GameObject Create(SpriteSheetAsset sheet, string clipName, Transform parent, Vector3? worldPosition = null, int siblingIndex = -1)
        {
            return IsGraphicAvailable && IsUnderCanvas(parent)
                ? CreateInCanvas(sheet, clipName, parent, siblingIndex)
                : CreateInScene(sheet, clipName, parent, worldPosition, siblingIndex);
        }

        /// <summary>도트 시트인지. 굽기 설정의 도트가 켜졌거나 Point 필터면 그렇게 봅니다.</summary>
        private static bool IsPixelArt(SpriteSheetAsset sheet)
        {
            return sheet != null && (sheet.BakeSettings.pixelArt || sheet.BakeSettings.filterMode == FilterMode.Point);
        }

        #endregion

        #region Private Helpers - Drop

        //== Scene 창: 시트를 놓은 월드 위치에 만듭니다. Canvas 아래 오브젝트 위에 놓으면 UI 로 만듭니다.
        //== 프리팹 편집 중이면 parentForDraggedObjects(프리팹 루트) 아래에 두되 놓은 월드 위치를 지킵니다.
        private static DragAndDropVisualMode OnSceneDrop(UnityEngine.Object dropUpon, Vector3 worldPosition, Vector2 viewportPosition, Transform parentForDraggedObjects, bool perform)
        {
            SpriteSheetAsset sheet = GetDraggedSheet(out string clipName);
            if (sheet == null)
            {
                return DragAndDropVisualMode.None;
            }

            if (perform)
            {
                Transform target = (dropUpon as GameObject)?.transform;
                if (IsGraphicAvailable && IsUnderCanvas(target))
                {
                    CreateInCanvas(sheet, clipName, target);
                }
                else
                {
                    CreateInScene(sheet, clipName, parentForDraggedObjects, worldPosition);
                }

                DragAndDrop.AcceptDrag();
            }

            return DragAndDropVisualMode.Copy;
        }

        //== Hierarchy 창: 오브젝트 위에 놓으면 그 자식(맨 뒤), 사이에 놓으면 그 자리(형제 순서 유지), 빈 곳이면 맨 위 단계에 만듭니다.
#pragma warning disable 618
        private static DragAndDropVisualMode OnHierarchyDrop(int dropTargetInstanceID, HierarchyDropFlags dropMode, Transform parentForDraggedObjects, bool perform)
        {
            SpriteSheetAsset sheet = GetDraggedSheet(out string clipName);
            if (sheet == null)
            {
                return DragAndDropVisualMode.None;
            }

            if (perform)
            {
                Transform parent = parentForDraggedObjects;
                int siblingIndex = -1;
                if (parent == null && EditorUtility.InstanceIDToObject(dropTargetInstanceID) is GameObject target)
                {
                    if ((dropMode & HierarchyDropFlags.DropUpon) != 0)
                    {
                        parent = target.transform;
                    }
                    else
                    {
                        //== DropBetween: 대상(위 항목) 바로 아래. DropAbove·DropAfterParent: 대상(아래 항목, 첫 자식) 자리.
                        parent = target.transform.parent;
                        bool before = (dropMode & (HierarchyDropFlags.DropAbove | HierarchyDropFlags.DropAfterParent)) != 0;
                        siblingIndex = target.transform.GetSiblingIndex() + (before ? 0 : 1);
                    }
                }

                Create(sheet, clipName, parent, null, siblingIndex);
                DragAndDrop.AcceptDrag();
            }

            return DragAndDropVisualMode.Copy;
        }

        //== Project 창: 창에서 끈 시트는 놓을 수 없게 합니다(에셋을 옮기거나 복사하지 않게). 그 밖의 끌기는 기본 동작에 맡깁니다.
        private static DragAndDropVisualMode OnProjectDrop(int dragInstanceId, string dropUponPath, bool perform)
        {
            return IsOwnDrag() ? DragAndDropVisualMode.Rejected : DragAndDropVisualMode.None;
        }
#pragma warning restore 618

        //== 창에서 끈 시트(GenericData), 또는 Project 창에서 끈 시트 에셋 하나. 다른 것이 섞이면 null.
        private static SpriteSheetAsset GetDraggedSheet(out string clipName)
        {
            clipName = null;
            if (DragAndDrop.GetGenericData(SheetDragKey) is DragPayload payload)
            {
                clipName = payload.ClipName;
                return payload.Sheet;
            }

            UnityEngine.Object[] objects = DragAndDrop.objectReferences;
            return objects != null && objects.Length == 1 ? objects[0] as SpriteSheetAsset : null;
        }

        #endregion

        #region Private Helpers - Create

        private static Type GraphicType
        {
            get
            {
                if (!_isGraphicTypeResolved)
                {
                    _isGraphicTypeResolved = true;
                    _graphicType = Type.GetType(GraphicTypeName);
                    if (_graphicType == null)
                    {
                        foreach (Type type in TypeCache.GetTypesDerivedFrom<SpriteAnimatorBase>())
                        {
                            if (type.Name == "SpriteSheetGraphic")
                            {
                                _graphicType = type;
                                break;
                            }
                        }
                    }
                }

                return _graphicType;
            }
        }

        //== 이름으로 애니메이션을 찾고, 비었거나 없으면 첫 애니메이션으로 바꿉니다. 애니메이션이 없으면 null 이고 이름은 빈 값입니다.
        private static SpriteClip ResolveClip(SpriteSheetAsset sheet, ref string clipName)
        {
            SpriteClip clip = sheet.FindClip(clipName);
            if (clip == null)
            {
                foreach (SpriteClip candidate in sheet.Clips)
                {
                    if (candidate != null && !string.IsNullOrEmpty(candidate.name))
                    {
                        clip = candidate;
                        break;
                    }
                }
            }

            clipName = clip != null ? clip.name : string.Empty;
            return clip;
        }

        private static Sprite GetFirstSprite(SpriteSheetAsset sheet, SpriteClip clip)
        {
            if (clip?.frames != null)
            {
                foreach (SpriteClipFrame clipFrame in clip.frames)
                {
                    SpriteFrame frame = clipFrame != null ? sheet.GetFrame(sheet.FindFrameIndex(clipFrame.frame)) : null;
                    if (frame?.sprite != null)
                    {
                        return frame.sprite;
                    }
                }
            }

            return sheet.Frames.Count > 0 ? sheet.Frames[0]?.sprite : null;
        }

        //== SpriteAnimatorBase 의 직렬화 필드(_sheet, _initialAnimation, _initialLoop)를 채웁니다.
        private static void AssignAnimator(Component animator, SpriteSheetAsset sheet, string clipName, SpriteClip clip)
        {
            SerializedObject serialized = new SerializedObject(animator);
            SetObject(serialized, "_sheet", sheet);
            SetString(serialized, "_initialAnimation", clipName ?? string.Empty);
            SetBool(serialized, "_initialLoop", clip == null || clip.loop);
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        //== 부모 아래에 두거나(형제 순서 지정 가능), 부모가 없으면 지금 열린 스테이지(프리팹 편집 중이면 프리팹)에 둡니다.
        private static void PlaceInHierarchy(GameObject gameObject, Transform parent, int siblingIndex)
        {
            if (parent != null)
            {
                gameObject.transform.SetParent(parent, false);
                gameObject.transform.localPosition = Vector3.zero;
                gameObject.transform.localRotation = Quaternion.identity;
                gameObject.transform.localScale = Vector3.one;
            }
            else
            {
                StageUtility.PlaceGameObjectInCurrentStage(gameObject);
            }

            if (siblingIndex >= 0)
            {
                gameObject.transform.SetSiblingIndex(siblingIndex);
            }
        }

        private static void Finish(GameObject gameObject, string undoName)
        {
            GameObjectUtility.EnsureUniqueNameForSibling(gameObject);
            Undo.RegisterCreatedObjectUndo(gameObject, undoName);
            Selection.activeGameObject = gameObject;
            EditorGUIUtility.PingObject(gameObject);
        }

        private static Vector3 GetSceneViewPivot()
        {
            SceneView view = SceneView.lastActiveSceneView;
            if (view == null)
            {
                return Vector3.zero;
            }

            Vector3 pivot = view.pivot;
            if (view.in2DMode)
            {
                pivot.z = 0f;
            }

            return pivot;
        }

        private static Vector3 SnapToPixel(Vector3 position, float pixelsPerUnit)
        {
            float ppu = pixelsPerUnit > 0f ? pixelsPerUnit : 100f;
            return new Vector3(Mathf.Round(position.x * ppu) / ppu, Mathf.Round(position.y * ppu) / ppu, position.z);
        }

        private static void SetObject(SerializedObject serialized, string name, UnityEngine.Object value)
        {
            SerializedProperty property = serialized.FindProperty(name);
            if (property != null)
            {
                property.objectReferenceValue = value;
            }
        }

        private static void SetString(SerializedObject serialized, string name, string value)
        {
            SerializedProperty property = serialized.FindProperty(name);
            if (property != null)
            {
                property.stringValue = value;
            }
        }

        private static void SetBool(SerializedObject serialized, string name, bool value)
        {
            SerializedProperty property = serialized.FindProperty(name);
            if (property != null)
            {
                property.boolValue = value;
            }
        }

        private static void SetFloat(SerializedObject serialized, string name, float value)
        {
            SerializedProperty property = serialized.FindProperty(name);
            if (property != null)
            {
                property.floatValue = value;
            }
        }

        #endregion
    }
}
